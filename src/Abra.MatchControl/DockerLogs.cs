using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace Abra.MatchControl
{
    /// <summary>
    /// Reads a container's own log from the Docker engine. Used for the owner mails (RequestMail.cs): a robot
    /// that runs in a Linux container of our compose stack (BEN, Pidgin, BRL, Creole; engines.json
    /// <c>"container"</c>) has its log for the time the match ran sent to its owner.
    ///
    /// <para>Only reads. The socket would allow more -- whoever holds it controls the Docker engine -- which is
    /// one more reason Match Control stays on the LAN. No socket (a run outside the compose stack) = no logs,
    /// never an error.</para>
    /// </summary>
    public sealed class DockerLogs
    {
        public const string SocketPath = "/var/run/docker.sock";
        /// <summary>More than this is cut (the newest part kept): a log zip has to fit in a mail.</summary>
        private const int MaxBytes = 100 * 1024 * 1024;

        private readonly HttpClient? _http;

        public DockerLogs()
        {
            string socket = Environment.GetEnvironmentVariable("DOCKER_SOCKET") is { Length: > 0 } s ? s : SocketPath;
            if (!File.Exists(socket)) return;
            var handler = new SocketsHttpHandler
            {
                ConnectCallback = async (_, ct) =>
                {
                    var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await sock.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct).ConfigureAwait(false);
                        return new NetworkStream(sock, ownsSocket: true);
                    }
                    catch
                    {
                        sock.Dispose();
                        throw;
                    }
                },
            };
            _http = new HttpClient(handler) { BaseAddress = new Uri("http://docker/"), Timeout = TimeSpan.FromMinutes(2) };
        }

        public bool Available => _http != null;

        /// <summary>
        /// The container's stdout and stderr between the two times (UTC), each line with Docker's timestamp; null
        /// with the reason when it cannot be had.
        /// </summary>
        public async Task<(string? Text, string? Why)> ReadAsync(string container, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
        {
            if (_http == null) return (null, "the Docker socket is not available to Match Control");
            long since = new DateTimeOffset(DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
            long until = new DateTimeOffset(DateTime.SpecifyKind(toUtc, DateTimeKind.Utc)).ToUnixTimeSeconds() + 1;
            string url = $"containers/{Uri.EscapeDataString(container)}/logs?stdout=1&stderr=1&timestamps=1"
                + $"&since={since.ToString(CultureInfo.InvariantCulture)}&until={until.ToString(CultureInfo.InvariantCulture)}";
            try
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    return (null, $"Docker answered {(int)response.StatusCode} for container '{container}'");
                await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                // A container without a TTY multiplexes stdout and stderr: 8-byte frame headers
                // [stream, 0, 0, 0, size (big-endian uint32)] before each chunk. With a TTY it is the raw text.
                var (bytes, cut) = await ReadCappedAsync(stream, ct).ConfigureAwait(false);
                string text = LooksMultiplexed(bytes) ? Demultiplex(bytes) : Encoding.UTF8.GetString(bytes);
                if (cut) text += $"\n[... cut at {MaxBytes / 1048576} MB by Match Control]\n";
                return (text, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException or TaskCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                return (null, $"could not read the log of '{container}': {ex.Message}");
            }
        }

        /// <summary>The first <see cref="MaxBytes"/> of the stream (from the start, so the frames stay aligned), and whether it was cut.</summary>
        private static async Task<(byte[] Bytes, bool Cut)> ReadCappedAsync(Stream stream, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                int take = (int)Math.Min(n, MaxBytes - ms.Length);
                ms.Write(buffer, 0, take);
                if (ms.Length >= MaxBytes) return (ms.ToArray(), true);
            }
            return (ms.ToArray(), false);
        }

        /// <summary>
        /// The log without the container's health checks, which are most of an idle robot's log and none of what
        /// an owner wants: a health-check request's access line (<c>GET /health</c>, <c>/ready</c>; BEN's
        /// <c>/bid?user=healthcheck</c>), and the per-request lines BEN prints just before it ("Request took ...",
        /// "Available memory after request ..."). Everything else -- real requests and what the application writes --
        /// is kept. Returns the kept text and how many lines were dropped.
        /// </summary>
        public static (string Text, int Dropped) WithoutHealthChecks(string log)
        {
            var kept = new StringBuilder(log.Length);
            var pending = new List<string>();   // BEN's per-request lines, until we know which request they belong to
            int dropped = 0;
            foreach (var line in log.Split('\n'))
            {
                if (line.Length == 0) continue;
                if (IsRequestFooter(line)) { pending.Add(line); continue; }
                if (IsHealthCheck(line))
                {
                    dropped += 1 + pending.Count;
                    pending.Clear();
                    continue;
                }
                foreach (var p in pending) kept.Append(p).Append('\n');
                pending.Clear();
                kept.Append(line).Append('\n');
            }
            foreach (var p in pending) kept.Append(p).Append('\n');
            return (kept.ToString(), dropped);
        }

        private static bool IsHealthCheck(string line)
            => line.Contains("user=healthcheck", StringComparison.OrdinalIgnoreCase)
               || line.Contains("\"GET /health", StringComparison.Ordinal) || line.Contains("\"HEAD /health", StringComparison.Ordinal)
               || line.Contains("\"GET /ready", StringComparison.Ordinal);

        private static bool IsRequestFooter(string line)
            => line.Contains(" Request took ", StringComparison.Ordinal) || line.Contains(" Available memory after request", StringComparison.Ordinal);

        /// <summary>Whether the bytes start with a multiplexed frame header (stream 0-2, three zero bytes).</summary>
        internal static bool LooksMultiplexed(byte[] b) => b.Length >= 8 && b[0] <= 2 && b[1] == 0 && b[2] == 0 && b[3] == 0;

        /// <summary>The text of a multiplexed log stream, stdout and stderr interleaved as they came.</summary>
        internal static string Demultiplex(byte[] b)
        {
            var sb = new StringBuilder();
            int i = 0;
            while (i + 8 <= b.Length)
            {
                int size = (b[i + 4] << 24) | (b[i + 5] << 16) | (b[i + 6] << 8) | b[i + 7];
                i += 8;
                if (size < 0 || i + size > b.Length) size = b.Length - i;   // a frame cut short by the size cap
                sb.Append(Encoding.UTF8.GetString(b, i, size));
                i += size;
            }
            return sb.ToString();
        }
    }
}
