using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>
    /// <c>--docker-view</c>: a small program of its own (docker-compose.docker.yml) that looks at Docker for Match
    /// Control. Whoever can use the Docker socket controls the whole computer, so Match Control never gets it. This
    /// program holds it, takes no orders, and answers one question, <c>GET /containers</c>, with the running containers'
    /// name, image, memory and CPU (<see cref="DockerSnapshot"/>) -- never their settings, where passwords are.
    /// </summary>
    public static class DockerView
    {
        public const int Port = 8096;
        private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

        public static async Task<int> RunAsync()
        {
            string socket = Environment.GetEnvironmentVariable("DOCKER_SOCKET") is { Length: > 0 } s ? s : DockerLogs.SocketPath;
            if (!File.Exists(socket))
            {
                Console.Error.WriteLine($"There is no Docker socket at {socket}.");
                return 2;
            }
            using var docker = new HttpClient(new SocketsHttpHandler
            {
                ConnectCallback = async (_, ct) =>
                {
                    var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try { await sock.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct).ConfigureAwait(false); }
                    catch { sock.Dispose(); throw; }
                    return new NetworkStream(sock, ownsSocket: true);
                },
            }) { BaseAddress = new Uri("http://docker/"), Timeout = TimeSpan.FromSeconds(20) };

            var builder = WebApplication.CreateSlimBuilder();
            var app = builder.Build();
            var one = new SemaphoreSlim(1, 1);
            DockerSnapshot? last = null;
            DateTime at = default;
            app.MapGet("/health", () => "ok");
            app.MapGet("/containers", async (CancellationToken ct) =>
            {
                await one.WaitAsync(ct);
                try
                {
                    if (last == null || DateTime.UtcNow - at > Fresh) (last, at) = (await ReadAsync(docker, ct), DateTime.UtcNow);
                    return Results.Ok(last);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                {
                    return Results.Problem($"Docker did not answer: {ex.Message}", statusCode: 502);
                }
                finally { one.Release(); }
            });
            Console.WriteLine($"{Abra.Shared.AbraInfo.Title}: looking at Docker, on port {Port}.");
            await app.RunAsync($"http://+:{Port}");
            return 0;
        }

        internal static async Task<DockerSnapshot> ReadAsync(HttpClient docker, CancellationToken ct)
        {
            async Task<JsonElement?> Get(string path)
            {
                using var r = await docker.GetAsync(path, ct).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) return null;   // gone since the list was made
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                return doc.RootElement.Clone();
            }
            var list = await Get("containers/json").ConfigureAwait(false) ?? throw new HttpRequestException("no list of containers");
            string? project = await Get($"containers/{Environment.MachineName}/json").ConfigureAwait(false) is { } self ? Label(self, "com.docker.compose.project") : null;
            var containers = await Task.WhenAll(list.EnumerateArray().Select(c => c.GetProperty("Id").GetString()!).Select(async id =>
            {
                if (await Get($"containers/{id}/json").ConfigureAwait(false) is not { } c) return null;
                var image = await Get($"images/{c.GetProperty("Image").GetString()}/json").ConfigureAwait(false);
                return Container(c, image, await Get($"containers/{id}/stats?stream=false").ConfigureAwait(false), project);
            })).ConfigureAwait(false);
            return new DockerSnapshot(containers.OfType<LocalContainer>().OrderBy(c => c.Name, StringComparer.Ordinal).ToList(), Machine());
        }

        /// <summary>What is told of a container. The compose service's name only in ABRA's own project: another project's is not a name ABRA can reach.</summary>
        internal static LocalContainer Container(JsonElement c, JsonElement? image, JsonElement? stats, string? ownProject)
        {
            var host = c.GetProperty("HostConfig");
            string? project = Label(c, "com.docker.compose.project"), service = Label(c, "com.docker.compose.service");
            var ports = new List<int>();
            if (c.TryGetProperty("NetworkSettings", out var net) && net.TryGetProperty("Ports", out var p) && p.ValueKind == JsonValueKind.Object)
                foreach (var binding in p.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Array).SelectMany(x => x.Value.EnumerateArray()))
                    if (int.TryParse(binding.GetProperty("HostPort").GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) && !ports.Contains(port)) ports.Add(port);
            long limit = Number(host, "Memory") ?? 0;
            var (used, cpu) = Use(stats);
            return new LocalContainer(
                c.GetProperty("Name").GetString()!.TrimStart('/'), project != null && project == ownProject ? service : null, service != null,
                c.GetProperty("Config").GetProperty("Image").GetString()!,
                image is { } i && i.TryGetProperty("RepoDigests", out var d) && d.ValueKind == JsonValueKind.Array ? d.EnumerateArray().Select(x => x.GetString()!).ToList() : new(),
                image is { } m && m.TryGetProperty("Created", out var made) && made.TryGetDateTime(out var t) ? t.ToUniversalTime() : null,
                ports, used / 1048576, limit > 0 ? limit / 1048576 : null,
                Number(host, "NanoCpus") is > 0 and var nano ? nano / 1e9 : null, cpu);
        }

        /// <summary>Memory as "docker stats" shows it (the file cache it can give back not counted), and CPU in percent of one core.</summary>
        internal static (long? Memory, double? CpuPercent) Use(JsonElement? stats)
        {
            if (stats is not { } s) return (null, null);
            long? memory = null;
            if (s.TryGetProperty("memory_stats", out var mem) && Number(mem, "usage") is { } usage)
                memory = Math.Max(0, usage - (mem.TryGetProperty("stats", out var ms) ? Number(ms, "inactive_file") ?? Number(ms, "total_inactive_file") ?? 0 : 0));
            double? cpu = null;
            if (s.TryGetProperty("cpu_stats", out var now) && s.TryGetProperty("precpu_stats", out var before)
                && Number(now, "system_cpu_usage") is { } system && Number(before, "system_cpu_usage") is { } system0 && system > system0)
            {
                long used = (Number(now.GetProperty("cpu_usage"), "total_usage") ?? 0) - (Number(before.GetProperty("cpu_usage"), "total_usage") ?? 0);
                cpu = Math.Round(100.0 * used / (system - system0) * (Number(now, "online_cpus") ?? 1), 1);
            }
            return (memory, cpu);
        }

        /// <summary>The computer's own memory: /proc/meminfo is not the container's.</summary>
        private static DockerVm? Machine()
        {
            try
            {
                var kib = File.ReadAllLines("/proc/meminfo").Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
                    .ToDictionary(p => p[0], p => long.TryParse(p[1].Replace("kB", "").Trim(), out long n) ? n : 0);
                return new DockerVm
                {
                    MemTotalMiB = kib["MemTotal"] / 1024, MemUsedMiB = (kib["MemTotal"] - kib["MemAvailable"]) / 1024,
                    SwapTotalMiB = kib["SwapTotal"] / 1024, SwapUsedMiB = (kib["SwapTotal"] - kib["SwapFree"]) / 1024, Cpus = Environment.ProcessorCount,
                };
            }
            catch (Exception ex) when (ex is IOException or KeyNotFoundException or UnauthorizedAccessException) { return null; }
        }

        private static long? Number(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (v.TryGetInt64(out long n) ? n : (long)v.GetDouble()) : null;

        private static string? Label(JsonElement c, string name)
            => c.GetProperty("Config").TryGetProperty("Labels", out var l) && l.ValueKind == JsonValueKind.Object && l.TryGetProperty(name, out var v) ? v.GetString() : null;
    }

    /// <param name="Service">Its name in ABRA's own compose project, where ABRA reaches it by that name; else null.</param>
    /// <param name="Compose">Started by some docker-compose.yml.</param>
    /// <param name="Digests">What the image is called in its registry ("ghcr.io/x/y@sha256:..."); none = made on this computer.</param>
    public sealed record LocalContainer(string Name, string? Service, bool Compose, string Image, List<string> Digests, DateTime? ImageMadeUtc,
                                        List<int> Ports, long? MemUsedMiB, long? MemLimitMiB, double? Cpus, double? CpuPercent);

    /// <summary>The computer ABRA runs on: memory in use (total - available), swap, CPUs.</summary>
    public sealed class DockerVm
    {
        public long MemUsedMiB { get; set; }
        public long MemTotalMiB { get; set; }
        public long SwapUsedMiB { get; set; }
        public long SwapTotalMiB { get; set; }
        public int? Cpus { get; set; }
    }

    public sealed record DockerSnapshot(List<LocalContainer> Containers, DockerVm? Machine);
}
