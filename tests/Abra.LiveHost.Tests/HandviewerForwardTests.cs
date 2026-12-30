using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Abra.LiveHost.Tests
{
    /// <summary>A board with long alerts makes an address too long for a proxy's header buffer: it is forwarded by a page.</summary>
    public sealed class HandviewerForwardTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-live").FullName;
        private readonly int _port = FreePort();
        private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
        private readonly LiveHost _host;

        public HandviewerForwardTests() => _host = new(new LiveHostOptions { Port = _port, DataDir = _dir, LocalOnly = true });

        public void Dispose()
        {
            _host.Dispose();
            _http.Dispose();
            Directory.Delete(_dir, recursive: true);
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static string Match(string longUrl, bool finished) => $$"""
            { "matchId": "one", "home": "A", "away": "B", "duplicate": true, "boardsTotal": 1, "homeImps": 1, "awayImps": 2,
              "finished": {{(finished ? "true" : "false")}}, "rooms": {}, "resultFile": {{(finished ? """{ "name": "one.pbn", "text": "[Event \"one\"]" }""" : "null")}},
              "rows": [ { "board": "1", "open": { "handviewer": "https://example.org/short" }, "closed": { "handviewer": "{{longUrl}}" } } ] }
            """;

        [Fact]
        public async Task A_long_handviewer_address_is_not_sent_in_a_header()
        {
            string url = "https://example.org/hv?a=1&lin=" + new string('x', 5000);
            _host.Publish(Match(url, finished: false));
            await Check("hv/1/", url);
            _host.Publish(Match(url, finished: true));
            await Check("past/one/hv/1/", url);
        }

        private async Task Check(string path, string url)
        {
            using var shortOne = await _http.GetAsync($"http://localhost:{_port}/{path}Open");
            Assert.Equal((HttpStatusCode.Found, "https://example.org/short"), (shortOne.StatusCode, shortOne.Headers.Location?.OriginalString));

            using var longOne = await _http.GetAsync($"http://localhost:{_port}/{path}Closed");
            Assert.Equal(HttpStatusCode.OK, longOne.StatusCode);
            Assert.True(longOne.Headers.ToString().Length + longOne.Content.Headers.ToString().Length < 1000);
            Assert.Contains($"content=\"0;url={WebUtility.HtmlEncode(url)}\"", await longOne.Content.ReadAsStringAsync());
        }
    }
}
