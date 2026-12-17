using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Abra.SeatMatch
{
    /// <summary>
    /// Copies each finished board's decision logs off every Brill.Service that played a seat. At the end of the
    /// match it also takes away the MISSING CONTEXTS the match turned up (<see
    /// cref="CollectMissingContextsAsync"/>).
    ///
    /// <para>What the service writes per board, keyed by the <c>pbn_label</c> every SeatMatch request
    /// carries (<c>SeatMatch_&lt;stamp&gt;_&lt;Room&gt;_b&lt;N&gt;</c>): one <c>_Bid.log</c> holding every
    /// call it was asked for in that room, and one <c>_API_&lt;seat&gt;_Play.log</c> per seat whose cards
    /// it chose. Both are read back through <c>GET /logs/{filename}</c>.</para>
    ///
    /// <para>Two things make the fetch less obvious than it looks. The file names start with the
    /// SERVICE's date, and a container runs on UTC -- so the date is guessed from both clocks, and a
    /// board that crossed midnight is stitched back together from both days' files. And
    /// <c>/logs</c> is an admin route: through Docker's port mapping even a request from the same
    /// machine is not loopback, so the operator secret is needed (see <see cref="FindToken"/>).</para>
    ///
    /// <para>Best effort, like <c>--archive</c>: a log that cannot be fetched costs that file and a
    /// line in the summary, never a board.</para>
    /// </summary>
    public sealed class ServiceLogCollector : IDisposable
    {
        public const string TokenEnvVar = "BRILL_ADMIN_TOKEN";
        public const string TokenHeader = "X-Brill-Token";

        /// <summary>Set by a service that honoured <c>?tournament=</c> on the /missing routes.</summary>
        private const string MissingFilterHeader = "X-Brill-Missing-Filter";

        /// <summary>The service echoes the system it answered for (see <see cref="CollectMissingContextsAsync"/>).</summary>
        private const string MissingSystemHeader = "X-Brill-Missing-System";

        private static readonly (string Letter, string Name)[] Seats =
            { ("N", "North"), ("E", "East"), ("S", "South"), ("W", "West") };

        private readonly HttpClient _http;
        private readonly string? _token;
        private readonly ConcurrentDictionary<string, string> _refused = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte> _servers = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _missingNotes = new();
        private int _files;
        private long _bytes;
        private string? _firstFailure;

        public ServiceLogCollector(string folder, string? token, string? tokenSource, TimeSpan timeout)
        {
            Folder = folder;
            _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
            TokenSource = _token == null ? null : tokenSource;
            // Accepts the ASP.NET Core dev certificate, as the seat robots do.
            _http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
            {
                Timeout = timeout,
            };
        }

        /// <summary>Where the logs are written.</summary>
        public string Folder { get; }

        /// <summary>Where the admin token came from, or null when none was found.</summary>
        public string? TokenSource { get; }

        public int FilesWritten => _files;
        public long BytesWritten => Interlocked.Read(ref _bytes);

        /// <summary>Servers that refused an admin route (401/403), with the reason. They are not asked again.</summary>
        public IReadOnlyDictionary<string, string> RefusedServers => _refused;

        /// <summary>The first failure that was not a refusal or a missing file -- a timeout, a 500.</summary>
        public string? FirstFailure => _firstFailure;

        /// <summary>How many distinct missing contexts the match recorded, across every service; -1 before collection.</summary>
        public int MissingContextCount { get; private set; } = -1;

        /// <summary>What the missing-context collection wants the reader to know (an unfiltered file, a service that could not be asked).</summary>
        public IReadOnlyList<string> MissingContextNotes => _missingNotes;

        /// <summary>
        /// The operator secret: <c>BRILL_ADMIN_TOKEN</c> from the environment, else the
        /// <c>BRILL_ADMIN_TOKEN=</c> line of a compose <c>.env</c> -- the one a deploy writes at the
        /// share root, two folders above <c>cli\Abra.SeatMatch\</c>, or one in the working directory.
        /// Read from the file rather than demanded on the command line, where it would show in every
        /// process list.
        /// </summary>
        public static (string? Token, string? Source) FindToken()
        {
            string? fromEnv = Environment.GetEnvironmentVariable(TokenEnvVar);
            if (!string.IsNullOrWhiteSpace(fromEnv)) return (fromEnv.Trim(), $"%{TokenEnvVar}%");

            var candidates = new[]
            {
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".env")),
                Path.GetFullPath(".env"),
            };
            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    foreach (var line in File.ReadLines(path))
                    {
                        var trimmed = line.Trim();
                        if (!trimmed.StartsWith(TokenEnvVar + "=", StringComparison.Ordinal)) continue;
                        var value = trimmed[(TokenEnvVar.Length + 1)..].Trim().Trim('"', '\'');
                        if (value.Length > 0) return (value, path);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An unreadable .env is the same as none: the fetch then fails with a 401 and says so.
                }
            }
            return (null, null);
        }

        /// <summary>
        /// Fetches one room's logs for one board from every distinct server in <paramref name="baseUrls"/>.
        /// </summary>
        public async Task CollectAsync(
            string room, string boardNumber, string label, IEnumerable<string> baseUrls, CancellationToken cancellationToken)
        {
            var servers = baseUrls
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.TrimEnd('/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (servers.Count == 0) return;
            foreach (var server in servers) _servers.TryAdd(server, 0);

            string board = int.TryParse(boardNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                ? n.ToString("D3", CultureInfo.InvariantCulture)
                : new string(boardNumber.Where(char.IsLetterOrDigit).ToArray());

            foreach (var server in servers)
            {
                // Two services at one table would both write "<label>_Bid.log", so the server names
                // the file only when there is more than one.
                string hostTag = HostTag(server, servers.Count);

                var files = new List<(string ServiceSuffix, string LocalName)>
                {
                    ("Bid.log", $"Board{board}_{room}{hostTag}_Bid.log"),
                };
                files.AddRange(Seats.Select(s => ($"API_{s.Letter}_Play.log", $"Board{board}_{room}_{s.Name}{hostTag}_Play.log")));

                foreach (var (serviceSuffix, localName) in files)
                {
                    if (_refused.ContainsKey(server)) break;

                    var parts = new List<string>();
                    foreach (var date in CandidateDates())
                    {
                        string? text = await FetchAsync(server, $"{date}_Board{label}_{serviceSuffix}", cancellationToken).ConfigureAwait(false);
                        if (text != null) parts.Add(text);
                    }
                    if (parts.Count == 0) continue;

                    Write(localName, string.Join(Environment.NewLine, parts));
                }
            }
        }

        /// <summary>
        /// Takes away the missing auction contexts this match recorded, from every service it
        /// fetched logs from, and writes them beside the PBN ONE PAIR PER BIDDING SYSTEM:
        /// <c>&lt;base&gt;_&lt;System&gt;_missing.json</c> (the <c>/missing/json</c> shape) and
        /// <c>&lt;base&gt;_&lt;System&gt;_AutoGeneratedRules.json</c> (RuleUpdater's input). Returns the
        /// files written.
        ///
        /// <para>Per system because a gap belongs to the system that had no rule for the call: Brill's own seats
        /// miss rules in Brill, while a WBridge5 call our MODEL of WBridge5 cannot explain is a gap in
        /// Systems/WBridge5 and is authored there (RuleUpdater <c>-o</c> that system's overrides). <paramref
        /// name="systems"/> are the systems the match's teams play; each is asked for with <c>?system=</c>. A
        /// service that predates the parameter ignores it and answers with Brill's gaps, which would then be
        /// filed under another system's name -- so an answer that does not echo the system in <see
        /// cref="MissingSystemHeader"/> is accepted for Brill only, and skipped with a note for any other
        /// system.</para>
        ///
        /// <para>A service collects gaps from everything that uses it -- and one started from a build
        /// folder reloads earlier gaps from <c>missing-contexts.json</c> -- so both requests carry
        /// <c>?tournament=</c>, the run's own event name. The JSON is ALSO filtered here, because a
        /// service built before the parameter existed ignores it. The rules file cannot be: it is
        /// generated from the rule tree, which this process does not have. From such a service it is
        /// written as <c>_AutoGeneratedRules.unfiltered.json</c> and a note says it holds everything
        /// the service collected. Nothing is ever cleared on the service.</para>
        /// </summary>
        public async Task<IReadOnlyList<string>> CollectMissingContextsAsync(
            string basePath, string tournament, IEnumerable<string> systems, CancellationToken cancellationToken)
        {
            var written = new List<string>();
            var servers = _servers.Keys.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            var systemNames = systems
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n.Equals("Brill", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            int total = 0;

            foreach (var server in servers)
            {
                string hostTag = HostTag(server, servers.Count);
                if (_refused.TryGetValue(server, out var why))
                {
                    _missingNotes.Add($"{server}: missing contexts not collected -- it refused /logs ({why})");
                    continue;
                }

                foreach (var system in systemNames)
                {
                    bool isBrill = system.Equals("Brill", StringComparison.OrdinalIgnoreCase);
                    string query = "?tournament=" + Uri.EscapeDataString(tournament)
                                   + "&system=" + Uri.EscapeDataString(system);
                    string stem = $"{basePath}{hostTag}_{system}";

                    var json = await GetAsync(server, "/missing/json" + query, cancellationToken).ConfigureAwait(false);
                    if (json.Status == HttpStatusCode.NotFound && !isBrill)
                        continue; // a system this host does not carry: nothing of it can have been recorded
                    if (json.Status != HttpStatusCode.OK || json.Body == null)
                    {
                        _missingNotes.Add($"{server}/missing/json ({system}): {Describe(json)}");
                        continue;
                    }
                    if (!isBrill && !string.Equals(json.System, system, StringComparison.OrdinalIgnoreCase))
                    {
                        _missingNotes.Add($"{server} predates ?system= on /missing -- {system}'s gaps not collected (it answers with Brill's)");
                        continue;
                    }
                    try
                    {
                        using var doc = JsonDocument.Parse(json.Body);
                        var mine = doc.RootElement.EnumerateArray()
                            .Where(e => e.TryGetProperty("tournament", out var t)
                                        && string.Equals(t.GetString(), tournament, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        total += mine.Count;
                        if (mine.Count == 0) continue;
                        string path = $"{stem}_missing.json";
                        WriteFile(path, JsonSerializer.Serialize(mine, new JsonSerializerOptions { WriteIndented = true }));
                        written.Add(path);
                    }
                    catch (JsonException ex)
                    {
                        _missingNotes.Add($"{server}/missing/json ({system}): unreadable answer ({ex.Message})");
                        continue;
                    }

                    var rules = await GetAsync(server, "/missing/autogenerated" + query, cancellationToken).ConfigureAwait(false);
                    if (rules.Status == HttpStatusCode.NotFound) continue; // nothing recorded for this run
                    if (rules.Status != HttpStatusCode.OK || rules.Body == null)
                    {
                        _missingNotes.Add($"{server}/missing/autogenerated ({system}): {Describe(rules)}");
                        continue;
                    }
                    if (rules.Filtered)
                    {
                        string path = $"{stem}_AutoGeneratedRules.json";
                        WriteFile(path, rules.Body);
                        written.Add(path);
                    }
                    else
                    {
                        string path = $"{stem}_AutoGeneratedRules.unfiltered.json";
                        WriteFile(path, rules.Body);
                        written.Add(path);
                        _missingNotes.Add($"{server} predates ?tournament= on /missing/autogenerated -- {Path.GetFileName(path)} holds EVERY gap that service has collected, not only this match's");
                    }
                }
            }

            MissingContextCount = total;
            return written;
        }

        private static string HostTag(string server, int serverCount)
            => serverCount > 1 && Uri.TryCreate(server, UriKind.Absolute, out var uri)
                ? "_" + uri.Authority.Replace(':', '-')
                : "";

        private static string Describe((HttpStatusCode Status, string? Body, bool Filtered, string? System) response)
            => response.Status == 0 ? "no answer" : $"HTTP {(int)response.Status}";

        /// <summary>
        /// The dates a service could have stamped this board's files with, oldest first so a board
        /// that crossed midnight is stitched together in order: both clocks, today and yesterday.
        /// </summary>
        private static IEnumerable<string> CandidateDates()
        {
            var utc = DateTime.UtcNow.Date;
            var local = DateTime.Now.Date;
            return new[] { utc.AddDays(-1), local.AddDays(-1), utc, local }
                .Distinct()
                .OrderBy(d => d)
                .Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        private async Task<string?> FetchAsync(string server, string fileName, CancellationToken cancellationToken)
        {
            var response = await GetAsync(server, $"/logs/{Uri.EscapeDataString(fileName)}", cancellationToken).ConfigureAwait(false);
            if (response.Status == HttpStatusCode.OK) return response.Body;
            if (response.Status != HttpStatusCode.NotFound && response.Status != 0
                && response.Status != HttpStatusCode.Unauthorized && response.Status != HttpStatusCode.Forbidden)
                Interlocked.CompareExchange(ref _firstFailure, $"{server}/logs/{fileName}: HTTP {(int)response.Status}", null);
            return null;
        }

        /// <summary>
        /// One authenticated GET. A refusal is remembered per server; a transport failure is recorded
        /// as the first failure and comes back as status 0.
        /// </summary>
        private async Task<(HttpStatusCode Status, string? Body, bool Filtered, string? System)> GetAsync(
            string server, string pathAndQuery, CancellationToken cancellationToken)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, server + pathAndQuery);
                if (_token != null) request.Headers.Add(TokenHeader, _token);

                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    _refused.TryAdd(server, _token == null
                        ? $"{(int)response.StatusCode}: no admin token -- set {TokenEnvVar}, or run where the deploy's .env is"
                        : $"{(int)response.StatusCode}: the admin token was not accepted");
                    return (response.StatusCode, null, false, null);
                }
                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                string? system = response.Headers.TryGetValues(MissingSystemHeader, out var values) ? values.FirstOrDefault() : null;
                return (response.StatusCode, body, response.Headers.Contains(MissingFilterHeader), system);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref _firstFailure, $"{server}{pathAndQuery}: {ex.GetType().Name}: {ex.Message}", null);
                return (0, null, false, null);
            }
        }

        private void Write(string localName, string content)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var bytes = new UTF8Encoding(true).GetBytes(content);
                File.WriteAllBytes(Path.Combine(Folder, localName), new UTF8Encoding(true).GetPreamble().Concat(bytes).ToArray());
                Interlocked.Increment(ref _files);
                Interlocked.Add(ref _bytes, bytes.Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Interlocked.CompareExchange(ref _firstFailure, $"{Path.Combine(Folder, localName)}: {ex.Message}", null);
            }
        }

        /// <summary>A JSON file beside the PBN -- no byte-order mark, since RuleUpdater and scripts read these.</summary>
        private void WriteFile(string path, string content)
        {
            try
            {
                File.WriteAllText(path, content, new UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _missingNotes.Add($"{path}: could not be written ({ex.Message})");
            }
        }

        public void Dispose() => _http.Dispose();
    }
}
