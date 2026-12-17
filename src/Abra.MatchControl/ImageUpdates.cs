using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>What one host's image-update job for one robot last did, as the host's agent reports it.</summary>
    public sealed class RobotImageStatus
    {
        /// <summary>The job's robot name: RoboBridge, Lia, BBAZBridge, Creole, BEN, Rusty.</summary>
        public string Robot { get; set; } = "";
        /// <summary>The scheduled task's name on the host.</summary>
        public string? Task { get; set; }
        /// <summary>The task's state: Ready, Running, Disabled.</summary>
        public string? State { get; set; }
        public DateTime? LastRunUtc { get; set; }
        public int? LastResult { get; set; }
        /// <summary>When this host's containers last moved to a new build (the job's log).</summary>
        public DateTime? UpdatedUtc { get; set; }
        /// <summary>The build the containers run, as the job's log or the image says it.</summary>
        public string? Version { get; set; }
        /// <summary>The job log's last line: what it did, or why it did not.</summary>
        public string? LastLine { get; set; }
        /// <summary>Set when an open daily is part-played by this robot on this host: why the daily's container must not change now.</summary>
        public string? Daily { get; set; }
    }

    /// <summary>One host's report: every robot image job it has.</summary>
    public sealed class HostImageReport
    {
        public string Host { get; set; } = "";
        public DateTime ReportedUtc { get; set; }
        public List<RobotImageStatus> Robots { get; set; } = new();
        /// <summary>Every running container on the host, both Docker engines: limits and use (EngineStats.cs). Null = not reported.</summary>
        public List<HostContainer>? Containers { get; set; }
        /// <summary>The Docker VM's own memory and CPUs. Null = not reported.</summary>
        public DockerVm? Vm { get; set; }
    }

    /// <summary>One running container as the host's agent sees it (docker ps / inspect / stats).</summary>
    public sealed class HostContainer
    {
        public string Name { get; set; } = "";
        /// <summary>"linux" or "windows": the Docker engine it runs on.</summary>
        public string? Engine { get; set; }
        /// <summary>Host ports it publishes.</summary>
        public List<int> Ports { get; set; } = new();
        public long? MemUsedMiB { get; set; }
        /// <summary>Its memory limit; null = none (it may take the whole VM).</summary>
        public long? MemLimitMiB { get; set; }
        /// <summary>Its CPU cap in cores (--cpus, or Windows' --cpu-count); null = none.</summary>
        public double? Cpus { get; set; }
        /// <summary>CPU use now, percent of one core (docker stats).</summary>
        public double? CpuPercent { get; set; }
    }

    /// <summary>The Docker VM (WSL) of a host: memory in use (total - available), swap, CPUs.</summary>
    public sealed class DockerVm
    {
        public long MemUsedMiB { get; set; }
        public long MemTotalMiB { get; set; }
        public long SwapUsedMiB { get; set; }
        public long SwapTotalMiB { get; set; }
        public int? Cpus { get; set; }
    }

    public enum ImageUpdateState { Pending, Offered, Started, Done, Failed }

    /// <summary>The agent's answer to an offered request (POST /api/image-updates/requests/{id}/ack).</summary>
    public sealed class ImageUpdateAck
    {
        public bool Started { get; set; }
        /// <summary>Not now (the task is already running): offer it again on the next report.</summary>
        public bool Retry { get; set; }
        public string? Message { get; set; }
    }

    /// <summary>A click on Update: one host's image job for one robot, to be started by that host's agent.</summary>
    public sealed class ImageUpdateRequest
    {
        public string Id { get; set; } = "";
        public string Robot { get; set; } = "";
        public string Host { get; set; } = "";
        /// <summary>The job runs with -Force: no wait for a match or a daily that plays the robot, and a rejected build is tried again.</summary>
        public bool Force { get; set; }
        public DateTime RequestedUtc { get; set; }
        [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
        public ImageUpdateState State { get; set; }
        public DateTime? OfferedUtc { get; set; }
        public DateTime? StartedUtc { get; set; }
        public DateTime? EndedUtc { get; set; }
        public string? Message { get; set; }
    }

    /// <summary>
    /// The Engines box's Update button. The robots that follow their author's image are updated by a scheduled
    /// task on each container host. Match Control runs in a Linux container and cannot start a Windows task, so
    /// each host runs an agent that reports what its jobs last did and collects the requests for it; it starts
    /// the task, with a one-off force flag when asked.
    ///
    /// <para>Kept in <c>image-updates.json</c> in the data folder. Thread-safe.</para>
    /// </summary>
    public sealed class ImageUpdates
    {
        /// <summary>engines.json name -> the image job that updates it. BENCB is BEN's image, re-created with it.</summary>
        public static readonly IReadOnlyDictionary<string, string> RobotOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["RoboBridge"] = "RoboBridge",
            ["Lia"] = "Lia",
            ["BBAZBridge"] = "BBAZBridge",
            ["Creole"] = "Creole",
            ["BEN"] = "BEN",
            ["BENCB"] = "BEN",
            ["Rusty"] = "Rusty",
            ["CardBot"] = "CardBot",
        };

        /// <summary>A host that has not reported for this long is not sent a request (its agent is not running).</summary>
        public static readonly TimeSpan AgentStale = TimeSpan.FromMinutes(10);
        /// <summary>An offered request not acknowledged in this time is offered again.</summary>
        public static readonly TimeSpan OfferTimeout = TimeSpan.FromMinutes(3);
        /// <summary>A started request whose task never shows a run after it is given up.</summary>
        public static readonly TimeSpan StartTimeout = TimeSpan.FromHours(2);
        private const int KeepRequests = 50;

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
        private readonly object _lock = new();
        private readonly string? _file;
        private Stored _data = new();

        private sealed class Stored
        {
            public Dictionary<string, HostImageReport> Hosts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public List<ImageUpdateRequest> Requests { get; set; } = new();
        }

        /// <summary>Kept in memory only (the tests).</summary>
        public ImageUpdates() { }

        public ImageUpdates(MatchRunnerOptions options)
        {
            _file = Path.Combine(options.DataDir, "image-updates.json");
            try
            {
                if (File.Exists(_file)) _data = JsonSerializer.Deserialize<Stored>(File.ReadAllText(_file), Json) ?? new();
                _data.Hosts = new(_data.Hosts, StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException) { _data = new(); }
        }

        /// <summary>The hosts' reports and the latest requests, newest first.</summary>
        public (List<HostImageReport> Hosts, List<ImageUpdateRequest> Requests) Snapshot()
        {
            lock (_lock)
                return (_data.Hosts.Values.OrderBy(h => h.Host, StringComparer.OrdinalIgnoreCase).Select(Clone).ToList(),
                        _data.Requests.OrderByDescending(r => r.RequestedUtc).Select(Clone).ToList());
        }

        /// <summary>
        /// The Update button. Refused (with the reason, and whether Force would get past it) when no host's agent has
        /// reported the robot lately, when an update of it is already under way, or -- without <paramref name="force"/> --
        /// when a match is playing it or a host has an open daily part-played by it.
        /// </summary>
        public (List<ImageUpdateRequest>? Created, string? Refused, bool ForceHelps) Request(
            string robot, bool force, IEnumerable<MatchJob> matches, DateTime nowUtc)
        {
            var engines = RobotOf.Where(kv => kv.Value.Equals(robot, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
            if (engines.Count == 0) return (null, $"{robot} is not updated from an image here.", false);
            robot = RobotOf[engines[0]];
            lock (_lock)
            {
                var hosts = _data.Hosts.Values
                    .Where(h => nowUtc - h.ReportedUtc < AgentStale && h.Robots.Any(r => r.Robot.Equals(robot, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (hosts.Count == 0)
                    return (null, $"No host has reported a {robot} image job in the last {AgentStale.TotalMinutes:0} minutes: is the agent (image-update-agent.ps1) running there?", false);
                var open = _data.Requests.FirstOrDefault(r => r.Robot.Equals(robot, StringComparison.OrdinalIgnoreCase)
                                                              && r.State is ImageUpdateState.Pending or ImageUpdateState.Offered or ImageUpdateState.Started);
                if (open != null) return (null, $"{robot} is already being updated on {open.Host} ({open.State}, asked {open.RequestedUtc:HH:mm} UTC).", false);
                if (!force)
                {
                    var why = new List<string>();
                    foreach (var m in matches.Where(m => m.State == MatchState.Running && !m.Paused
                                                         && (engines.Contains(m.Home, StringComparer.OrdinalIgnoreCase) || engines.Contains(m.Away, StringComparer.OrdinalIgnoreCase))))
                        why.Add($"{m.Home} v {m.Away} is playing");
                    foreach (var h in hosts)
                        if (h.Robots.First(r => r.Robot.Equals(robot, StringComparison.OrdinalIgnoreCase)).Daily is { Length: > 0 } daily)
                            why.Add($"{h.Host}: {daily}");
                    if (why.Count > 0) return (null, string.Join("; ", why), true);
                }
                var created = hosts.Select(h => new ImageUpdateRequest
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Robot = robot,
                    Host = h.Host,
                    Force = force,
                    RequestedUtc = nowUtc,
                    State = ImageUpdateState.Pending,
                }).ToList();
                _data.Requests.AddRange(created);
                Trim();
                Save();
                return (created.Select(Clone).ToList(), null, false);
            }
        }

        /// <summary>
        /// A host's agent reports: its report is kept, the requests it has started are closed when the task's run after
        /// them is over, and the requests waiting for it are returned (and marked offered).
        /// </summary>
        public List<ImageUpdateRequest> Report(HostImageReport report, DateTime nowUtc)
        {
            report.ReportedUtc = nowUtc;
            lock (_lock)
            {
                _data.Hosts[report.Host] = report;
                foreach (var r in _data.Requests.Where(r => r.Host.Equals(report.Host, StringComparison.OrdinalIgnoreCase)))
                {
                    var status = report.Robots.FirstOrDefault(s => s.Robot.Equals(r.Robot, StringComparison.OrdinalIgnoreCase));
                    if (r.State == ImageUpdateState.Started && r.StartedUtc is { } started)
                    {
                        // The task's run after the request has ended: done, with what its log says.
                        bool ran = status?.LastRunUtc is { } last && last >= started.AddMinutes(-1);
                        if (status != null && ran && !string.Equals(status.State, "Running", StringComparison.OrdinalIgnoreCase))
                        {
                            r.State = status.LastResult is null or 0 ? ImageUpdateState.Done : ImageUpdateState.Failed;
                            r.EndedUtc = nowUtc;
                            r.Message = status.LastLine;
                        }
                        else if (!ran && nowUtc - started > StartTimeout)
                        {
                            r.State = ImageUpdateState.Failed;
                            r.EndedUtc = nowUtc;
                            r.Message = "the task never ran";
                        }
                    }
                    else if (r.State == ImageUpdateState.Offered && r.OfferedUtc is { } offered && nowUtc - offered > OfferTimeout)
                        r.State = ImageUpdateState.Pending;
                }
                var due = _data.Requests.Where(r => r.State == ImageUpdateState.Pending && r.Host.Equals(report.Host, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var r in due) { r.State = ImageUpdateState.Offered; r.OfferedUtc = nowUtc; }
                Save();
                return due.Select(Clone).ToList();
            }
        }

        /// <summary>The agent's answer to an offered request: started, or not now (offered again later), or failed.</summary>
        public bool Acknowledge(string id, bool started, bool retry, string? message, DateTime nowUtc)
        {
            lock (_lock)
            {
                var r = _data.Requests.FirstOrDefault(x => x.Id == id);
                if (r == null) return false;
                r.Message = message;
                if (started) { r.State = ImageUpdateState.Started; r.StartedUtc = nowUtc; }
                else if (retry) r.State = ImageUpdateState.Pending;
                else { r.State = ImageUpdateState.Failed; r.EndedUtc = nowUtc; }
                Save();
                return true;
            }
        }

        private void Trim()
        {
            var old = _data.Requests.Where(r => r.State is ImageUpdateState.Done or ImageUpdateState.Failed)
                .OrderByDescending(r => r.RequestedUtc).Skip(KeepRequests).ToHashSet();
            _data.Requests.RemoveAll(old.Contains);
        }

        private void Save()
        {
            if (_file == null) return;
            string tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_data, Json));
            File.Move(tmp, _file, overwrite: true);
        }

        private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;
    }
}
