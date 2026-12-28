using System.Net;
using System.Net.Sockets;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace EcommerceBackend.Application.Services;

public sealed class MonobankIconService(
    AppDbContext dbContext,
    IHttpClientFactory httpClientFactory,
    IMemoryCache memoryCache,
    ILogger<MonobankIconService> logger) : IMonobankIconService
{
    public const string HttpClientName = "MonobankIcon";
    public const int IconSizePx = 256;
    public const long MaxSourceBytes = 15 * 1024 * 1024;
    private const int MaxImageDimensionPx = 8192;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(6);

    public async Task<MonobankSquareIconResult> GetSquareProductIconAsync(
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var mainImageUrl = await dbContext.Products
            .AsNoTracking()
            .Where(p => p.Id == productId && p.IsActive)
            .Select(p => p.MainImageUrl)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(mainImageUrl))
            return new MonobankSquareIconResult(null, null);

        var trimmedUrl = mainImageUrl.Trim();
        if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var sourceUri) || !IsSafeExternalImageUri(sourceUri))
        {
            logger.LogWarning("Відхилено небезпечний або некоректний MainImageUrl для іконки Monobank товару {ProductId}.", productId);
            return new MonobankSquareIconResult(null, null);
        }

        var cacheKey = $"monobank:square-icon:v1:{productId:N}:{trimmedUrl}";
        if (memoryCache.TryGetValue(cacheKey, out byte[]? cachedBytes) && cachedBytes is { Length: > 0 })
        {
            return new MonobankSquareIconResult(cachedBytes, trimmedUrl);
        }

        try
        {
            if (!await ResolvesOnlyToPublicAddressesAsync(sourceUri, cancellationToken))
            {
                logger.LogWarning("SSRF захист: хост {Host} для товару {ProductId} резолвиться у приватну/локальну IP-адресу.", sourceUri.Host, productId);
                return new MonobankSquareIconResult(null, null);
            }

            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(sourceUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Не вдалося завантажити фото товару {ProductId} для іконки Monobank (HTTP {StatusCode}).",
                    productId,
                    (int)response.StatusCode);
                return new MonobankSquareIconResult(null, trimmedUrl);
            }

            if (response.Content.Headers.ContentLength > MaxSourceBytes)
            {
                logger.LogWarning("Фото товару {ProductId} перевищує ліміт {MaxBytes} байт.", productId, MaxSourceBytes);
                return new MonobankSquareIconResult(null, null);
            }

            await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var boundedBuffer = await ReadBoundedStreamAsync(sourceStream, MaxSourceBytes, cancellationToken);
            if (boundedBuffer is null)
            {
                logger.LogWarning("Потік фото товару {ProductId} перевищив ліміт {MaxBytes} байт (chunked).", productId, MaxSourceBytes);
                return new MonobankSquareIconResult(null, null);
            }

            var squareJpegBytes = await CropToSquareJpegAsync(boundedBuffer, IconSizePx, cancellationToken);

            memoryCache.Set(cacheKey, squareJpegBytes, CacheDuration);
            return new MonobankSquareIconResult(squareJpegBytes, trimmedUrl);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Помилка формування квадратної іконки Monobank для товару {ProductId}.", productId);
            return new MonobankSquareIconResult(null, trimmedUrl);
        }
    }

    public static bool IsSafeExternalImageUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
            return false;

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return false;

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return false;

        if (!uri.IsDefaultPort && uri.Port is not (80 or 443))
            return false;

        var host = uri.DnsSafeHost.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host))
            return false;

        if (host is "localhost" or "metadata.google.internal" or "metadata"
            || host.EndsWith(".localhost", StringComparison.Ordinal)
            || host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".internal", StringComparison.Ordinal))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var literalIp))
        {
            return IsPublicIpAddress(literalIp);
        }

        // Публічний домен повинен містити хоча б одну крапку (відсікаємо внутрішні docker/k8s/railway сервіси)
        return host.Contains('.', StringComparison.Ordinal);
    }

    public static bool IsPublicIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None))
        {
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            // 0.0.0.0/8, 10.0.0.0/8, 100.64.0.0/10 (CGNAT), 127.0.0.0/8, 169.254.0.0/16 (Link-local / Cloud Metadata),
            // 172.16.0.0/12, 192.168.0.0/16, 224.0.0.0/4 (Multicast & Reserved)
            if (b[0] == 0
                || b[0] == 10
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                || b[0] == 127
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || b[0] >= 224)
            {
                return false;
            }

            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal)
                return false;

            var b = ip.GetAddressBytes();
            // fc00::/7 (Unique Local Addresses)
            if ((b[0] & 0xFE) == 0xFC)
                return false;

            return true;
        }

        return false;
    }

    private static async Task<bool> ResolvesOnlyToPublicAddressesAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(uri.DnsSafeHost, out var ip))
        {
            return IsPublicIpAddress(ip);
        }

        var addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken);
        return addresses.Length > 0 && addresses.All(IsPublicIpAddress);
    }

    public static async Task<MemoryStream?> ReadBoundedStreamAsync(
        Stream source,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        var ms = new MemoryStream();
        var buffer = new byte[32 * 1024];
        long total = 0;

        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                break;

            total += read;
            if (total > maxBytes)
            {
                await ms.DisposeAsync();
                return null;
            }

            await ms.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        ms.Position = 0;
        return ms;
    }

    public static async Task<byte[]> CropToSquareJpegAsync(
        Stream inputStream,
        int size = IconSizePx,
        CancellationToken cancellationToken = default)
    {
        if (inputStream.CanSeek)
        {
            var startPos = inputStream.Position;
            var info = await Image.IdentifyAsync(inputStream, cancellationToken);
            inputStream.Position = startPos;
            if (info.Width > MaxImageDimensionPx || info.Height > MaxImageDimensionPx)
            {
                throw new InvalidOperationException(
                    $"Розміри зображення ({info.Width}x{info.Height}) перевищують допустимий ліміт {MaxImageDimensionPx}px.");
            }
        }

        var decoderOptions = new DecoderOptions { MaxFrames = 1 };
        using var image = await Image.LoadAsync(decoderOptions, inputStream, cancellationToken);
        if (image.Width > MaxImageDimensionPx || image.Height > MaxImageDimensionPx)
        {
            throw new InvalidOperationException(
                $"Розміри зображення ({image.Width}x{image.Height}) перевищують допустимий ліміт {MaxImageDimensionPx}px.");
        }

        image.Mutate(ctx => ctx
            .AutoOrient()
            .Resize(new ResizeOptions
            {
                Size = new Size(size, size),
                Mode = ResizeMode.Crop,
                Position = AnchorPositionMode.Center
            })
            .BackgroundColor(Color.White));

        await using var output = new MemoryStream();
        await image.SaveAsJpegAsync(output, new JpegEncoder { Quality = 86 }, cancellationToken);
        return output.ToArray();
    }
}
