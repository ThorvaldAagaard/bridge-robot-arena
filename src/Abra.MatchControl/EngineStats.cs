using System.Collections.Concurrent;
using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>
    /// What the Engines page's cards show beside the servers (GET /api/engines/stats):
    /// <list type="bullet">
    /// <item><b>Resources.</b> The containers each engine runs in, with their memory limit and use and their CPU
    /// cap, as the hosts' agents report them every minute (image-update-agent.ps1, <see
    /// cref="HostImageReport.Containers"/>). An engine is matched to its containers by its URLs. An author's own
    /// server has none.</item> <item><b>Response times.</b> Every match SeatMatch finishes writes
    /// <c>*_timing.json</c> in its folder: per server (transport URL) the bids and cards it was asked for and
    /// the time it took (DecisionTimes.cs). Those of the matches that ended in the last <see cref="Days"/> days
    /// are added up per engine.</item>
    /// </list>
    /// </summary>
    public static class EngineStats
    {
        /// <summary>The response-time window.</summary>
        public const int Days = 7;
        /// <summary>The host the compose stack (and Match Control) runs on: a URL host with no dot is a container there.</summary>
        public static readonly string ComposeHost = Environment.GetEnvironmentVariable("COMPOSE_HOST_LABEL") is { Length: > 0 } h ? h : "local";

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private sealed record TimingEntry(string? Name, string? Transport, int BidCount, double BidTimeMs, int PlayCount, double PlayTimeMs);
        /// <summary>A timing file's entries, by path and write time: a finished match's files never change.</summary>
        private static readonly ConcurrentDictionary<string, (DateTime Written, List<TimingEntry> Entries)> TimingCache = new();

        public sealed record ContainerUse(string Room, string Host, string Name, string? Engine, long? MemUsedMiB, long? MemLimitMiB, double? Cpus, double? CpuPercent);
        public sealed record Times(int Matches, int Boards, int Bids, double? BidMs, int Cards, double? CardMs, double? SecondsPerBoard, double? SlowestCardMs, string? SlowestMatch);
        public sealed record EngineRow(string Name, double Load, List<ContainerUse> Containers, Times? Times);
        public sealed record HostRow(string Host, DateTime ReportedUtc, DockerVm? Vm, int Containers, long LimitSumMiB, List<string> Unlimited);

        /// <summary>The host label the agents use for a URL host: "192.168.1.20" -> ".20"; no dot -> the compose host.</summary>
        public static string? HostLabel(string urlHost)
        {
            if (!urlHost.Contains('.')) return ComposeHost;
            return EngineDef.IsPrivate(urlHost) ? urlHost[urlHost.LastIndexOf('.')..] : null;
        }

        /// <summary>The engine's containers among the hosts' reports, one per room URL that resolves to one.</summary>
        public static List<ContainerUse> ContainersOf(EngineDef e, IReadOnlyList<HostImageReport> hosts)
        {
            var list = new List<ContainerUse>();
            foreach (var (room, url) in new[] { ("open", e.Url), ("closed", e.ClosedUrl), ("backup", e.BackupUrl) })
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) continue;
                string? label = HostLabel(u.Host);
                var host = label == null ? null : hosts.FirstOrDefault(h => h.Host.Equals(label, StringComparison.OrdinalIgnoreCase));
                if (host?.Containers == null) continue;
                var c = !u.Host.Contains('.')
                    ? host.Containers.FirstOrDefault(x => x.Name.Equals(u.Host, StringComparison.OrdinalIgnoreCase))
                    : host.Containers.FirstOrDefault(x => x.Ports.Contains(u.Port));
                if (c == null || list.Any(x => x.Host == host.Host && x.Name == c.Name)) continue;
                list.Add(new ContainerUse(room, host.Host, c.Name, c.Engine, c.MemUsedMiB, c.MemLimitMiB, c.Cpus, c.CpuPercent));
            }
            return list;
        }

        /// <summary>Each host: its VM, how many containers, what their memory limits add up to, and which have none.</summary>
        public static List<HostRow> Hosts(IReadOnlyList<HostImageReport> hosts) => hosts
            .Where(h => h.Containers != null)
            .Select(h => new HostRow(h.Host, h.ReportedUtc, h.Vm, h.Containers!.Count,
                h.Containers.Where(c => c.Engine != "windows").Sum(c => c.MemLimitMiB ?? 0),
                h.Containers.Where(c => c.MemLimitMiB is null or 0).Select(c => c.Name).OrderBy(n => n).ToList()))
            .ToList();

        /// <summary>
        /// The engines' response times over the matches that ended in the last <see cref="Days"/> days. A timing entry
        /// belongs to the match's home or away engine whose URL it was sent to; seconds per board are the engine's
        /// thinking time per room per board (it sits at both tables), the figure the time control is set in.
        /// </summary>
        public static Dictionary<string, Times> ResponseTimes(IReadOnlyList<EngineDef> engines, IEnumerable<MatchJob> jobs, Func<MatchJob, string> folderOf, DateTime nowUtc)
        {
            var byName = engines.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
            var acc = new Dictionary<string, (int Matches, int Boards, int Bids, double BidMs, int Cards, double CardMs, double ThinkMs, int TimedBoards, double SlowCard, string? SlowMatch)>(StringComparer.OrdinalIgnoreCase);
            foreach (var job in jobs)
            {
                if (job.State != MatchState.Finished || job.EndedUtc is not { } ended || nowUtc - ended > TimeSpan.FromDays(Days)) continue;
                string dir = folderOf(job);
                if (!Directory.Exists(dir)) continue;
                var entries = Directory.EnumerateFiles(dir, "*_timing.json").SelectMany(ReadTiming).ToList();
                foreach (var side in new[] { job.Home, job.Away }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!byName.TryGetValue(side, out var e)) continue;
                    var urls = new[] { e.Url, e.ClosedUrl, e.BackupUrl }.Where(u => !string.IsNullOrEmpty(u)).Select(u => u!.TrimEnd('/')).ToList();
                    var mine = entries.Where(t => t.Transport != null && urls.Contains(t.Transport.TrimEnd('/'), StringComparer.OrdinalIgnoreCase)).ToList();
                    // Both teams on one server (Brill v Brill): the entries cannot be told apart.
                    if (mine.Count == 0 || job.Home.Equals(job.Away, StringComparison.OrdinalIgnoreCase)) continue;
                    acc.TryGetValue(side, out var a);
                    int bids = mine.Sum(t => t.BidCount), cards = mine.Sum(t => t.PlayCount);
                    double bidMs = mine.Sum(t => t.BidTimeMs), cardMs = mine.Sum(t => t.PlayTimeMs);
                    int played = job.Played ?? 0;
                    a.Matches++;
                    a.Boards += played;
                    a.Bids += bids; a.BidMs += bidMs; a.Cards += cards; a.CardMs += cardMs;
                    if (played > 0) { a.ThinkMs += bidMs + cardMs; a.TimedBoards += played; }
                    double matchCard = cards > 0 ? cardMs / cards : 0;
                    if (matchCard > a.SlowCard) { a.SlowCard = matchCard; a.SlowMatch = $"{job.Home} v {job.Away}, {ended:dd MMM HH:mm} UTC"; }
                    acc[side] = a;
                }
            }
            return acc.ToDictionary(kv => kv.Key, kv => new Times(kv.Value.Matches, kv.Value.Boards,
                kv.Value.Bids, kv.Value.Bids > 0 ? kv.Value.BidMs / kv.Value.Bids : null,
                kv.Value.Cards, kv.Value.Cards > 0 ? kv.Value.CardMs / kv.Value.Cards : null,
                kv.Value.TimedBoards > 0 ? kv.Value.ThinkMs / 1000.0 / (kv.Value.TimedBoards * 2) : null,
                kv.Value.SlowCard > 0 ? kv.Value.SlowCard : null, kv.Value.SlowMatch), StringComparer.OrdinalIgnoreCase);
        }

        private static List<TimingEntry> ReadTiming(string path)
        {
            try
            {
                var written = File.GetLastWriteTimeUtc(path);
                if (TimingCache.TryGetValue(path, out var hit) && hit.Written == written) return hit.Entries;
                var entries = JsonSerializer.Deserialize<List<TimingEntry>>(File.ReadAllText(path), Json) ?? new();
                TimingCache[path] = (written, entries);
                return entries;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
        }
    }
}
