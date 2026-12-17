using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using SeatApi;

namespace Abra.SeatMatch
{
    /// <summary>
    /// Everything someone reviewing a match needs, in one file they can be sent: the PBN, what the
    /// console printed, the service's decision logs, and the facts about the run that are written
    /// nowhere else -- which build answered, which systems it held, what the foreign engine was
    /// configured to play.
    ///
    /// <para>Those facts decide how a result can be read. SeatMatch left the reviewer to ask.</para>
    ///
    /// <list type="bullet">
    /// <item><c>&lt;out&gt;_console.log</c> -- a tee of stdout and stderr from the moment the run
    /// starts, so the scoresheet, the result and any VOID board are on disk however the run was
    /// started.</item>
    /// <item><c>&lt;out&gt;_match.txt</c> -- the context, written BEFORE the first board so a run
    /// that dies still has it.</item>
    /// <item><c>&lt;out&gt;.zip</c> -- built when the process leaves Main, on every path: the PBN,
    /// the two files above, the Table Manager engines' INI files and the service-log folder.</item>
    /// </list>
    /// </summary>
    internal sealed class MatchPackage : IDisposable
    {
        private readonly string _pbnPath;
        private readonly string? _serviceLogFolder;
        private readonly TextWriter _originalOut;
        private readonly TextWriter _originalError;
        private readonly StreamWriter _consoleFile;
        private readonly List<(string Source, string EntryName)> _engineFiles = new();
        private bool _disposed;

        private MatchPackage(string pbnPath, string? serviceLogFolder)
        {
            _pbnPath = Path.GetFullPath(pbnPath);
            _serviceLogFolder = serviceLogFolder;
            string basePath = Path.Combine(
                Path.GetDirectoryName(_pbnPath) ?? ".",
                Path.GetFileNameWithoutExtension(_pbnPath));
            ConsolePath = basePath + "_console.log";
            ContextPath = basePath + "_match.txt";
            ZipPath = basePath + ".zip";

            Directory.CreateDirectory(Path.GetDirectoryName(_pbnPath) ?? ".");
            _consoleFile = new StreamWriter(ConsolePath, append: false, new UTF8Encoding(true)) { AutoFlush = true };
            _originalOut = Console.Out;
            _originalError = Console.Error;
            // Synchronized: under --parallel-rooms both rooms report into the console at once.
            Console.SetOut(TextWriter.Synchronized(new TeeWriter(_originalOut, _consoleFile)));
            Console.SetError(TextWriter.Synchronized(new TeeWriter(_originalError, _consoleFile)));
        }

        public string ConsolePath { get; }
        public string ContextPath { get; }
        public string ZipPath { get; }

        /// <summary>When the run started: the &lt;start&gt; part of a report zip's name.</summary>
        private readonly DateTime _started = DateTime.Now;

        private string? _reportDir, _reportName;
        private bool _complete;

        /// <summary>
        /// Only a match that ran to its end is filed (<see cref="MarkComplete"/>): a Ctrl+C'd half match would
        /// enter the study's board set as if it were a whole one.
        /// </summary>
        public void SetReport(string folder, string label, string home, string away)
        {
            _reportDir = folder;
            _reportName = $"BrillTM_{FileSafe(home)}_versus_{FileSafe(away)}_{FileSafe(label)}_"
                + _started.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        }

        /// <summary>The match was played to its last board; the report may be filed.</summary>
        public void MarkComplete() => _complete = true;

        private static string FileSafe(string s)
            => new string(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_').ToArray());

        private void WriteReport()
        {
            if (_reportDir == null || _reportName == null) return;
            if (!_complete)
            {
                Console.WriteLine($"  Report: not filed in {_reportDir} -- the match did not run to its end.");
                return;
            }
            try
            {
                Directory.CreateDirectory(_reportDir);
                string path = Path.Combine(_reportDir,
                    $"{_reportName}_{DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.zip");
                File.Copy(ZipPath, path, overwrite: false);
                string pbnEntry = Path.GetFileName(_pbnPath);
                if (!string.Equals(pbnEntry, "match.pbn", StringComparison.OrdinalIgnoreCase))
                {
                    using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
                    zip.GetEntry(pbnEntry)?.Delete();
                    zip.CreateEntryFromFile(_pbnPath, "match.pbn", CompressionLevel.Optimal);
                }
                Console.WriteLine($"  Report: {path}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Console.Error.WriteLine($"  Report: could not be filed in {_reportDir} ({ex.Message}). {ZipPath} holds the same match.");
            }
        }

        /// <summary>Adds a file that exists beside the run -- a started service's console log -- to the zip.</summary>
        public void AddFile(string source, string entryName) => _engineFiles.Add((source, entryName));

        /// <summary>Starts teeing the console. Call as soon as the PBN path is known.</summary>
        public static MatchPackage Start(string pbnPath, string? serviceLogFolder)
            => new(pbnPath, serviceLogFolder);

        /// <summary>
        /// Writes <c>&lt;out&gt;_match.txt</c>. Best effort throughout: a service that does not
        /// answer <c>/version</c> is recorded as such, never a reason not to play.
        /// </summary>
        public async Task WriteContextAsync(
            string[] args, MatchOptions options, string boardSource, CancellationToken cancellationToken)
        {
            var sb = new StringBuilder();
            string version = Assembly.GetEntryAssembly()?
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

            sb.AppendLine("Abra.SeatMatch -- match context");
            sb.AppendLine($"SeatMatch:  {version} on .NET {Environment.Version}");
            sb.AppendLine($"Machine:    {Environment.MachineName}  ({Environment.OSVersion})");
            sb.AppendLine($"Started:    {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} local / "
                + $"{DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC");
            sb.AppendLine($"Command:    Abra.SeatMatch {string.Join(" ", args.Select(Quote))}");
            sb.AppendLine($"Boards:     {options.Boards.Count} ({options.Boards[0].Number}..{options.Boards[^1].Number}) from {boardSource}");
            sb.AppendLine($"Rooms:      {(options.Duplicate ? (options.ParallelRooms ? "Open and Closed, in parallel" : "Open and Closed") : "Open only")}");
            sb.AppendLine($"PBN:        {_pbnPath}");
            sb.AppendLine();

            using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
            {
                Timeout = TimeSpan.FromSeconds(15),
            };

            foreach (var (label, team) in new[] { ("HOME", options.Home), ("AWAY", options.Away) })
            {
                sb.AppendLine($"{label}  {team.Name}");
                sb.AppendLine($"  kind:     {team.Kind}");
                sb.AppendLine($"  system:   {team.SystemName}");
                switch (team.Kind)
                {
                    default:
                        sb.AppendLine($"  engine:   {team.EngineName}");
                        if (team.ExtraQueryParams.Count > 0)
                            sb.AppendLine($"  params:   {string.Join(" ", team.ExtraQueryParams)}");
                        foreach (var (room, seatInPair, url) in team.ServerRows(options.Duplicate))
                        {
                            string where = team.SeatsAreSplit
                                ? $"   ({(options.Duplicate ? room + " room, " : "")}{team.SeatLabel(ReferenceEquals(team, options.Home), room, seatInPair)})"
                                : team.RoomsAreSplit && options.Duplicate ? $"   ({room} room)" : "";
                            sb.AppendLine($"  server:   {url}{where}");
                            if (team.Kind == SeatRobotKind.BrillService)
                            {
                                // What decides a Brill seat's play: the build that answered, and
                                // whether it carries the opponents' system (without it their
                                // calls are read through Brill's own rules).
                                sb.AppendLine($"    /version  {await GetAsync(http, url + "/version", cancellationToken).ConfigureAwait(false)}");
                                sb.AppendLine($"    /systems  {await GetAsync(http, url + "/systems", cancellationToken).ConfigureAwait(false)}");
                            }
                            else if (team.Kind is SeatRobotKind.Lia or SeatRobotKind.Ben or SeatRobotKind.RoboBridge or SeatRobotKind.BboBen or SeatRobotKind.BridgeBaron or SeatRobotKind.SeatApi)
                            {
                                // Lia's GET / reports the per-pair systems and the scoring in force --
                                // what it plays, since no per-request system is sent to it. BEN's is only
                                // a landing page, and RoboBridge's a bare {"status":"ok"}, but both still
                                // show the server answered.
                                string root = await GetAsync(http, url + "/", cancellationToken).ConfigureAwait(false);
                                sb.AppendLine($"    GET /     {root}");
                                // The spec's handshake (the Seat Robot API, "GET /"): what the server
                                // advertised, and from it what each request carries -- so the header says in
                                // which system a result was played, not only what we meant to send.
                                var caps = SeatApiCapabilities.Parse(root);
                                var other = ReferenceEquals(team, options.Home) ? options.Away : options.Home;
                                var sent = caps.SystemParams(team.SharedSystem, team.TheirSystemFor(other), team.EffectiveSharedCarding, team.TheirCardingFor(other));
                                sb.AppendLine($"    systems   {caps.Describe()}");
                                sb.AppendLine($"    sends     {(sent.Count == 0 ? "(none)" : string.Join(" ", sent))}"
                                    + $"   (ours {team.SharedSystem ?? "?"}/{team.EffectiveSharedCarding ?? "?"}, theirs {team.TheirSystemFor(other) ?? "?"}/{team.TheirCardingFor(other) ?? "?"})");
                                if (SessionPreferences.SessionFor(team.Name) is { } session)
                                    sb.AppendLine($"    session   {session}");
                                foreach (var note in SessionPreferences.NotesFor(team.Name))
                                    sb.AppendLine($"    prefers   {note}");
                                // Whether this team is told the opponents' ALERTS (the explanations go
                                // either way). Withheld, they are still in the PBN's notes.
                                sb.AppendLine($"    alerts    {(team.WithholdAlerts ? "withheld (--*-withhold-alerts); explanations sent" : caps.ManualAlerts ? "withheld (the server handles alerts by hand); explanations sent" : "sent")}");
                            }
                        }
                        // --<side>-play: this team BIDS on its own server, but another one plays its
                        // cards -- the result is not its own cardplay, and the header must say so.
                        foreach (var (play, which) in new[] { (team.PlayBaseUrl, team.PartnerPlayBaseUrl != null ? " for the North/East seat" : ""), (team.PartnerPlayBaseUrl, " for the South/West seat") })
                        {
                            if (string.IsNullOrWhiteSpace(play)) continue;
                            sb.AppendLine($"  play:     {play}   (/lead and /play{which} go here; /bid stays on the server above)");
                            sb.AppendLine($"    GET /     {await GetAsync(http, play.TrimEnd('/') + "/", cancellationToken).ConfigureAwait(false)}");
                        }
                        break;
                }
                sb.AppendLine();
            }

            await File.WriteAllTextAsync(ContextPath, sb.ToString(), new UTF8Encoding(true), cancellationToken).ConfigureAwait(false);
        }

                        /// <summary>
        /// A started server's <c>--config &lt;file&gt;</c> -- BEN's gameapi reads its system, models
        /// and play settings from one -- goes into the package, so the reviewer sees what it played
        /// rather than a path on somebody else's disk.
        /// </summary>
                private static async Task<string> GetAsync(HttpClient http, string url, CancellationToken cancellationToken)
        {
            try
            {
                using var response = await http.GetAsync(url, cancellationToken).ConfigureAwait(false);
                string body = (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)).Trim();
                return response.IsSuccessStatusCode ? body : $"HTTP {(int)response.StatusCode}: {body}";
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                return $"no answer ({ex.GetType().Name}: {ex.Message})";
            }
        }

        private static string Quote(string arg)
            => arg.Length == 0 || arg.Any(char.IsWhiteSpace) || arg.Contains('"') ? "\"" + arg.Replace("\"", "\\\"") + "\"" : arg;

        /// <summary>
        /// Restores the console and builds the zip. Runs as Main unwinds, after the PBN and the
        /// summary have been written, on every exit path.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Console.Out.Flush();
            Console.Error.Flush();
            Console.SetOut(_originalOut);
            Console.SetError(_originalError);
            _consoleFile.Dispose();

            try
            {
                if (File.Exists(ZipPath)) File.Delete(ZipPath);
                int entries = 0;
                using (var zip = ZipFile.Open(ZipPath, ZipArchiveMode.Create))
                {
                    foreach (var (source, entry) in new[]
                             {
                                 (_pbnPath, Path.GetFileName(_pbnPath)),
                                 (ConsolePath, Path.GetFileName(ConsolePath)),
                                 (ContextPath, Path.GetFileName(ContextPath)),
                             }.Concat(_engineFiles))
                    {
                        if (!File.Exists(source)) continue;
                        zip.CreateEntryFromFile(source, entry, CompressionLevel.Optimal);
                        entries++;
                    }

                    if (_serviceLogFolder != null && Directory.Exists(_serviceLogFolder))
                    {
                        string root = Path.GetFileName(_serviceLogFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        foreach (var file in Directory.GetFiles(_serviceLogFolder, "*", SearchOption.AllDirectories))
                        {
                            string relative = Path.GetRelativePath(_serviceLogFolder, file).Replace('\\', '/');
                            zip.CreateEntryFromFile(file, $"{root}/{relative}", CompressionLevel.Optimal);
                            entries++;
                        }
                    }
                }
                Console.WriteLine($"  Package: {ZipPath}  ({entries} files, {new FileInfo(ZipPath).Length / 1024.0 / 1024.0:F1} MB)");
                WriteReport();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Console.Error.WriteLine($"  Package: could not be written ({ex.Message}). The files it would hold are beside the PBN.");
            }
        }

        /// <summary>Writes everything to two writers: the real console and the log file.</summary>
        private sealed class TeeWriter : TextWriter
        {
            private readonly TextWriter _a;
            private readonly TextWriter _b;
            public TeeWriter(TextWriter a, TextWriter b) { _a = a; _b = b; }
            public override Encoding Encoding => _a.Encoding;
            public override void Write(char value) { _a.Write(value); _b.Write(value); }
            public override void Write(string? value) { _a.Write(value); _b.Write(value); }
            public override void WriteLine(string? value) { _a.WriteLine(value); _b.WriteLine(value); }
            public override void WriteLine() { _a.WriteLine(); _b.WriteLine(); }
            public override void Flush() { _a.Flush(); _b.Flush(); }
        }
    }
}
