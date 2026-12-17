using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace SeatApi
{
    /// <summary>
    /// The transport rules of the Seat Robot API's "Authentication" section (<c>the Seat Robot API</c>): HTTPS
    /// is required for every server that is not on this machine or the local network, and a bearer token --
    /// optional, the robot operator's choice -- travels in the <c>Authorization</c> header, never the query
    /// string (which is written to server, proxy and our own decision logs).
    /// </summary>
    public static class SeatRobotTransport
    {
        /// <summary>
        /// Refuses a base URL that would send a request -- the seat's hand, and the token if there is
        /// one -- in clear text across a network we do not control. <c>http://</c> stays allowed for
        /// loopback and the local network, where every robot has been served so far (Lia on 8090,
        /// BEN on 8085, RoboBridge's client from a container through the host gateway).
        /// </summary>
        public static void RequireSecureTransport(string baseUrl, string robotName)
        {
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException($"{robotName}: \"{baseUrl}\" is not an http(s) URL.", nameof(baseUrl));

            if (uri.Scheme == Uri.UriSchemeHttp && !IsLocalNetwork(uri) && !IsPlainHttpAllowed(uri))
                throw new ArgumentException(
                    $"{robotName}: \"{baseUrl}\" is not on this machine or the local network, so it must be https:// -- " +
                    "the Seat Robot API sends the seat's hand (and the bearer token, when one is set) on every request.",
                    nameof(baseUrl));
        }

        /// <summary>
        /// Public hosts that may be reached over <c>http://</c> anyway, by name. An explicit,
        /// per-host exception agreed with the robot's operator -- never a general switch. Today only
        /// BBO's hosted BEN ("BBO Ben", port 8090) and Bridge Baron (port 8091, same host), which serve
        /// plain HTTP with no bearer token while the transport side is implemented (agreed
        /// 2026-09-27). Remove the entry once they serve HTTPS.
        /// </summary>
        public static IReadOnlySet<string> PlainHttpAllowedHosts { get; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ml01.bridgebase.com" };

        public static bool IsPlainHttpAllowed(Uri uri) => PlainHttpAllowedHosts.Contains(uri.IdnHost);

        /// <summary>
        /// Loopback, a private or link-local address, or a host name that cannot be public DNS
        /// (a single label such as <c>ASUS-ROG</c>, <c>*.local</c>, <c>host.docker.internal</c>).
        /// </summary>
        public static bool IsLocalNetwork(Uri uri)
        {
            if (uri.IsLoopback) return true;

            string host = uri.IdnHost;
            if (IPAddress.TryParse(host, out var ip))
                return IsPrivate(ip);

            return !host.Contains('.')
                || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
                || host.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPrivate(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;

            byte[] b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }

        /// <summary>
        /// A GET for <paramref name="url"/>, carrying <c>Authorization: Bearer</c> when
        /// <paramref name="bearerToken"/> is set. Per request rather than on
        /// <see cref="HttpClient.DefaultRequestHeaders"/>, because the client may be shared.
        /// </summary>
        public static HttpRequestMessage NewGet(string url, string? bearerToken)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(bearerToken))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            return request;
        }

        /// <summary>
        /// Certificate check for a seat client: the ASP.NET Core dev certificate is accepted on
        /// LOOPBACK only (a seat pointed at <c>https://localhost</c> otherwise fails on every
        /// request). Anywhere else the certificate must validate -- accepting any certificate there
        /// would hand the token to whoever answers.
        /// </summary>
        public static bool ValidateCertificate(HttpRequestMessage request, System.Security.Cryptography.X509Certificates.X509Certificate2? certificate,
            System.Security.Cryptography.X509Certificates.X509Chain? chain, System.Net.Security.SslPolicyErrors errors)
            => errors == System.Net.Security.SslPolicyErrors.None || request.RequestUri?.IsLoopback == true;
    }
}
