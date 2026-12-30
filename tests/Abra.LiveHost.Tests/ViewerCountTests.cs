using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Abra.LiveHost.Tests
{
    /// <summary>"N watching" counts browser tabs: F5 opens a new stream before the host has noticed that the old one is dead.</summary>
    public sealed class ViewerCountTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-live").FullName;
        private readonly int _port = FreePort();
        private readonly HttpClient _http = new();
        private readonly List<HttpResponseMessage> _streams = new();
        private readonly LiveHost _host;

        public ViewerCountTests() => _host = new(new LiveHostOptions { Port = _port, DataDir = _dir, LocalOnly = true });

        public void Dispose()
        {
            foreach (var s in _streams) s.Dispose();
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

        /// <summary>Opens a stream, leaves it open, and returns the count it is sent first.</summary>
        private async Task<string?> Open(string query)
        {
            var r = await _http.GetAsync($"http://localhost:{_port}/events{query}", HttpCompletionOption.ResponseHeadersRead);
            _streams.Add(r);
            var reader = new StreamReader(await r.Content.ReadAsStreamAsync());
            Assert.Equal("event: viewers", await reader.ReadLineAsync());
            return await reader.ReadLineAsync();
        }

        [Fact]
        public async Task A_tab_that_is_loaded_again_is_counted_once()
        {
            Assert.Equal("data: 1", await Open("?tab=a"));
            Assert.Equal("data: 1", await Open("?tab=a"));   // F5
            Assert.Equal("data: 2", await Open("?tab=b"));
            Assert.Equal("data: 3", await Open(""));         // a page from before the ids
            Assert.Equal("data: 4", await Open(""));
            Assert.EndsWith("viewers=4", await _http.GetStringAsync($"http://localhost:{_port}/health"));
        }
    }
}
