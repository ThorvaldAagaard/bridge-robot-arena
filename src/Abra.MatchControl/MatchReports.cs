using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>
    /// Files every finished match as a robot-study report. The same zip SeatMatch's <c>--report-dir</c> writes
    /// for a hand-started match.
    ///
    /// <para>In it: <c>match.pbn</c> (the audited PBN, written after the review), the run folder's other files
    /// (run.log, _match.txt, the review's JSON and log, alerts, gap files, timing), and <c>logs/&lt;engine&gt;/</c> with
    /// BOTH teams' own logs as <see cref="EngineLogs"/> collects them, plus <c>logs/README.txt</c> saying what was
    /// collected for each and why something was not. Internal: unlike the owner mails, both sides are in one file.</para>
    ///
    /// <para>A match is filed once its review is done or failed (or 10 minutes after it ended with no review). A
    /// continued match is filed again when the continuation ends, replacing its earlier report. Recorded in
    /// <c>&lt;data&gt;/reports.json</c>; the first run records the present, so old matches are not filed in bulk --
    /// <c>POST /api/matches/{id}/report</c> files one on demand.</para>
    /// </summary>
    public sealed class MatchReports : BackgroundService
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
        private const string SinceKey = "_since";

        private readonly MatchRunner _runner;
        private readonly MatchRunnerOptions _options;
        private readonly EngineLogs _logs;
        private readonly ILogger<MatchReports> _log;
        private readonly string _file;
        private readonly SemaphoreSlim _gate = new(1, 1);
        /// <summary>job id -> "&lt;continued run&gt;|&lt;report file&gt;"; <see cref="SinceKey"/> -> when filing started (ISO-8601 UTC).</summary>
        private readonly Dictionary<string, string> _filed = new();

        public string Dir { get; }

        public MatchReports(MatchRunner runner, MatchRunnerOptions options, EngineLogs logs, ILogger<MatchReports> log)
        {
            _runner = runner;
            _options = options;
            _logs = logs;
            _log = log;
            _file = Path.Combine(options.DataDir, "reports.json");
            Dir = Environment.GetEnvironmentVariable("MATCH_REPORTS_DIR") is { Length: > 0 } d ? d : Path.Combine(options.DataDir, "reports");
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            Load();
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await FileDueAsync(stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { _log.LogError(ex, "Match reports: a pass failed."); }
                try { await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>The reports in <see cref="Dir"/>, newest first.</summary>
        public IEnumerable<FileInfo> List()
            => Directory.Exists(Dir)
                ? new DirectoryInfo(Dir).EnumerateFiles("BrillTM_*.zip").OrderByDescending(f => f.LastWriteTimeUtc)
                : Enumerable.Empty<FileInfo>();

        private async Task FileDueAsync(CancellationToken ct)
        {
            var since = DateTime.Parse(Filed(SinceKey)!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            foreach (var job in _runner.Snapshot().Where(j => j.State == MatchState.Finished && j.Played is > 0 && j.EndedUtc >= since))
            {
                if (Filed(job.Id) is { } done && done.StartsWith(job.Continued.ToString(CultureInfo.InvariantCulture) + "|", StringComparison.Ordinal))
                    continue;
                // The review writes its audit into the PBN: wait for it, unless none came.
                bool reviewed = job.Analysis is AnalysisState.Done or AnalysisState.Failed
                                || (job.Analysis == null && job.EndedUtc < DateTime.UtcNow.AddMinutes(-10));
                if (!reviewed) continue;
                await FileAsync(job, ct).ConfigureAwait(false);
            }
        }

        /// <summary>Writes the job's report now (replacing an earlier one of the same job). The file name, or null with the reason.</summary>
        public async Task<(string? Name, string? Why)> FileAsync(MatchJob job, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (job.Recorded) return (null, "no robot played: the match was shown from a file");
                if (job.State != MatchState.Finished || job.Played is not > 0) return (null, "only a finished match with boards played is filed");
                string folder = _runner.FolderOf(job);
                string? pbn = _runner.MatchPbnPath(job);
                if (pbn == null || !File.Exists(pbn)) return (null, "the match PBN is missing");
                Directory.CreateDirectory(Dir);

                DateTime start = (job.StartedUtc ?? job.CreatedUtc).ToLocalTime();
                string name = $"BrillTM_{FileSafe(job.Home)}_versus_{FileSafe(job.Away)}_mc{FileSafe(job.Id)}_"
                              + $"{start.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}_"
                              + $"{DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.zip";
                string target = Path.Combine(Dir, name), tmp = target + ".part";

                List<EngineDef> catalog;
                try { catalog = EngineCatalog.Load(_options.DataDir); }
                catch (InvalidOperationException ex) { return (null, $"engines.json unreadable ({ex.Message})"); }

                await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    await AddAsync(zip, "match.pbn", () => File.OpenRead(pbn), ct).ConfigureAwait(false);
                    // The run folder's own files: logs, the review, gap files. Not the package zip (its contents are the
                    // decision logs below) and not SeatMatch's control files.
                    foreach (var f in Directory.EnumerateFiles(folder))
                    {
                        string n = Path.GetFileName(f);
                        if (f == pbn || n is "pace" or "pause" || n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string path = f;
                        await AddAsync(zip, "match/" + n, () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), ct).ConfigureAwait(false);
                    }
                    var readme = new StringBuilder();
                    readme.Append($"Logs of {job.Home} v {job.Away} (Match Control {job.Id}), {job.StartedUtc:yyyy-MM-dd HH:mm} to {job.EndedUtc:yyyy-MM-dd HH:mm} UTC.\n\n");
                    // Brill v Brill: one Brill engine's decision logs are both teams'; collected once.
                    foreach (var engineName in new[] { job.Home, job.Away }.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var engine = catalog.FirstOrDefault(e => e.Name.Equals(engineName, StringComparison.OrdinalIgnoreCase))?.For(job);
                        if (engine == null) { readme.Append($"{engineName}: not in engines.json any more; no logs.\n"); continue; }
                        EngineLogs.Set set;
                        try { set = await _logs.CollectAsync(folder, engine, job, ct).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            readme.Append($"{engine.Name}: could not be collected ({ex.Message}).\n");
                            continue;
                        }
                        foreach (var (entry, open) in set.Files)
                            await AddAsync(zip, $"logs/{FileSafe(engine.Name)}/{entry}", open, ct).ConfigureAwait(false);
                        if (set.Files.Count > 0)
                            readme.Append($"{engine.Name}: {string.Join("; ", set.What)}.\n");
                        else if (!engine.IsHostedHere)
                            readme.Append($"{engine.Name}: none -- it runs on its author's server ({engine.Url}), which keeps its own logs.\n");
                        else
                            readme.Append($"{engine.Name}: none{(set.Why != null ? $" ({set.Why})" : " -- engines.json gives it no \"container\" or \"logDirs\" to read")}.\n");
                    }
                    byte[] text = Encoding.UTF8.GetBytes(readme.ToString());
                    await AddAsync(zip, "logs/README.txt", () => new MemoryStream(text), ct).ConfigureAwait(false);
                }
                File.Move(tmp, target, overwrite: true);

                // The earlier report of this job (a continued match) goes: the new one holds the whole match.
                if (Filed(job.Id) is { } old && old.Split('|', 2) is [_, var oldName] && oldName != name)
                {
                    try { File.Delete(Path.Combine(Dir, oldName)); }
                    catch (IOException) { }
                }
                lock (_filed) _filed[job.Id] = $"{job.Continued.ToString(CultureInfo.InvariantCulture)}|{name}";
                Save();
                _log.LogInformation("Match {Id} filed as report {Name} ({Mb:0.0} MB).", job.Id, name, new FileInfo(target).Length / 1048576.0);
                return (name, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Match {Id}: report not filed: {Message}", job.Id, ex.Message);
                return (null, ex.Message);
            }
            finally
            {
                _gate.Release();
            }
        }

        private string? Filed(string key)
        {
            lock (_filed) return _filed.TryGetValue(key, out var v) ? v : null;
        }

        private static async Task AddAsync(ZipArchive zip, string entry, Func<Stream> open, CancellationToken ct)
        {
            await using var source = open();
            await using var target = zip.CreateEntry(entry, CompressionLevel.Optimal).Open();
            await source.CopyToAsync(target, ct).ConfigureAwait(false);
        }

        /// <summary>As SeatMatch's MatchPackage names a report: letters, digits, '-' and '.'; anything else '_'.</summary>
        internal static string FileSafe(string s)
            => new string(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_').ToArray());

        /// <summary>Reads what was filed; with no file yet, records the present, so the matches already played are not filed in bulk.</summary>
        private void Load()
        {
            try
            {
                if (File.Exists(_file))
                    foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_file), Json) ?? new())
                        _filed[k] = v;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogError("Match reports: cannot read {File} ({Message}); starting from now.", _file, ex.Message);
                _filed.Clear();
            }
            if (Filed(SinceKey) == null)
            {
                lock (_filed) _filed[SinceKey] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                Save();
            }
        }

        private void Save()
        {
            try
            {
                string tmp = _file + ".tmp";
                string text;
                lock (_filed) text = JsonSerializer.Serialize(_filed, Json);
                File.WriteAllText(tmp, text);
                File.Move(tmp, _file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogError("Match reports: cannot save {File}: {Message}", _file, ex.Message);
            }
        }
    }
}
