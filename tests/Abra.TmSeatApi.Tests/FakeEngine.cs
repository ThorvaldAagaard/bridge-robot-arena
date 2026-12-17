using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Abra.TmSeatApi.Tests
{
    /// <summary>A Table Manager robot at one seat, played by the test: it says and hears the protocol's lines.</summary>
    internal sealed class FakeEngine : IDisposable
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
        private readonly TcpClient _client = new();
        private StreamReader _reader = null!;

        /// <summary>A free port, to be given to the robot that listens on it.</summary>
        public static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        /// <summary>Connects as soon as the robot listens, which it does when it is first asked something.</summary>
        public static async Task<FakeEngine> ConnectAsync(int port)
        {
            for (var until = DateTime.UtcNow + Patience; ;)
            {
                var engine = new FakeEngine();
                try
                {
                    await engine._client.ConnectAsync(IPAddress.Loopback, port);
                    engine._reader = new StreamReader(engine._client.GetStream(), Encoding.Latin1);
                    return engine;
                }
                catch (SocketException) when (DateTime.UtcNow < until)
                {
                    engine.Dispose();
                    await Task.Delay(50);
                }
            }
        }

        public async Task SayAsync(string line) => await _client.GetStream().WriteAsync(Encoding.Latin1.GetBytes(line + "\r\n"));

        public async Task HearAsync(string expected) => Assert.Equal(expected, await _reader.ReadLineAsync().WaitAsync(Patience));

        public async Task SitAsync(string seat, int version = 19, string? asks = null)
        {
            await SayAsync($"Connecting \"Test\" as {asks ?? seat} using protocol version {version}");
            await HearAsync($"{seat} (\"Test\") seated");
            await SayAsync($"{seat} ready for teams");
            Assert.StartsWith("Teams : N/S : ", await _reader.ReadLineAsync().WaitAsync(Patience));
            await SayAsync($"{seat} ready to start");
        }

        public async Task TakeBoardAsync(string seat, string board, string cards)
        {
            await HearAsync("Start of board");
            await SayAsync($"{seat} ready for deal");
            await HearAsync(board);
            await SayAsync($"{seat} ready for cards");
            await HearAsync($"{seat}'s cards : {cards}");
        }

        public void Dispose() => _client.Dispose();
    }
}
