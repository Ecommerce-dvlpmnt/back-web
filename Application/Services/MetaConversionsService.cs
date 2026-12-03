using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Application.Options;
using EcommerceBackend.Data;
using EcommerceBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EcommerceBackend.Application.Services;

public sealed class MetaConversionsService(
    HttpClient httpClient,
    AppDbContext dbContext,
    IOptions<MetaCapiOptions> optionsAccessor,
    ILogger<MetaConversionsService> logger) : IMetaConversionsService
{
    public const string DefaultEventSourceUrl = "https://jingledecor.com.ua";
    public const string DefaultApiVersion = "v21.0";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4.5);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string BuildPurchaseEventId(Guid orderId) => $"purchase_{orderId}";

    public async Task<bool> TrySendPurchaseForOrderAsync(
        Guid orderId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var options = optionsAccessor.Value;
            if (!options.Enabled)
            {
                return false;
            }

            var pixelId = options.PixelId?.Trim();
            var accessToken = options.AccessToken?.Trim();
            if (string.IsNullOrWhiteSpace(pixelId) || string.IsNullOrWhiteSpace(accessToken))
            {
                logger.LogWarning(
                    "Meta CAPI is enabled, but PixelId or AccessToken is missing. Skipping Purchase event for order {OrderId}.",
                    orderId);
                return false;
            }

            // Use a short dedicated timeout so client disconnect or slow Meta API never blocks or aborts midway
            using var timeoutCts = new CancellationTokenSource(RequestTimeout);

            var order = await dbContext.Orders
                .Include(o => o.Items)
                    .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(o => o.Id == orderId, timeoutCts.Token);

            if (order is null)
            {
                logger.LogWarning("Meta CAPI: order {OrderId} was not found in DB.", orderId);
                return false;
            }

            return await SendPurchaseForLoadedOrderAsync(
                order,
                ct => dbContext.SaveChangesAsync(ct),
                timeoutCts.Token);
        }
        catch (OperationCanceledException ex)
        {
            logger.LogError(
                ex,
                "Meta CAPI Purchase request timed out for order {OrderId} (timeout={TimeoutSeconds}s).",
                orderId,
                RequestTimeout.TotalSeconds);
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Unexpected error while sending Meta CAPI Purchase event for order {OrderId}.",
                orderId);
            return false;
        }
    }

    public async Task<bool> SendPurchaseForLoadedOrderAsync(
        Order order,
        Func<CancellationToken, Task>? saveChangesAsync = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeoutOverride = null)
    {
        ArgumentNullException.ThrowIfNull(order);

        try
        {
            var options = optionsAccessor.Value;
            if (!options.Enabled)
            {
                return false;
            }

            var pixelId = options.PixelId?.Trim();
            var accessToken = options.AccessToken?.Trim();
            if (string.IsNullOrWhiteSpace(pixelId) || string.IsNullOrWhiteSpace(accessToken))
            {
                logger.LogWarning(
                    "Meta CAPI is enabled, but PixelId or AccessToken is missing. Skipping Purchase event for order {OrderId}.",
                    order.Id);
                return false;
            }

            if (order.MetaPurchaseSent)
            {
                logger.LogInformation(
                    "Meta CAPI Purchase event already sent for order #{OrderNumber} ({OrderId}). Skipping duplicate.",
                    order.OrderNumber,
                    order.Id);
                return false;
            }

            using var timeoutCts = timeoutOverride.HasValue
                ? new CancellationTokenSource(timeoutOverride.Value)
                : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            var apiVersion = string.IsNullOrWhiteSpace(options.ApiVersion)
                ? DefaultApiVersion
                : options.ApiVersion.Trim().Trim('/');

            var payload = BuildPurchasePayload(order, options);
            var payloadJson = JsonSerializer.Serialize(payload, JsonOptions);

            var requestUri = $"https://graph.facebook.com/{Uri.EscapeDataString(apiVersion)}/{Uri.EscapeDataString(pixelId)}/events?access_token={Uri.EscapeDataString(accessToken)}";

            using var requestMessage = new HttpRequestMessage(HttpMethod.Post, requestUri)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };

            using var response = await httpClient.SendAsync(requestMessage, timeoutCts.Token);
            var responseBody = await response.Content.ReadAsStringAsync(timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogError(
                    "Meta CAPI Purchase request failed for order #{OrderNumber} (event_id={EventId}). Status={StatusCode} ({StatusCodeInt}), Body={ResponseBody}",
                    order.OrderNumber,
                    BuildPurchaseEventId(order.Id),
                    response.StatusCode,
                    (int)response.StatusCode,
                    responseBody);
                return false;
            }

            order.MetaPurchaseSent = true;
            order.UpdatedAt = DateTime.UtcNow;
            if (saveChangesAsync is not null)
            {
                await saveChangesAsync(CancellationToken.None);
            }

            logger.LogInformation(
                "Meta CAPI Purchase event sent successfully for order #{OrderNumber} (event_id={EventId}, value={TotalPrice} UAH).",
                order.OrderNumber,
                BuildPurchaseEventId(order.Id),
                order.TotalPrice);

            return true;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogError(
                ex,
                "Meta CAPI Purchase request timed out for order {OrderId}.",
                order.Id);
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Unexpected error while sending Meta CAPI Purchase event for order {OrderId}.",
                order.Id);
            return false;
        }
    }

    public static MetaCapiRequestPayload BuildPurchasePayload(
        Order order,
        MetaCapiOptions options,
        long? eventTimeOverride = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(options);

        var normalizedPhone = NormalizePhoneForMeta(order.CustomerPhone);
        var normalizedEmail = NormalizeTrimLower(order.CustomerEmail);
        var normalizedFirstName = NormalizeTrimLower(order.CustomerFirstName);
        var normalizedLastName = NormalizeTrimLower(order.CustomerLastName);
        var normalizedCity = NormalizeCityForMeta(order.DeliveryCityName);

        var userData = new MetaCapiUserData(
            Ph: normalizedPhone is not null ? [ComputeSha256Hex(normalizedPhone)] : null,
            Em: normalizedEmail is not null ? [ComputeSha256Hex(normalizedEmail)] : null,
            Fn: normalizedFirstName is not null ? [ComputeSha256Hex(normalizedFirstName)] : null,
            Ln: normalizedLastName is not null ? [ComputeSha256Hex(normalizedLastName)] : null,
            Ct: normalizedCity is not null ? [ComputeSha256Hex(normalizedCity)] : null,
            Country: [ComputeSha256Hex("ua")],
            ClientIpAddress: NullIfWhiteSpace(order.ClientIpAddress),
            ClientUserAgent: NullIfWhiteSpace(order.ClientUserAgent),
            Fbp: NullIfWhiteSpace(order.Fbp),
            Fbc: NullIfWhiteSpace(order.Fbc));

        var items = order.Items ?? [];
        var contents = items
            .Select(item => new MetaCapiContentItem(
                Id: !string.IsNullOrWhiteSpace(item.Product?.Sku)
                    ? item.Product.Sku.Trim()
                    : item.ProductId.ToString(),
                Quantity: item.Quantity,
                ItemPrice: item.UnitPrice))
            .ToArray();

        var orderIdStr = order.OrderNumber > 0
            ? order.OrderNumber.ToString(CultureInfo.InvariantCulture)
            : (!string.IsNullOrWhiteSpace(order.PublicId) ? order.PublicId : order.Id.ToString());

        var customData = new MetaCapiCustomData(
            Currency: "UAH",
            Value: order.TotalPrice,
            OrderId: orderIdStr,
            ContentType: "product",
            NumItems: items.Sum(i => i.Quantity),
            Contents: contents);

        var eventSourceUrl = NullIfWhiteSpace(order.EventSourceUrl) ?? DefaultEventSourceUrl;

        var eventDto = new MetaCapiEvent(
            EventName: "Purchase",
            EventTime: eventTimeOverride ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            EventId: BuildPurchaseEventId(order.Id),
            ActionSource: "website",
            EventSourceUrl: eventSourceUrl,
            UserData: userData,
            CustomData: customData);

        return new MetaCapiRequestPayload(
            Data: [eventDto],
            TestEventCode: NullIfWhiteSpace(options.TestEventCode));
    }

    public static string SerializePayload(MetaCapiRequestPayload payload) =>
        JsonSerializer.Serialize(payload, JsonOptions);

    /// <summary>
    /// Normalizes a phone number to digits-only format 380XXXXXXXXX.
    /// Removes '+', spaces, parentheses, hyphens; prepends '38' for 10-digit '0XXXXXXXXX'.
    /// </summary>
    public static string? NormalizePhoneForMeta(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var sb = new StringBuilder(phone.Length);
        foreach (var ch in phone)
        {
            if (char.IsAsciiDigit(ch))
            {
                sb.Append(ch);
            }
        }

        if (sb.Length == 0)
        {
            return null;
        }

        var digits = sb.ToString();
        if (digits.Length == 10 && digits[0] == '0')
        {
            return "38" + digits;
        }

        if (digits.Length == 9)
        {
            return "380" + digits;
        }

        if (digits.Length == 11 && digits.StartsWith("80", StringComparison.Ordinal))
        {
            return "3" + digits;
        }

        return digits;
    }

    /// <summary>
    /// Lowercases city name and removes all spaces, punctuation, apostrophes, and symbols.
    /// </summary>
    public static string? NormalizeCityForMeta(string? city)
    {
        if (string.IsNullOrWhiteSpace(city))
        {
            return null;
        }

        var lowered = city.Trim().ToLowerInvariant();
        var sb = new StringBuilder(lowered.Length);

        foreach (var ch in lowered)
        {
            if (ch is '\'' or '’' or 'ʼ' or '`')
            {
                continue;
            }

            var category = char.GetUnicodeCategory(ch);
            if (category is UnicodeCategory.LowercaseLetter
                or UnicodeCategory.UppercaseLetter
                or UnicodeCategory.TitlecaseLetter
                or UnicodeCategory.OtherLetter
                or UnicodeCategory.DecimalDigitNumber)
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }

    public static string ComputeSha256Hex(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    private static string? NormalizeTrimLower(string? value)
    {
        var trimmed = NullIfWhiteSpace(value);
        return trimmed?.ToLowerInvariant();
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record MetaCapiRequestPayload(
    [property: JsonPropertyName("data")] IReadOnlyList<MetaCapiEvent> Data,
    [property: JsonPropertyName("test_event_code")] string? TestEventCode = null);

public sealed record MetaCapiEvent(
    [property: JsonPropertyName("event_name")] string EventName,
    [property: JsonPropertyName("event_time")] long EventTime,
    [property: JsonPropertyName("event_id")] string EventId,
    [property: JsonPropertyName("action_source")] string ActionSource,
    [property: JsonPropertyName("event_source_url")] string EventSourceUrl,
    [property: JsonPropertyName("user_data")] MetaCapiUserData UserData,
    [property: JsonPropertyName("custom_data")] MetaCapiCustomData CustomData);

public sealed record MetaCapiUserData(
    [property: JsonPropertyName("ph")] IReadOnlyList<string>? Ph,
    [property: JsonPropertyName("em")] IReadOnlyList<string>? Em,
    [property: JsonPropertyName("fn")] IReadOnlyList<string>? Fn,
    [property: JsonPropertyName("ln")] IReadOnlyList<string>? Ln,
    [property: JsonPropertyName("ct")] IReadOnlyList<string>? Ct,
    [property: JsonPropertyName("country")] IReadOnlyList<string>? Country,
    [property: JsonPropertyName("client_ip_address")] string? ClientIpAddress,
    [property: JsonPropertyName("client_user_agent")] string? ClientUserAgent,
    [property: JsonPropertyName("fbp")] string? Fbp,
    [property: JsonPropertyName("fbc")] string? Fbc);

public sealed record MetaCapiCustomData(
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("value")] decimal Value,
    [property: JsonPropertyName("order_id")] string OrderId,
    [property: JsonPropertyName("content_type")] string ContentType,
    [property: JsonPropertyName("num_items")] int NumItems,
    [property: JsonPropertyName("contents")] IReadOnlyList<MetaCapiContentItem> Contents);

public sealed record MetaCapiContentItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("quantity")] int Quantity,
    [property: JsonPropertyName("item_price")] decimal ItemPrice);
