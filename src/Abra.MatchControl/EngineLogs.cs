using System.Text;

namespace Abra.MatchControl
{
    /// <summary>
    /// One engine's own logs from one match, as files ready to zip: the owner mails (RequestMail.cs) send them to the
    /// engine's owner, and the match report (MatchReports.cs) files both teams' together.
    /// <list type="bullet">
    /// <item>a Brill engine: Brill.Service's decision logs (SeatMatch copies them into <c>&lt;pbn&gt;_logs</c>,
    /// fetched from Brill.Service seats only, so none is an opponent's);</item>
    /// <item>an engine in a Linux container of our compose stack (engines.json <c>"container"</c>: BEN, Pidgin,
    /// BRL, Creole): that container's log from the match's start to its end (<see cref="DockerLogs"/>), health
    /// checks left out;</item>
    /// <item>a robot in a Windows container on the match PC with engines.json <c>"logDirs"</c> (RoboBridge, and the
    /// Abra.TmSeatApi robots that write <c>TM_LOG_DIR</c>): its own daily trace files, cut to the same span
    /// (<see cref="TraceLogs"/>).</item>
    /// </list>
    /// </summary>
    public sealed class EngineLogs
    {
        private readonly DockerLogs _docker;
        private readonly ILogger<EngineLogs> _log;

        public EngineLogs(DockerLogs docker, ILogger<EngineLogs> log)
        {
            _docker = docker;
            _log = log;
        }

        /// <summary>What was collected: the files (zip entry and how to open it), what they are in words, and why a source gave nothing.</summary>
        public sealed record Set(List<(string Entry, Func<Stream> Open)> Files, List<string> What, string? Why);

        /// <summary>The engine's own logs for the run of <paramref name="job"/> in <paramref name="folder"/>.</summary>
        public async Task<Set> CollectAsync(string folder, EngineDef engine, MatchJob job, CancellationToken ct)
        {
            var files = new List<(string Entry, Func<Stream> Open)>();
            var what = new List<string>();
            if (engine.Kind == "brill")
            {
                int before = files.Count;
                foreach (var dir in Directory.EnumerateDirectories(folder, "*_logs"))
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        string path = f;
                        files.Add((Path.GetFileName(dir) + "/" + Path.GetRelativePath(dir, f).Replace(Path.DirectorySeparatorChar, '/'), () => File.OpenRead(path)));
                    }
                if (files.Count > before) what.Add($"every decision log {engine.Name} wrote for its seats");
            }
            string? why = null;
            // The run's own span. A continued match's earlier runs are before StartedUtc and not included.
            DateTime from = job.StartedUtc ?? job.CreatedUtc, to = job.EndedUtc ?? DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(engine.Container))
            {
                var (raw, rawWhy) = await _docker.ReadAsync(engine.Container, from, to, ct).ConfigureAwait(false);
                // What the application wrote, without the health checks (most of an idle log). Nothing left = nothing sent.
                string? text = raw == null ? null : DockerLogs.WithoutHealthChecks(raw).Text;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(text);
                    files.Add(($"{engine.Container}-container.log", () => new MemoryStream(bytes)));
                    what.Add($"the log of {engine.Name}'s container from {from:yyyy-MM-dd HH:mm} to {to:HH:mm} UTC, health checks left out (other matches it played at the same time are in it too)");
                }
                else if (raw != null)
                {
                    why = "its container wrote nothing in that time but health checks";
                }
                else
                {
                    why = rawWhy;
                    _log.LogWarning("No container log for {Engine}: {Why}", engine.Name, rawWhy);
                }
            }
            // A robot in a Windows container on the match PC: its own trace files, cut to the span.
            foreach (var dir in engine.LogDirs ?? Array.Empty<string>())
            {
                var (text, traceWhy) = TraceLogs.Read(dir, from, to);
                string name = Path.GetFileName(dir.TrimEnd('/', '\\'));
                if (text != null)
                {
                    files.Add(($"{name}-trace.txt", () => new MemoryStream(text)));
                    what.Add($"the trace {engine.Name}'s {name} container wrote from {from:yyyy-MM-dd HH:mm} to {to:HH:mm} UTC");
                }
                else
                {
                    why ??= traceWhy;
                    _log.LogWarning("No trace from {Dir} for {Engine}: {Why}", dir, engine.Name, traceWhy);
                }
            }
            return new Set(files, what, why);
        }
    }
}
