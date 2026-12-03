using System.Net;

namespace VoicePasswordReset.Api.Voice;

public static class VoiceWebSocketAccessPolicy
{
    public static bool IsAllowed(
        bool isDevelopment,
        string? hostWithPort,
        string scheme,
        IPAddress? remoteAddress,
        string? origin)
    {
        if (!isDevelopment ||
            string.IsNullOrWhiteSpace(hostWithPort) ||
            remoteAddress is null ||
            !IPAddress.IsLoopback(remoteAddress))
        {
            return false;
        }

        if (!Uri.TryCreate($"http://{hostWithPort}", UriKind.Absolute, out var requestUri) ||
            !IsLoopbackHost(requestUri.Host))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        return Uri.TryCreate(origin, UriKind.Absolute, out var originUri) &&
            string.Equals(originUri.Scheme, scheme, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(originUri.Authority, requestUri.Authority, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLoopbackHost(string host)
    {
        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(host, out var address) &&
            IPAddress.IsLoopback(address);
    }
}
