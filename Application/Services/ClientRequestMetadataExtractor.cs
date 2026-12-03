using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;

namespace EcommerceBackend.Application.Services;

public static class ClientRequestMetadataExtractor
{
    private const int MaxIpLength = 64;
    private const int MaxUserAgentLength = 512;

    public static (string? ClientIpAddress, string? ClientUserAgent) Extract(HttpContext? httpContext)
    {
        if (httpContext is null)
        {
            return (null, null);
        }

        var ip = ExtractClientIp(httpContext);
        var userAgent = ExtractUserAgent(httpContext);

        return (ip, userAgent);
    }

    public static string? ExtractClientIp(HttpContext httpContext)
    {
        // 1. Check X-Forwarded-For first (first valid IP in the proxy chain, e.g. client, proxy1, railway-edge)
        var forwardedFor = TryGetFirstValidIpFromHeader(httpContext.Request.Headers["X-Forwarded-For"]);
        if (forwardedFor is not null)
        {
            return Truncate(forwardedFor, MaxIpLength);
        }

        // 2. Fallback proxy headers (Cloudflare / Nginx) if present
        var cfIp = TryGetFirstValidIpFromHeader(httpContext.Request.Headers["CF-Connecting-IP"]);
        if (cfIp is not null)
        {
            return Truncate(cfIp, MaxIpLength);
        }

        var realIp = TryGetFirstValidIpFromHeader(httpContext.Request.Headers["X-Real-IP"]);
        if (realIp is not null)
        {
            return Truncate(realIp, MaxIpLength);
        }

        // 3. Fallback to Connection.RemoteIpAddress (populated by UseForwardedHeaders when single-hop X-Forwarded-For was consumed)
        var remoteIp = httpContext.Connection.RemoteIpAddress;
        if (remoteIp is not null)
        {
            var normalized = NormalizeIpAddress(remoteIp);
            return Truncate(normalized, MaxIpLength);
        }

        return null;
    }

    public static string? ExtractUserAgent(HttpContext httpContext)
    {
        var ua = httpContext.Request.Headers.UserAgent.ToString().Trim();
        if (string.IsNullOrWhiteSpace(ua))
        {
            return null;
        }

        return Truncate(ua, MaxUserAgentLength);
    }

    public static string? ParseFirstValidIp(string? rawHeaderValue)
    {
        if (string.IsNullOrWhiteSpace(rawHeaderValue))
        {
            return null;
        }

        foreach (var part in rawHeaderValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = StripOptionalPort(part);
            if (IPAddress.TryParse(candidate, out var ip))
            {
                return NormalizeIpAddress(ip);
            }
        }

        return null;
    }

    private static string? TryGetFirstValidIpFromHeader(Microsoft.Extensions.Primitives.StringValues values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        foreach (var raw in values)
        {
            var parsed = ParseFirstValidIp(raw);
            if (parsed is not null)
            {
                return parsed;
            }
        }

        return null;
    }

    private static string StripOptionalPort(string candidate)
    {
        var trimmed = candidate.Trim().Trim('"');

        // Bracketed IPv6 with optional port: [2001:db8::1]:12345
        if (trimmed.StartsWith('['))
        {
            var closeBracket = trimmed.IndexOf(']');
            if (closeBracket > 1)
            {
                return trimmed[1..closeBracket];
            }
        }

        // IPv4 with port: 203.0.113.10:54321 (only single colon)
        var firstColon = trimmed.IndexOf(':');
        if (firstColon > 0 && firstColon == trimmed.LastIndexOf(':') && trimmed.Contains('.'))
        {
            return trimmed[..firstColon];
        }

        return trimmed;
    }

    private static string NormalizeIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            return ip.MapToIPv4().ToString();
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.ScopeId != 0)
        {
            return new IPAddress(ip.GetAddressBytes()).ToString();
        }

        return ip.ToString();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
