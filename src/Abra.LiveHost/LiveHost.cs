using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Abra.LiveHost
{
    /// <summary>What the public page is showing.</summary>
    public enum LiveMode
    {
        /// <summary>No match, or the last one's card has expired: the "no match live" page.</summary>
        Idle,
        /// <summary>A SeatMatch is posting (a state or a heartbeat at least every 10 s).</summary>
        Live,
        /// <summary>The match posted its final state. Shown until the next match or <see cref="LiveHostOptions.FinishedHours"/>.</summary>
        Finished,
        /// <summary>The posts stopped without a final state: a crash, a closed window, a lost machine.</summary>
        Interrupted,
    }

    public sealed class LiveHostOptions
    {
        public int Port { get; init; } = 8099;
        /// <summary>Where the last match is kept across restarts, and where <c>next.txt</c> is read.</summary>
        public string DataDir { get; init; } = "data";
        /// <summary>How long a finished (or interrupted) match stays on the page before it goes idle.</summary>
        public double FinishedHours { get; init; } = 12;
        /// <summary>No post for this long, and no final state: the match is called interrupted.</summary>
        public int InterruptedSeconds { get; init; } = 60;
        /// <summary>Refuse viewers beyond this many (each holds a connection open).</summary>
        public int MaxViewers { get; init; } = 1000;
        /// <summary>An event (a round robin's standings) older than this is no longer shown.</summary>
        public double EventHours { get; init; } = 48;
        /// <summary>Bind localhost only (testing); otherwise every interface, which needs a URL reservation.</summary>
        public bool LocalOnly { get; init; }
        /// <summary>
        /// A second port that accepts publishes from anywhere that can reach it (0 = none). For a
        /// container: the publish check is otherwise "from this machine", and every request reaching a
        /// container -- the NAS's and SeatMatch's alike -- comes from Docker's gateway, never loopback.
        /// The trust moves to the port mapping instead: publish this port on the host's 127.0.0.1 only.
        /// </summary>
        public int PublishPort { get; init; }
        /// <summary>Take finished matches from other arenas (SharedMatches.cs).</summary>
        public bool CollectMatches { get; init; }
        /// <summary>Robots whose matches are not taken, with commas between.</summary>
        public string? CollectNot { get; init; }
    }

    /// <summary>
    /// The always-on half of the public live view. <c>Abra.SeatMatch --publish</c> POSTs its whole
    /// state here on every change (localhost only); this process serves the page to the world,
    /// slimmed for the internet, and keeps showing something sensible when no match is running.
    ///
    /// <para><b>Modes.</b> See <see cref="LiveMode"/>. Every mode has a definite trigger: a post makes
    /// it Live (or Finished, when the state says so), the posts stopping for
    /// <see cref="LiveHostOptions.InterruptedSeconds"/> make it Interrupted, and the card expiring
    /// after <see cref="LiveHostOptions.FinishedHours"/> makes it Idle. The last match is saved to
    /// <see cref="LiveHostOptions.DataDir"/>, so a restart of this process loses nothing.</para>
    ///
    /// <para><b>What a viewer is sent.</b> SeatMatch's state carries Brill's whole rule text in every
    /// explanation, a handviewer URL (with every alert) for each finished board and, at the end, the
    /// match's PBN. None of that belongs in a push to hundreds of browsers, so a viewer gets:
    /// <list type="bullet">
    /// <item>the TABLE part (header, both rooms) on every change, explanations cut to their meaning;</item>
    /// <item>the SCORESHEET only when it changed, with each result linking to <c>/hv/BOARD/ROOM</c>
    /// (a redirect to the handviewer) instead of carrying the link;</item>
    /// <item>the PBN as a link to <c>/match.pbn</c>.</item>
    /// </list>
    /// A message holding everything carries <c>"full": true</c> and replaces the page's state; any
    /// other message is merged into it. A viewer's first message is always full.</para>
    ///
    /// <para><b>Viewers never slow anything.</b> Each has a one-slot signal; the frame is built when
    /// the viewer is ready for it, from the newest state, so a slow viewer skips states and can
    /// never miss a scoresheet change (it is told by version, not by message).</para>
    /// </summary>
    public sealed partial class LiveHost : IDisposable
    {
        private const int MaxExplanationChars = 300;
        private const long MaxPublishBytes = 32 * 1024 * 1024;
        /// <summary>The event's full results page: every board of every match.</summary>
        private const long MaxResultsBytes = 128 * 1024 * 1024;

        private readonly LiveHostOptions _options;
        private readonly object _gate = new();
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[] _page, _requestPage, _ddsModule, _ddsWrapper;
        private readonly MatchRequests _requests;
        private readonly SharedMatches _shared;
        private readonly List<Viewer> _viewers = new();
        private readonly Timer _tick;
        private readonly string _matchFile, _metaFile, _nextFile, _logFile, _eventFile, _resultsFile;

        // The event a series of matches belongs to, posted to /publish-event between matches. Shown between
        // matches, on the finished card and on the idle page; sent only in full frames, since it changes once a
        // match.
        private JsonObject? _event;
        private DateTime _eventUpdatedUtc;
        private bool _eventShown;

        // Double dummy on the live tables (Match Control's per-match "Double dummy on the live tables", posted to
        // /publish-dd): sent to every viewer as host.dd; the page solves it in the browser. Kept in data/dd.txt.
        private bool _liveDd;
        private readonly string _ddFile;

        // The next streamed match in Match Control's queue (/publish-next): sent to every viewer as host.queued
        // {title, at}, the footer's "Streaming next: X around 14:30". Not kept on disk: Match Control re-sends it
        // every few minutes, and one it has not refreshed for QueuedExpiry is dropped (Match Control is down).
        private string? _queuedTitle;
        private long? _queuedAtMs;
        private DateTime _queuedStampUtc;
        private static readonly TimeSpan QueuedExpiry = TimeSpan.FromMinutes(15);

        // The review of the match on screen (Match Control, after the match: /publish-analysis): "pending",
        // "failed", or the summary with state "done". Sent in full frames as "analysis"; the audited PBN it
        // brings replaces the one SeatMatch posted, for the download and the past match. Kept in data/analysis.json.
        private readonly string _analysisFile;

        private string? _next;
        private DateTime _nextStamp;
        private bool _dirty;
        private DateTime _savedUtc = DateTime.MinValue;

        public string Url { get; }
        public bool ListensOnNetwork { get; }

        public LiveHost(LiveHostOptions options)
        {
            _options = options;
            Directory.CreateDirectory(options.DataDir);
            _matchFile = Path.Combine(options.DataDir, "last-match.json");
            _metaFile = Path.Combine(options.DataDir, "last-match.meta.json");
            _nextFile = Path.Combine(options.DataDir, "next.txt");
            _logFile = Path.Combine(options.DataDir, "livehost.log");
            _eventFile = Path.Combine(options.DataDir, "event.json");
            _resultsFile = Path.Combine(options.DataDir, "results.html");
            _ddFile = Path.Combine(options.DataDir, "dd.txt");
            _analysisFile = Path.Combine(options.DataDir, "analysis.json");
            try { _liveDd = File.Exists(_ddFile) && File.ReadAllText(_ddFile).Trim() == "1"; } catch (IOException) { }
            _page = LoadPage("Abra.LiveHost.watch.html");
            _requestPage = LoadPage("Abra.LiveHost.request.html");
            _ddsModule = LoadPage("Abra.LiveHost.dds.out.js");
            _ddsWrapper = LoadPage("Abra.LiveHost.dds.dds.js");
            _requests = new MatchRequests(options.DataDir, Log);
            _shared = new SharedMatches(options.DataDir, options.CollectMatches, options.CollectNot);

            var prefixes = options.LocalOnly
                ? new[] { $"http://localhost:{options.Port}/" }
                : new[] { $"http://+:{options.Port}/" };
            if (options.PublishPort > 0)
                prefixes = prefixes.Append(options.LocalOnly ? $"http://localhost:{options.PublishPort}/" : $"http://+:{options.PublishPort}/").ToArray();
            _listener = new HttpListener();
            foreach (var p in prefixes) _listener.Prefixes.Add(p);
            try { _listener.Start(); }
            catch (HttpListenerException ex) when (!options.LocalOnly)
            {
                throw new InvalidOperationException(
                    $"Cannot listen on http://+:{options.Port}/ ({ex.Message}). Reserve it once, elevated: "
                    + $"netsh http add urlacl url=http://+:{options.Port}/ sddl=D:(A;;GX;;;WD) -- or run with --local-only.", ex);
            }
            ListensOnNetwork = !options.LocalOnly;
            Url = $"http://localhost:{options.Port}/";

            lock (_gate)
            {
                ReadScreens();
                Restore();
                // A restart while an unrelated match is on (or the fix for one) applies the same rule.
                if (_table != null && _mode is LiveMode.Live or LiveMode.Interrupted) SetAsideEventUnlessPlaying(_table);
                ReadNext();
                Invalidate(complete: true);
            }
            Log($"Started on port {options.Port}{(ListensOnNetwork ? " (all interfaces)" : " (localhost only)")}"
                + (options.PublishPort > 0 ? $", publishing on {options.PublishPort}" : "") + $"; showing {_mode.ToString().ToLowerInvariant()}, {Describe()}");
            _tick = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            _ = Task.Run(AcceptLoopAsync);
        }

        // ------------------------------------------------------------------ Publishing

        /// <summary>A state from SeatMatch. Returns false for a body that is not a match state.</summary>
        public bool Publish(string body)
        {
            lock (_gate)
            {
                if (body == _matchRaw)
                {
                    _lastPostUtc = DateTime.UtcNow;
                    // A heartbeat: nothing new, but the match is alive.
                    if (_mode == LiveMode.Interrupted) SetMode(IsFinished(_table) ? LiveMode.Finished : LiveMode.Live);
                    return true;
                }

                JsonObject state;
                try { state = JsonNode.Parse(body) as JsonObject ?? throw new JsonException("not an object"); }
                catch (JsonException) { return false; }

                string id = state["matchId"]?.GetValue<string>() ?? "";
                if (TakeBeside(id, body, state)) return true;
                bool newMatch = id != _matchId;
                if (newMatch)
                {
                    var before = _main;
                    if (before.Id is { } old && _besideIds.Contains(old)) { ForgetUnfinished(id); _beside.Add(before); }   // it goes on beside this one
                    else LeaveUnfinished(id);
                    _main = new Screen { Mode = before.Mode };
                    try { File.Delete(_analysisFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    Log($"New match: {state["home"]} v {state["away"]}, {state["boardsTotal"]} boards");
                    SetAsideEventUnlessPlaying(state);
                }
                _lastPostUtc = DateTime.UtcNow;
                _matchRaw = body;
                _matchId = id;
                Slim(_main, state);

                bool finished = IsFinished(_table);
                if (finished && _finishedAtUtc == null) _finishedAtUtc = DateTime.UtcNow;
                var mode = finished ? LiveMode.Finished : LiveMode.Live;
                if (mode != _mode || newMatch) SetMode(mode, force: true);
                else Invalidate(_main, complete: false);
                _dirty = true;
                if (finished || newMatch) Save();
                if (finished) Archive(_main);
                return true;
            }
        }

        /// <summary>
        /// Replaces the previous one whole. Returns false for a body that is not a JSON object.
        /// </summary>
        public bool PublishEvent(string body)
        {
            JsonObject ev;
            try { ev = JsonNode.Parse(body) as JsonObject ?? throw new JsonException("not an object"); }
            catch (JsonException) { return false; }
            lock (_gate)
            {
                _eventUpdatedUtc = DateTime.UtcNow;
                ev["updated"] = new DateTimeOffset(_eventUpdatedUtc).ToUnixTimeMilliseconds();
                bool first = _event == null || _event["title"]?.ToJsonString() != ev["title"]?.ToJsonString();
                _event = ev;
                if (first) Log($"Event: {ev["title"]}");
                try { WriteAtomic(_eventFile, ev.ToJsonString()); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not save the event: {ex.Message}"); }
                Invalidate(complete: true);
            }
            return true;
        }

        /// <summary>
        /// The file is kept as event-previous.json.
        /// </summary>
        private void SetAsideEventUnlessPlaying(JsonObject state)
        {
            if (_event == null) return;
            string? home = state["home"]?.ToString(), away = state["away"]?.ToString();
            var playing = _event["playing"] as JsonObject;
            if (playing != null
                && string.Equals(playing["home"]?.ToString(), home, StringComparison.OrdinalIgnoreCase)
                && string.Equals(playing["away"]?.ToString(), away, StringComparison.OrdinalIgnoreCase))
                return;
            Log($"Event {_event["title"]} set aside: {home} v {away} is not its match");
            _event = null;
            try { File.Move(_eventFile, Path.Combine(_options.DataDir, "event-previous.json"), overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not set the event file aside: {ex.Message}"); }
        }

        private bool EventIsFresh => _event != null && DateTime.UtcNow - _eventUpdatedUtc < TimeSpan.FromHours(_options.EventHours);

        private static bool IsFinished(JsonObject? table) => table?["finished"]?.GetValue<bool>() == true;

        /// <summary>
        /// The other room's corner box for a SeatMatch that does not send <c>roomResults</c> (before
        /// 2026-11-28): with --independent-rooms a room boards ahead has moved on before the board is
        /// scored, so the room behind found its result neither on the table nor in a row. Each room's
        /// finished result is remembered here until its board's row arrives, and given to the page as
        /// SeatMatch now does itself. A state that has <c>roomResults</c> is left alone.
        /// </summary>
        private static void KeepRoomResults(Screen m, JsonObject table, JsonArray rows)
        {
            if (table.ContainsKey("roomResults")) return;
            if (table["rooms"] is JsonObject rooms)
                foreach (var (roomName, roomNode) in rooms)
                    if (roomNode is JsonObject room && room["phase"]?.GetValue<string>() == "done"
                        && room["result"] is JsonObject result && room["board"]?.GetValue<string>() is string board)
                    {
                        if (!m.RoomResults.TryGetValue(roomName, out var byBoard)) m.RoomResults[roomName] = byBoard = new();
                        byBoard[board] = result.DeepClone();
                    }
            var scored = rows.OfType<JsonObject>().Select(r => r["board"]?.GetValue<string>()).OfType<string>().ToHashSet();
            var out_ = new JsonObject();
            foreach (var (roomName, byBoard) in m.RoomResults)
            {
                foreach (var board in byBoard.Keys.Where(scored.Contains).ToList()) byBoard.Remove(board);
                var o = new JsonObject();
                foreach (var (board, result) in byBoard) o[board] = result.DeepClone();
                out_[roomName] = o;
            }
            table["roomResults"] = out_;
        }

        /// <summary>Splits a published state into the table part and the scoresheet, and strips what a viewer does not need.</summary>
        private static void Slim(Screen m, JsonObject state)
        {
            var table = (JsonObject)state.DeepClone();
            var rows = table["rows"] as JsonArray ?? new JsonArray();
            table.Remove("rows");

            if (table["rooms"] is JsonObject rooms)
            {
                foreach (var (roomName, roomNode) in rooms)
                {
                    if (roomNode is not JsonObject room) continue;
                    if (room["calls"] is JsonArray calls)
                        foreach (var call in calls.OfType<JsonObject>())
                            if (call["explanation"]?.GetValue<string>() is string text)
                            {
                                string meaning = Meaning(text);
                                if (meaning.Length == 0) call.Remove("explanation"); else call["explanation"] = meaning;
                            }
                    if (room["result"] is JsonObject result)
                        LinkHandviewer(m.Handviewers, result, room["board"]?.GetValue<string>() ?? "", roomName, Query(m.Id));
                }
            }
            foreach (var row in rows.OfType<JsonObject>())
            {
                string board = row["board"]?.GetValue<string>() ?? "";
                if (row["open"] is JsonObject open) LinkHandviewer(m.Handviewers, open, board, "Open", Query(m.Id));
                if (row["closed"] is JsonObject closed) LinkHandviewer(m.Handviewers, closed, board, "Closed", Query(m.Id));
            }
            KeepRoomResults(m, table, rows);

            if (table["resultFile"] is JsonObject file)
            {
                string name = file["name"]?.GetValue<string>() ?? "match.pbn";
                if (file["text"]?.GetValue<string>() is string text)
                {
                    // A post after the review (a heartbeat, a re-sent final state) keeps the audited PBN.
                    m.PbnText = m.AnalysisPbn ?? text;
                    m.PbnName = name;
                }
                // The path is a folder on the match PC: no business on a public page.
                table["resultFile"] = m.PbnText == null ? null : new JsonObject { ["name"] = name, ["url"] = "match.pbn" + Query(m.Id) };
            }

            string rowsJson = rows.ToJsonString();
            bool rowsChanged = rowsJson != m.RowsJson;
            m.Table = table;
            m.Rows = rows;
            if (rowsChanged)
            {
                m.RowsJson = rowsJson;
                m.CompleteVersion++;
            }
        }

        private static readonly System.Text.RegularExpressions.Regex HandviewerBoard =
            new(@"(ah(?:%7C|\|)Board(?:%20|\+| ))[^%|&]+", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// The handviewer's board box shows the board as the scoresheet numbers it (the "BOARD" of the
        /// <c>BOARD/ROOM</c> key: 116 of the match) instead of the deal number SeatMatch wrote in the link's
        /// <c>ah|Board 344798418|</c>. Done at the redirect, so every link stored before this reads right too.
        /// </summary>
        internal static string WithBoardLabel(string url, string key)
        {
            int slash = key.LastIndexOf('/');
            string board = slash > 0 ? key[..slash] : "";
            if (board.Length is 0 or > 12) return url;
            return HandviewerBoard.Replace(url, m => m.Groups[1].Value + Uri.EscapeDataString(board), 1);
        }

        /// <summary>Keeps the handviewer URL here and gives the viewer a short link that redirects to it.</summary>
        private static void LinkHandviewer(Dictionary<string, string> handviewers, JsonObject result, string board, string room, string query = "")
        {
            if (result["handviewer"]?.GetValue<string>() is not string url) return;
            string key = $"{board}/{room}";
            handviewers[key] = url;
            result["handviewer"] = $"hv/{Uri.EscapeDataString(board)}/{room}{query}";
        }

        /// <summary>
        /// The part of an explanation a viewer reads: Brill writes "meaning :: rule text", and the rule
        /// text is most of the bytes. Other engines' text is kept, capped.
        /// </summary>
        internal static string Meaning(string text)
        {
            int cut = text.IndexOf(" :: ", StringComparison.Ordinal);
            if (cut >= 0) text = text[..cut];
            text = text.Trim();
            return text.Length <= MaxExplanationChars ? text : text[..MaxExplanationChars].TrimEnd() + "...";
        }

        // ------------------------------------------------------------------ Modes

        private void SetMode(LiveMode mode, bool force = false)
        {
            if (mode == _mode && !force) return;
            if (mode != _mode) Log($"{_mode} -> {mode}: {Describe()}");
            _mode = mode;
            _dirty = true;
            Invalidate(complete: true);
        }

        private void Tick()
        {
            try
            {
                lock (_gate)
                {
                    var now = DateTime.UtcNow;
                    var expiry = TimeSpan.FromHours(_options.FinishedHours);
                    switch (_mode)
                    {
                        case LiveMode.Live when now - _lastPostUtc > TimeSpan.FromSeconds(_options.InterruptedSeconds):
                            SetMode(LiveMode.Interrupted);
                            Save();
                            break;
                        case LiveMode.Finished when _finishedAtUtc is DateTime at && now - at > expiry:
                        case LiveMode.Interrupted when now - _lastPostUtc > expiry:
                            SetMode(LiveMode.Idle);
                            Save();
                            break;
                    }
                    TickBeside(now);
                    if (ReadNext()) Invalidate(complete: true);
                    if (_queuedTitle != null && now - _queuedStampUtc > QueuedExpiry)
                    {
                        _queuedTitle = null;
                        _queuedAtMs = null;
                        Invalidate(complete: true);
                    }
                    // An event that has gone stale leaves the page once.
                    if (_eventShown && !EventIsFresh) Invalidate(complete: true);
                    // A live match is saved now and then, so a restart of this process mid-match
                    // comes back showing it (as interrupted until the next post).
                    if (_dirty && now - _savedUtc > TimeSpan.FromSeconds(30)) Save();
                }
            }
            catch (Exception ex) { Log($"Tick failed: {ex.Message}"); }
        }

        /// <summary>Re-reads <c>next.txt</c> (the idle page's "next match" line) when it changed. Under the gate.</summary>
        private bool ReadNext()
        {
            DateTime stamp = File.Exists(_nextFile) ? File.GetLastWriteTimeUtc(_nextFile) : DateTime.MinValue;
            if (stamp == _nextStamp) return false;
            _nextStamp = stamp;
            string? next = null;
            try { if (stamp != DateTime.MinValue) next = File.ReadAllText(_nextFile).Trim(); }
            catch (IOException) { return false; }
            if (string.IsNullOrEmpty(next)) next = null;
            if (next == _next) return false;
            _next = next;
            return true;
        }

        /// <summary>
        /// A field table's result for the past matches, from its state's <c>field</c> (SeatMatch --field-scoring):
        /// "+12.40 IMPs, 5th of 38", or "+3.10 IMPs, 5 of 8 boards" when it did not play every board. Null without one.
        /// </summary>
        internal static string? FieldResult(JsonObject? field)
        {
            if (field == null || field["text"]?.ToString() is not { Length: > 0 } text) return null;
            if (field["finished"]?.GetValue<bool>() == true && field["rank"] is JsonNode rank)
                return $"{text}, {Ordinal((int)Num(rank))} of {(int)Num(field["of"])}";
            return $"{text}, {(int)Num(field["played"])} of {(int)Num(field["boards"])} boards";
        }

        private static string Ordinal(int n)
        {
            int t = n % 100;
            return n + (t is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
        }

        private string Describe() => Describe(_main);
        private static string Describe(Screen m) => m.Table is not { } t
            ? "no match"
            : $"{t["home"]} {t["homeImps"]} - {t["awayImps"]} {t["away"]}, {t["boardsDone"]} of {t["boardsTotal"]} boards";

        // ------------------------------------------------------------------ Persistence

        private sealed class Meta
        {
            public LiveMode Mode { get; set; }
            public DateTime LastPostUtc { get; set; }
            public DateTime? FinishedAtUtc { get; set; }
        }

        /// <summary>Under the gate.</summary>
        private void Save()
        {
            _savedUtc = DateTime.UtcNow;
            _dirty = false;
            if (_matchRaw == null) return;
            try
            {
                WriteAtomic(_matchFile, _matchRaw);
                WriteAtomic(_metaFile, JsonSerializer.Serialize(new Meta { Mode = _mode, LastPostUtc = _lastPostUtc, FinishedAtUtc = _finishedAtUtc }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not save the match: {ex.Message}"); }
        }

        private static void WriteAtomic(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
        }

        /// <summary>The last match, as it was when this process last saw it. Under the gate.</summary>
        private void Restore()
        {
            LoadPastIndex();
            try
            {
                if (File.Exists(_eventFile) && JsonNode.Parse(File.ReadAllText(_eventFile)) is JsonObject ev)
                {
                    _event = ev;
                    _eventUpdatedUtc = File.GetLastWriteTimeUtc(_eventFile);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log($"Could not read the saved event: {ex.Message}"); }

            if (!File.Exists(_matchFile)) return;
            try
            {
                string body = File.ReadAllText(_matchFile);
                var meta = File.Exists(_metaFile) ? JsonSerializer.Deserialize<Meta>(File.ReadAllText(_metaFile)) : null;
                if (JsonNode.Parse(body) is not JsonObject state) return;
                _matchRaw = body;
                _matchId = state["matchId"]?.GetValue<string>();
                Slim(_main, state);
                RestoreAnalysis();
                _lastPostUtc = meta?.LastPostUtc ?? File.GetLastWriteTimeUtc(_matchFile);
                _finishedAtUtc = meta?.FinishedAtUtc;
                // Live when this process stopped: it cannot know, so it says interrupted until the
                // match posts again (within 10 s, if it is still running).
                _mode = meta?.Mode switch
                {
                    LiveMode.Live => LiveMode.Interrupted,
                    LiveMode mode => mode,
                    null => IsFinished(_table) ? LiveMode.Finished : LiveMode.Interrupted,
                };
                // A match that finished before the archive existed (or before a crash mid-write) is filed now.
                if (IsFinished(_table) && _matchId != null && !_past.Any(p => p.Id == _matchId)) Archive(_main);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                Log($"Could not read the saved match ({ex.Message}); starting idle.");
            }
        }

        private void Log(string line)
        {
            string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}";
            Console.WriteLine(text);
            try { File.AppendAllText(_logFile, text + Environment.NewLine); } catch { }
        }

        // ------------------------------------------------------------------ Frames

        /// <summary>Something every page shows has changed: drops all cached frames and wakes every viewer. Under the gate.</summary>
        private void Invalidate(bool complete)
        {
            Invalidate(_main, complete);
            foreach (var s in _beside) Invalidate(s, complete);
            foreach (var v in _viewers) v.Signal.Writer.TryWrite(true);
        }

        /// <summary>One match has changed: drops its cached frames and wakes the viewers it is shown to. Under the gate.</summary>
        private void Invalidate(Screen m, bool complete)
        {
            if (complete) m.CompleteVersion++;
            m.CompleteFrame = null;
            m.TableFrame = null;
            foreach (var v in _viewers) if ((ScreenOf(v.Match) ?? _main) == m) v.Signal.Writer.TryWrite(true);
        }

        /// <summary>When this exe was built, for the page's footer: the public page is the one embedded HERE.</summary>
        private static readonly string Version = BuildStamp();
        private static string BuildStamp()
        {
            try { return File.GetLastWriteTime(typeof(LiveHost).Assembly.Location).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture); }
            catch { return ""; }
        }

        private JsonObject HostPart(Screen m) => new()
        {
            ["mode"] = m.Mode.ToString().ToLowerInvariant(),
            ["version"] = Version,
            ["dd"] = _liveDd,
            ["next"] = _next,
            ["queued"] = _queuedTitle == null ? null : new JsonObject { ["title"] = _queuedTitle, ["at"] = _queuedAtMs },
            ["screens"] = ScreensPart(),
            ["since"] = m.Mode switch
            {
                LiveMode.Finished => m.FinishedAtUtc is DateTime f ? new DateTimeOffset(f).ToUnixTimeMilliseconds() : null,
                LiveMode.Interrupted or LiveMode.Idle when m.LastPostUtc != DateTime.MinValue => new DateTimeOffset(m.LastPostUtc).ToUnixTimeMilliseconds(),
                _ => null,
            },
        };

        /// <summary>The frame for a viewer: of the match it chose while that is shown, else of the page's own. Under the gate.</summary>
        private byte[] FrameFor(Viewer viewer)
        {
            var m = ScreenOf(viewer.Match) ?? _main;
            if (viewer.Seen != m || viewer.SeenVersion != m.CompleteVersion)
            {
                viewer.Seen = m;
                viewer.SeenVersion = m.CompleteVersion;
                return m.CompleteFrame ??= Encode(BuildState(m, withRows: true));
            }
            return m.TableFrame ??= Encode(BuildState(m, withRows: false));
        }

        private JsonObject BuildState(Screen m, bool withRows)
        {
            var state = m.Table == null ? new JsonObject() : (JsonObject)m.Table.DeepClone();
            state["host"] = HostPart(m);
            if (withRows)
            {
                // The event names the match it is playing, which is the page's own.
                if (m == _main)
                {
                    _eventShown = EventIsFresh;
                    if (_eventShown) state["event"] = _event!.DeepClone();
                }
                state["full"] = true;
                state["rows"] = m.Rows == null ? new JsonArray() : m.Rows.DeepClone();
                if (m.Analysis != null) state["analysis"] = m.Analysis.DeepClone();
            }
            return state;
        }

        private static byte[] Encode(JsonObject state) => Encoding.UTF8.GetBytes($"data: {state.ToJsonString()}\n\n");

        // ------------------------------------------------------------------ HTTP

        private static byte[] LoadPage(string resource)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"{resource} is not embedded in Abra.LiveHost.");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            // CARD_PAGE_URL: a page that shows convention cards (?cards=<name>). DISCORD_INVITE_URL: the invitation to the
            // Discord server the matches are announced on. Only an http(s) URL is put in a page.
            static string Link(string setting) => Uri.TryCreate(Environment.GetEnvironmentVariable(setting), UriKind.Absolute, out var u)
                && (u.Scheme is "http" or "https") ? u.AbsoluteUri.Replace("\"", "%22").Replace("'", "%27") : "";
            return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ms.ToArray()).Replace("{{CARD_PAGE_URL}}", Link("CARD_PAGE_URL"))
                .Replace("{{DISCORD_INVITE_URL}}", Link("DISCORD_INVITE_URL")).Replace("{{ABRA_VERSION}}", Abra.Shared.AbraInfo.Version));
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { return; }
                _ = Task.Run(() => HandleAsync(ctx));
            }
        }

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            var request = ctx.Request;
            var response = ctx.Response;
            try
            {
                string path = request.Url?.AbsolutePath ?? "/";
                if (await HandleRequestsAsync(ctx, path.TrimEnd('/')).ConfigureAwait(false)) return;
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-results")
                {
                    await ReceiveResultsAsync(ctx).ConfigureAwait(false);
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-dd")
                {
                    if (!MayPublish(request)) { response.StatusCode = 403; response.Close(); return; }
                    SetLiveDd(request.QueryString["on"] == "1");
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }
                // ?main=<id>&beside=<id>,<id>: which matches are live (LiveHost.Screens.cs).
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-screens")
                {
                    if (!MayPublish(request)) { response.StatusCode = 403; response.Close(); return; }
                    SetScreens(request.QueryString["main"] is { Length: > 0 } main ? main : null,
                               (request.QueryString["beside"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-next")
                {
                    if (!MayPublish(request)) { response.StatusCode = 403; response.Close(); return; }
                    SetQueued(request.QueryString["title"],
                              long.TryParse(request.QueryString["at"], out long atMs) && atMs > 0 ? atMs : null);
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-message")
                {
                    if (!MayPublish(request)) { response.StatusCode = 403; response.Close(); return; }
                    if (request.ContentLength64 > 8192) { response.StatusCode = 413; response.Close(); return; }
                    response.StatusCode = SetMessage(await ReadBodyAsync(request).ConfigureAwait(false)) ? 204 : 500;
                    response.Close();
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-idle")
                {
                    if (!MayPublish(request)) { response.StatusCode = 403; response.Close(); return; }
                    // ?left=<id>: that match plays on off the page (LiveHost.Screens.cs).
                    if (request.QueryString["left"] is { Length: > 0 } leaves) Leave(leaves); else GoIdle();
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-analysis")
                {
                    await ReceiveAnalysisAsync(ctx).ConfigureAwait(false);
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-past")
                {
                    await ReceivePastAsync(ctx).ConfigureAwait(false);
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/delete-past")
                {
                    if (!MayPublish(request)) { response.StatusCode = 403; response.Close(); return; }
                    response.StatusCode = DeletePast(request.QueryString["id"]);
                    response.Close();
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') == "/publish-event-file")
                {
                    await ReceiveEventFileAsync(ctx).ConfigureAwait(false);
                    return;
                }
                if (request.HttpMethod == "POST" && path.TrimEnd('/') is "/publish" or "/publish-event")
                {
                    await ReceiveAsync(ctx, isEvent: path.TrimEnd('/') == "/publish-event").ConfigureAwait(false);
                    return;
                }
                if (request.HttpMethod != "GET" && request.HttpMethod != "HEAD")
                {
                    response.StatusCode = 405;
                    response.Close();
                    return;
                }
                // The match an address names (?match=): where it is shown now, or, once it has left the page, its past match.
                string? wanted = request.QueryString["match"];
                Screen? chosen;
                lock (_gate) chosen = ScreenOf(wanted);
                bool left = chosen == null && wanted != null && PastId.IsMatch(wanted) && File.Exists(PastFile(wanted));
                if (path == "/past" || path.StartsWith("/past/", StringComparison.Ordinal))
                {
                    await ServePastAsync(response, path).ConfigureAwait(false);
                    return;
                }
                if (path.StartsWith("/event/", StringComparison.Ordinal))
                {
                    await ServeEventFileAsync(response, Uri.UnescapeDataString(path["/event/".Length..])).ConfigureAwait(false);
                    return;
                }
                if (path.StartsWith("/hv/", StringComparison.Ordinal))
                {
                    string key = Uri.UnescapeDataString(path["/hv/".Length..]);
                    string? target;
                    if (left) { Redirect(response, $"../../past/{wanted}/hv/{path["/hv/".Length..]}"); return; }
                    lock (_gate) (chosen ?? _main).Handviewers.TryGetValue(key, out target);
                    if (target == null) { response.StatusCode = 404; response.Close(); return; }
                    await ForwardAsync(response, WithBoardLabel(target, key)).ConfigureAwait(false);
                    return;
                }
                switch (path.TrimEnd('/'))
                {
                    case "":
                    case "/index.html":
                        if (left) { Redirect(response, $"past/{wanted}/"); break; }
                        await WriteAsync(response, "text/html; charset=utf-8", _page).ConfigureAwait(false);
                        break;
                    case "/state":
                        byte[] frame;
                        lock (_gate) frame = Encoding.UTF8.GetBytes(BuildState(chosen ?? _main, withRows: true).ToJsonString());
                        await WriteAsync(response, "application/json; charset=utf-8", frame).ConfigureAwait(false);
                        break;
                    case "/events":
                        await StreamAsync(response, request.QueryString["tab"], wanted).ConfigureAwait(false);
                        break;
                    case "/results.html":
                        // The event's full results, as uploaded. Read from disk on each request: it is written
                        // once, at the end of a round robin.
                        if (!File.Exists(_resultsFile)) { response.StatusCode = 404; response.Close(); break; }
                        await WriteAsync(response, "text/html; charset=utf-8", await File.ReadAllBytesAsync(_resultsFile).ConfigureAwait(false)).ConfigureAwait(false);
                        break;
                    // The DDS WebAssembly solver for the replay's double dummy (watch.html loads it on demand).
                    // Fixed for this build, so a browser may keep it for a day: 480 KB once, not per board.
                    case "/dds/out.js":
                    case "/dds/dds.js":
                        response.Headers["Cache-Control"] = "public, max-age=86400";
                        await WriteAsync(response, "text/javascript; charset=utf-8", path.EndsWith("out.js", StringComparison.Ordinal) ? _ddsModule : _ddsWrapper, cache: true).ConfigureAwait(false);
                        break;
                    case "/match.pbn":
                        string? pbn, name;
                        if (left) { Redirect(response, $"past/{wanted}/match.pbn"); break; }
                        lock (_gate) { pbn = (chosen ?? _main).PbnText; name = (chosen ?? _main).PbnName; }
                        if (pbn == null) { response.StatusCode = 404; response.Close(); break; }
                        response.Headers["Content-Disposition"] = $"attachment; filename=\"{SafeFileName(name)}\"";
                        // Boards 1, 2, ... as the page numbers them; the header says which deal each one is.
                        await WriteAsync(response, "application/octet-stream", Encoding.UTF8.GetBytes(Abra.Shared.PbnBoardNumbers.Renumber(pbn))).ConfigureAwait(false);
                        break;
                    case "/health":
                        string health;
                        lock (_gate) health = $"{_mode.ToString().ToLowerInvariant()} viewers={ViewerCount()}";
                        await WriteAsync(response, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(health)).ConfigureAwait(false);
                        break;
                    default:
                        response.StatusCode = 404;
                        response.Close();
                        break;
                }
            }
            catch
            {
                try { response.Abort(); } catch { }
            }
        }

        // ------------------------------------------------------------------ Match requests
        //
        // Public (the page's port): GET /request (the form), GET /api/request/engines, GET /api/request/list,
        // GET /api/request/resolve?url= (a pasted tinyurl -> its BBO link), POST /api/request. Publish port only (Match Control): GET /requests (everything, contact included),
        // GET /requests/<id>.pbn (the uploaded boards), POST /requests/<id> (status, note, job, match state),
        // POST /publish-request-engines (the robots a visitor may pick).

        private static readonly System.Text.RegularExpressions.Regex RequestId =
            new(@"^[0-9a-f]{12}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly JsonSerializerOptions SubmissionJson = new() { PropertyNameCaseInsensitive = true };

        private static readonly HttpClient ShortLinks = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };

        /// <summary>A tinyurl.com link's target when it is a bridgebase.com page, else null. Reads the redirect only.</summary>
        private static async Task<string?> ResolveShortLinkAsync(string? url)
        {
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
                || !uri.Host.Equals("tinyurl.com", StringComparison.OrdinalIgnoreCase) && !uri.Host.EndsWith(".tinyurl.com", StringComparison.OrdinalIgnoreCase))
                return null;
            try
            {
                using var answer = await ShortLinks.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                var to = answer.Headers.Location;
                if (to == null) return null;
                if (!to.IsAbsoluteUri) to = new Uri(uri, to);
                bool bbo = to.Host.Equals("bridgebase.com", StringComparison.OrdinalIgnoreCase) || to.Host.EndsWith(".bridgebase.com", StringComparison.OrdinalIgnoreCase);
                return bbo ? to.AbsoluteUri : null;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return null; }
        }

        /// <summary>True when the path was a request route and has been answered.</summary>
        private async Task<bool> HandleRequestsAsync(HttpListenerContext ctx, string path)
        {
            var request = ctx.Request;
            var response = ctx.Response;
            bool get = request.HttpMethod is "GET" or "HEAD", post = request.HttpMethod == "POST";
            const string json = "application/json; charset=utf-8";

            if (get && path is "/request" or "/request.html")
            {
                await WriteAsync(response, "text/html; charset=utf-8", _requestPage).ConfigureAwait(false);
                return true;
            }
            if (get && path == "/api/request/engines")
            {
                await WriteAsync(response, json, Encoding.UTF8.GetBytes(_requests.EnginesJson())).ConfigureAwait(false);
                return true;
            }
            if (get && path == "/api/request/list")
            {
                var past = _past; // replaced whole when a match is filed, never changed in place
                await WriteAsync(response, json, Encoding.UTF8.GetBytes(_requests.PublicJson(id => past.Any(p => p.Id == id)))).ConfigureAwait(false);
                return true;
            }
            // A past match a visitor may ask to replay: its teams and board count, for the request form's replay mode.
            if (get && path.StartsWith("/api/request/replay/", StringComparison.Ordinal))
            {
                string pastId = Uri.UnescapeDataString(path["/api/request/replay/".Length..]);
                var source = ReplaySourceOf(pastId);
                if (source == null) { await Answer(response, 404, "That match cannot be replayed: it is not in the past matches, or its boards were not kept."); return true; }
                PastMatch? entry;
                lock (_gate) entry = _past.FirstOrDefault(p => p.Id == pastId);
                await WriteAsync(response, json, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
                {
                    id = source.Id, home = source.Home, away = source.Away, title = entry?.Title,
                    boards = MatchRequests.CountBoards(source.PbnText), finishedAt = entry?.FinishedAt,
                }))).ConfigureAwait(false);
                return true;
            }
            // A short link pasted into the request form's board box -- what the Bridge Challenge site's share
            // button copies -- to the BBO handviewer link it stands for; the form turns that into a PBN board.
            // A browser cannot read a cross-site redirect itself. tinyurl.com only, one hop, and only to bridgebase.com.
            if (get && path == "/api/request/resolve")
            {
                string? target = await ResolveShortLinkAsync(request.QueryString["url"]).ConfigureAwait(false);
                if (target == null) { await Answer(response, 400, "That link does not lead to a BBO hand viewer."); return true; }
                await WriteAsync(response, json, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { url = target }))).ConfigureAwait(false);
                return true;
            }
            if (post && path == "/api/request")
            {
                // The PBN travels as JSON text: a little more than the file, never twice it.
                string? body = await ReadBodyAsync(request, MatchRequests.MaxPbnBytes * 2 + 64 * 1024).ConfigureAwait(false);
                if (body == null) { await Answer(response, 413, "The file is too large."); return true; }
                MatchRequests.Submission? submission;
                try { submission = JsonSerializer.Deserialize<MatchRequests.Submission>(body, SubmissionJson); }
                catch (JsonException) { submission = null; }
                if (submission == null) { await Answer(response, 400, "Not a request."); return true; }
                // A replay plays the past match's own teams and boards, read here -- never a file the visitor sends.
                ReplaySource? replay = null;
                if (!string.IsNullOrEmpty(submission.ReplayOf))
                {
                    replay = ReplaySourceOf(submission.ReplayOf);
                    if (replay == null) { await Answer(response, 404, "That match cannot be replayed: it is not in the past matches, or its boards were not kept."); return true; }
                }
                var (made, error, status) = _requests.Submit(submission, ClientAddress(request), replay);
                if (made == null) { await Answer(response, status, error!); return true; }
                await WriteAsync(response, json, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id = made.Id }))).ConfigureAwait(false);
                return true;
            }

            // A match another arena shares (SharedMatches.cs). With it off, there is no such address.
            if (post && path == "/api/shared-matches" && _shared.Enabled)
            {
                if (!_shared.Admit(ClientAddress(request), DateTime.UtcNow)) { await Answer(response, 429, "That is enough matches for now. Try again in an hour."); return true; }
                string? pbn = await ReadBodyAsync(request, Abra.Shared.SharedMatch.MaxBytes).ConfigureAwait(false);
                if (pbn == null) { await Answer(response, 413, "The match is too large."); return true; }
                var (taken, text) = _shared.Take(pbn, DateTime.UtcNow);
                await Answer(response, taken, text);
                return true;
            }

            // Match Control's side: the publish port (or this machine) only, like every publish.
            bool internalRoute = path == "/publish-request-engines" || path == "/requests" || path.StartsWith("/requests/", StringComparison.Ordinal);
            if (!internalRoute) return false;
            if (!MayPublish(request)) { response.StatusCode = 403; response.Close(); return true; }

            if (post && path == "/publish-request-engines")
            {
                response.StatusCode = _requests.SetEngines(await ReadBodyAsync(request).ConfigureAwait(false)) ? 204 : 400;
                response.Close();
                return true;
            }
            if (get && path == "/requests")
            {
                await WriteAsync(response, json, Encoding.UTF8.GetBytes(_requests.FullJson())).ConfigureAwait(false);
                return true;
            }
            string rest = path.StartsWith("/requests/", StringComparison.Ordinal) ? path["/requests/".Length..] : "";
            if (get && rest.EndsWith(".pbn", StringComparison.Ordinal) && RequestId.IsMatch(rest[..^4]))
            {
                string file = _requests.PbnPath(rest[..^4]);
                if (!File.Exists(file)) { response.StatusCode = 404; response.Close(); return true; }
                await WriteAsync(response, "text/plain; charset=utf-8", await File.ReadAllBytesAsync(file).ConfigureAwait(false)).ConfigureAwait(false);
                return true;
            }
            if (post && RequestId.IsMatch(rest))
            {
                response.StatusCode = _requests.Apply(rest, await ReadBodyAsync(request).ConfigureAwait(false));
                response.Close();
                return true;
            }
            response.StatusCode = 404;
            response.Close();
            return true;
        }

        private static async Task<string> ReadBodyAsync(HttpListenerRequest request)
        {
            using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// The body as text, or null when it is longer than <paramref name="maxBytes"/>, whatever length it claims. A body that is
        /// somewhat too long is still read to its end, and not kept: on Linux an answer sent before that breaks the connection,
        /// and the sender never sees it.
        /// </summary>
        private static async Task<string?> ReadBodyAsync(HttpListenerRequest request, long maxBytes)
        {
            using var body = new MemoryStream();
            var buffer = new byte[81920];
            long read = 0, most = maxBytes * 4;
            if (request.ContentLength64 > most) return null;
            for (int n; (n = await request.InputStream.ReadAsync(buffer).ConfigureAwait(false)) > 0;)
            {
                read += n;
                if (read > most) return null;
                if (read <= maxBytes) body.Write(buffer, 0, n);
            }
            return read > maxBytes ? null : Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
        }

        private static Task Answer(HttpListenerResponse response, int status, string text)
        {
            response.StatusCode = status;
            return WriteAsync(response, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));
        }

        /// <summary>
        /// Who is asking, for the one-open-request rule. Behind the NAS's reverse proxy every request comes
        /// from the NAS, so the proxy's headers are read: X-Real-IP, else the LAST X-Forwarded-For entry
        /// (the one the proxy added -- earlier ones are whatever the visitor sent).
        /// </summary>
        private static string ClientAddress(HttpListenerRequest request)
        {
            string? real = request.Headers["X-Real-IP"]?.Trim();
            if (!string.IsNullOrEmpty(real)) return real;
            string? forwarded = request.Headers["X-Forwarded-For"];
            if (!string.IsNullOrEmpty(forwarded)) return forwarded.Split(',')[^1].Trim();
            return request.RemoteEndPoint?.Address.ToString() ?? "";
        }

        private static string SafeFileName(string? name)
        {
            string n = string.IsNullOrWhiteSpace(name) ? "match.pbn" : Path.GetFileName(name);
            return new string(n.Where(c => c >= 0x20 && c < 0x7F && c != '"' && c != '\\').ToArray());
        }

        /// <summary>
        /// A state from SeatMatch. From THIS machine only: the public side reaches us through the
        /// NAS's reverse proxy, so every outside request has the NAS as its address and is refused.
        /// </summary>
        private bool MayPublish(HttpListenerRequest request)
            => request.IsLocal || (_options.PublishPort > 0 && request.LocalEndPoint?.Port == _options.PublishPort);

        private async Task ReceiveAsync(HttpListenerContext ctx, bool isEvent)
        {
            var response = ctx.Response;
            if (!MayPublish(ctx.Request))
            {
                response.StatusCode = 403;
                response.Close();
                return;
            }
            if (ctx.Request.ContentLength64 > MaxPublishBytes)
            {
                response.StatusCode = 413;
                response.Close();
                return;
            }
            string body;
            using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                body = await reader.ReadToEndAsync().ConfigureAwait(false);
            response.StatusCode = (isEvent ? PublishEvent(body) : Publish(body)) ? 204 : 400;
            response.Close();
        }

        /// <summary>Double dummy on the live tables on or off (publish port only): every viewer is told at once.</summary>
        public void SetLiveDd(bool on)
        {
            lock (_gate)
            {
                if (_liveDd == on) return;
                _liveDd = on;
                try { File.WriteAllText(_ddFile, on ? "1" : "0"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                Log($"Double dummy on the live tables: {(on ? "on" : "off")}");
                Invalidate(complete: true);
            }
        }

        /// <summary>
        /// The next streamed match in Match Control's queue (publish port only): its title and expected start (unix
        /// ms, null = unknown). An empty title clears it. A repeat of what is shown only refreshes its stamp.
        /// </summary>
        public void SetQueued(string? title, long? atMs)
        {
            title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
            if (title is { Length: > 120 }) title = title[..120];
            lock (_gate)
            {
                _queuedStampUtc = DateTime.UtcNow;
                if (title == null) atMs = null;
                if (title == _queuedTitle && atMs == _queuedAtMs) return;
                if (title != _queuedTitle) Log(title == null ? "Streaming next: nothing queued" : $"Streaming next: {title}");
                _queuedTitle = title;
                _queuedAtMs = atMs;
                Invalidate(complete: true);
            }
        }

        /// <summary>The longest organiser's message kept (<see cref="SetMessage"/>).</summary>
        internal const int MaxMessageChars = 300;

        /// <summary>
        /// The organiser's message (publish port only; Match Control's "Live page message"): written to
        /// <c>next.txt</c>, the line the finished card and the idle page show, so it outlives a restart and can
        /// still be edited by hand. Empty or blank clears it. False when the file could not be written.
        /// </summary>
        public bool SetMessage(string? text)
        {
            text = text?.Replace("\r", "").Trim();
            if (string.IsNullOrEmpty(text)) text = null;
            else if (text.Length > MaxMessageChars) text = text[..MaxMessageChars].TrimEnd();
            lock (_gate)
            {
                try
                {
                    if (text == null) File.Delete(_nextFile);
                    else WriteAtomic(_nextFile, text);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log($"Could not write the message: {ex.Message}");
                    return false;
                }
                Log(text == null ? "Message cleared" : $"Message: {text}");
                if (ReadNext()) Invalidate(complete: true);
            }
            return true;
        }

        /// <summary>
        /// Match Control has nothing left to play: no match running or queued, no tournament in progress (publish
        /// port only). A finished or interrupted card gives way to the idle page now, not after
        /// <see cref="LiveHostOptions.FinishedHours"/>. A live match is never touched.
        /// </summary>
        public void GoIdle()
        {
            lock (_gate)
            {
                if (_mode is not (LiveMode.Finished or LiveMode.Interrupted)) return;
                Log("Match Control has nothing left to play");
                SetMode(LiveMode.Idle);
                Save();
            }
        }

        /// <summary>The review of a finished match (publish port only): see <see cref="PublishAnalysis"/>.</summary>
        private async Task ReceiveAnalysisAsync(HttpListenerContext ctx)
        {
            var response = ctx.Response;
            if (!MayPublish(ctx.Request)) { response.StatusCode = 403; response.Close(); return; }
            if (ctx.Request.ContentLength64 > MaxPublishBytes) { response.StatusCode = 413; response.Close(); return; }
            string body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
            response.StatusCode = PublishAnalysis(ctx.Request.QueryString["matchId"], ctx.Request.QueryString["state"], body);
            response.Close();
        }

        /// <summary>
        /// Match Control's review of a finished match (<c>?matchId=&amp;state=pending|failed|done</c>; for "done" the
        /// body is <c>{analysis, pbnText}</c>): shown on the finished card as "analysis" -- at once for the match on
        /// screen, which every viewer gets in a full frame -- and filed with the past match, whose download then
        /// carries the audited PBN. Returns the HTTP status: 204, 400 for a bad request, 404 for a match this
        /// host has neither on screen nor filed.
        /// </summary>
        public int PublishAnalysis(string? matchId, string? state, string body)
        {
            if (matchId == null || !PastId.IsMatch(matchId) || state is not ("pending" or "failed" or "done")) return 400;
            JsonObject analysis;
            string? pbnText = null;
            if (state == "done")
            {
                try
                {
                    if (JsonNode.Parse(body) is not JsonObject doc || doc["analysis"] is not JsonObject a) return 400;
                    analysis = (JsonObject)a.DeepClone();
                    pbnText = doc["pbnText"]?.GetValue<string>();
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return 400; }
            }
            else analysis = new JsonObject();
            analysis["state"] = state;

            lock (_gate)
            {
                bool onScreen = matchId == _matchId;
                bool filed = false;
                if (ReadPast(matchId) is { } past)
                {
                    past["analysis"] = analysis.DeepClone();
                    if (pbnText != null && past["pbnText"] != null) past["pbnText"] = pbnText;
                    try
                    {
                        WriteAtomic(PastFile(matchId), past.ToJsonString());
                        filed = true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not file the review of {matchId}: {ex.Message}"); }
                }
                if (onScreen)
                {
                    _analysis = analysis;
                    if (pbnText != null && _pbnText != null) { _analysisPbn = pbnText; _pbnText = pbnText; }
                    try { WriteAtomic(_analysisFile, new JsonObject { ["matchId"] = matchId, ["analysis"] = analysis.DeepClone(), ["pbnText"] = _analysisPbn }.ToJsonString()); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not save the review: {ex.Message}"); }
                    Invalidate(complete: true);
                }
                if (_beside.FirstOrDefault(s => s.Id == matchId) is { } beside)
                {
                    beside.Analysis = (JsonObject)analysis.DeepClone();
                    if (pbnText != null && beside.PbnText != null) beside.AnalysisPbn = beside.PbnText = pbnText;
                    Invalidate(beside, complete: true);
                    filed = true;
                }
                if (!onScreen && !filed) return 404;
                Log($"Review of {matchId}: {state}{(onScreen ? "" : " (past match)")}");
            }
            return 204;
        }

        /// <summary>The review of the match on screen, as saved before a restart. Under the gate, after the match is restored.</summary>
        private void RestoreAnalysis()
        {
            try
            {
                if (!File.Exists(_analysisFile) || JsonNode.Parse(File.ReadAllText(_analysisFile)) is not JsonObject saved) return;
                if (saved["matchId"]?.GetValue<string>() != _matchId) return;
                _analysis = (saved["analysis"] as JsonObject)?.DeepClone() as JsonObject;
                _analysisPbn = saved["pbnText"]?.GetValue<string>();
                if (_analysisPbn != null && _pbnText != null) _pbnText = _analysisPbn;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
            {
                Log($"Could not read the saved review: {ex.Message}");
            }
        }

        /// <summary>
        /// A filed past match as a replay request needs it -- its teams (a self-match's " (home)" taken off) and its PBN
        /// as SeatMatch wrote it -- or null: no such match, or one filed without its PBN.
        /// </summary>
        private ReplaySource? ReplaySourceOf(string id)
        {
            if (!PastId.IsMatch(id)) return null;
            lock (_gate)
            {
                var entry = _past.FirstOrDefault(p => p.Id == id);
                // A field table is no match to replay: its file holds one table, and the field it was scored against is not kept.
                if (entry == null || entry.Recorded == true || entry.Field != null || ReadPast(id) is not { } file) return null;
                if (file["pbnText"] is not JsonValue v || !v.TryGetValue(out string? pbn) || string.IsNullOrEmpty(pbn)) return null;
                string pbnName = file["pbnName"] is JsonValue n && n.TryGetValue(out string? fileName) && !string.IsNullOrEmpty(fileName)
                    ? fileName : $"{RobotName(entry.Home)}-vs-{RobotName(entry.Away)}.pbn";
                return new ReplaySource(id, RobotName(entry.Home), RobotName(entry.Away), pbnName, pbn);
            }
        }

        /// <summary>A filed past match's file, or null. Under the gate.</summary>
        private JsonObject? ReadPast(string id)
        {
            try { return File.Exists(PastFile(id)) ? JsonNode.Parse(File.ReadAllText(PastFile(id))) as JsonObject : null; }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>A finished match for the past matches (publish port only, like every publish): see <see cref="PublishPast"/>.</summary>
        private async Task ReceivePastAsync(HttpListenerContext ctx)
        {
            var response = ctx.Response;
            if (!MayPublish(ctx.Request)) { response.StatusCode = 403; response.Close(); return; }
            if (ctx.Request.ContentLength64 > MaxPublishBytes) { response.StatusCode = 413; response.Close(); return; }
            long? finishedAt = long.TryParse(ctx.Request.QueryString["finishedAt"], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out long ms) ? ms : null;
            string body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
            response.StatusCode = PublishPast(body, finishedAt) ? 204 : 400;
            response.Close();
        }

        /// <summary>
        /// Kept in the data folder and served at /results.html; the event names it.
        /// </summary>
        private async Task ReceiveResultsAsync(HttpListenerContext ctx)
        {
            var response = ctx.Response;
            if (!MayPublish(ctx.Request)) { response.StatusCode = 403; response.Close(); return; }
            if (ctx.Request.ContentLength64 > MaxResultsBytes) { response.StatusCode = 413; response.Close(); return; }
            string tmp = _resultsFile + ".tmp";
            await using (var file = File.Create(tmp))
                await ctx.Request.InputStream.CopyToAsync(file).ConfigureAwait(false);
            File.Move(tmp, _resultsFile, overwrite: true);
            Log($"Results page: {new FileInfo(_resultsFile).Length / 1024} KB");
            response.StatusCode = 204;
            response.Close();
        }

        // ------------------------------------------------------------------ The event's match files
        //
        // The page's robot view links them: /event/<name>.pbn for one match, /event/robot/<Engine>.zip for every
        // match of one robot, /event/all.zip for the event. Only files the CURRENT event names are served, so a
        // file left over from an earlier event is never reachable.

        private static readonly System.Text.RegularExpressions.Regex EventFileName =
            new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,120}\.pbn$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private string EventFilesDir => Path.Combine(_options.DataDir, "event-files");

        private async Task ReceiveEventFileAsync(HttpListenerContext ctx)
        {
            var response = ctx.Response;
            if (!MayPublish(ctx.Request)) { response.StatusCode = 403; response.Close(); return; }
            if (ctx.Request.ContentLength64 > MaxPublishBytes) { response.StatusCode = 413; response.Close(); return; }
            string? name = ctx.Request.QueryString["name"];
            if (name == null || !EventFileName.IsMatch(name)) { response.StatusCode = 400; response.Close(); return; }
            Directory.CreateDirectory(EventFilesDir);
            string target = Path.Combine(EventFilesDir, name), tmp = target + ".tmp";
            await using (var file = File.Create(tmp))
                await ctx.Request.InputStream.CopyToAsync(file).ConfigureAwait(false);
            File.Move(tmp, target, overwrite: true);
            response.StatusCode = 204;
            response.Close();
        }

        /// <summary>The event's results that name an uploaded file: (home, away, file name).</summary>
        private List<(string Home, string Away, string File)> EventFiles()
        {
            var list = new List<(string, string, string)>();
            lock (_gate)
            {
                if (_event?["results"] is not JsonArray results) return list;
                foreach (var r in results.OfType<JsonObject>())
                {
                    string? file = r["file"]?.GetValue<string>(), home = r["home"]?.GetValue<string>(), away = r["away"]?.GetValue<string>();
                    if (file != null && home != null && away != null && EventFileName.IsMatch(file)) list.Add((home, away, file));
                }
            }
            return list;
        }

        private async Task ServeEventFileAsync(HttpListenerResponse response, string rest)
        {
            var files = EventFiles();
            if (rest.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                // robot/<Engine>.zip or all.zip
                string? engine = rest.StartsWith("robot/", StringComparison.Ordinal) ? rest["robot/".Length..^".zip".Length] : null;
                if (engine == null && rest != "all.zip") { response.StatusCode = 404; response.Close(); return; }
                var chosen = files.Where(f => engine == null || f.Home == engine || f.Away == engine)
                                  .Select(f => Path.Combine(EventFilesDir, f.File)).Where(File.Exists).ToList();
                if (chosen.Count == 0) { response.StatusCode = 404; response.Close(); return; }
                using var ms = new MemoryStream();
                using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                    foreach (string path in chosen)
                        System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, path, Path.GetFileName(path), System.IO.Compression.CompressionLevel.Optimal);
                response.Headers["Content-Disposition"] = $"attachment; filename=\"{SafeFileName(engine == null ? "all-matches.zip" : engine + "-matches.zip")}\"";
                await WriteAsync(response, "application/zip", ms.ToArray()).ConfigureAwait(false);
                return;
            }
            if (!files.Any(f => f.File == rest) || !File.Exists(Path.Combine(EventFilesDir, rest)))
            {
                response.StatusCode = 404;
                response.Close();
                return;
            }
            // The page reads it with fetch() for the board list; a link with "download" saves it.
            await WriteAsync(response, "text/plain; charset=utf-8", await File.ReadAllBytesAsync(Path.Combine(EventFilesDir, rest)).ConfigureAwait(false)).ConfigureAwait(false);
        }

        // ------------------------------------------------------------------ Past matches
        //
        // Every finished match is filed in data/past/<matchId>.json: the viewer's state as the finished card
        // showed it (scoresheet included), its handviewer links and its PBN. /past/ lists them, newest
        // first; /past/<id>/ is the live page itself, which there reads /past/<id>/state once instead of
        // the stream, so its relative links -- hv/BOARD/ROOM, match.pbn -- land on that match's routes.
        // Only finished matches are filed: an interrupted one is resumed as a new match whose carry-over
        // holds it, and the resumed match is filed when it finishes.

        private sealed class PastMatch
        {
            public string Id { get; set; } = "";
            public string Home { get; set; } = "";
            public string Away { get; set; } = "";
            public string? Title { get; set; }
            public string? Status { get; set; }
            public bool Duplicate { get; set; }
            public double HomeImps { get; set; }
            public double AwayImps { get; set; }
            public long HomeScore { get; set; }
            /// <summary>A field table's result against the field ("+12.40 IMPs, 5th of 38"); null for any other match.</summary>
            public string? Field { get; set; }
            public int Boards { get; set; }
            /// <summary>Unix milliseconds.</summary>
            public long FinishedAt { get; set; }
            /// <summary>The match's PBN is filed with it (<c>/past/&lt;id&gt;/match.pbn</c>). Null on an index line written
            /// before this was recorded; <see cref="LoadPastIndex"/> fills it in from the match's file.</summary>
            public bool? HasPbn { get; set; }
            /// <summary>Shown from a file, as a match from BBO Vugraph: its teams are not robots, so it cannot be asked for
            /// again. Null on an older index line: it was not.</summary>
            public bool? Recorded { get; set; }
        }

        private static readonly System.Text.RegularExpressions.Regex PastId =
            new(@"^[A-Za-z0-9_-]{1,64}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly JsonSerializerOptions PastJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        /// <summary>Newest first. Under the gate.</summary>
        private List<PastMatch> _past = new();

        private string PastDir => Path.Combine(_options.DataDir, "past");
        private string PastIndexFile => Path.Combine(PastDir, "index.json");
        private string PastFile(string id) => Path.Combine(PastDir, id + ".json");

        /// <summary>Under the gate.</summary>
        private void LoadPastIndex()
        {
            try
            {
                if (File.Exists(PastIndexFile))
                    _past = JsonSerializer.Deserialize<List<PastMatch>>(File.ReadAllText(PastIndexFile), PastJson) ?? new();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log($"Could not read the past matches: {ex.Message}"); }

            // Index lines from before HasPbn and Recorded were kept: look in each match's file once and write the answer back.
            // Not in the older ones for Recorded: no match was shown from a file then, and a thousand files take half a minute.
            long firstRecorded = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            bool backfilled = false;
            foreach (var p in _past.Where(p => p.HasPbn == null || (p.Recorded == null && p.FinishedAt >= firstRecorded)))
            {
                try
                {
                    var file = File.Exists(PastFile(p.Id)) ? JsonNode.Parse(File.ReadAllText(PastFile(p.Id))) : null;
                    p.HasPbn = file?["pbnText"] is JsonValue v && v.TryGetValue(out string? _);
                    p.Recorded = IsRecorded(file?["state"]);
                    backfilled = true;
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log($"Could not read past match {p.Id}: {ex.Message}"); }
            }
            if (backfilled)
            {
                try { WriteAtomic(PastIndexFile, JsonSerializer.Serialize(_past, PastJson)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not update the past matches index: {ex.Message}"); }
            }
        }

        private static bool IsRecorded(JsonNode? state) => state?["recorded"] is JsonValue v && v.TryGetValue(out bool recorded) && recorded;

        private static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? d : 0;

        /// <summary>Files a finished match on screen (again, if a later post changed it). Under the gate.</summary>
        private void Archive(Screen m)
        {
            if (m.Table == null || m.Id == null || IsDeleted(m.Id)) return;
            if (FilePast(m.Id, m.Table, m.Rows ?? new JsonArray(), m.Handviewers, m.PbnName, m.PbnText,
                    new DateTimeOffset(m.FinishedAtUtc ?? DateTime.UtcNow).ToUnixTimeMilliseconds(), m.Analysis) == true)
                Log($"Filed as a past match: {Describe(m)}");
        }

        /// <summary>
        /// A finished match's state from elsewhere -- <c>Abra.SeatMatch --past-state</c> on a match played before
        /// the archive existed, or one that was not streamed -- filed as a past match. The live page is not
        /// touched. <c>?finishedAt=</c> (Unix ms) dates it; without it, now. Returns false for a body that is not
        /// a finished match state.
        /// </summary>
        public bool PublishPast(string body, long? finishedAt)
        {
            JsonObject state;
            try { state = JsonNode.Parse(body) as JsonObject ?? throw new JsonException("not an object"); }
            catch (JsonException) { return false; }
            string? id = state["matchId"]?.GetValue<string>();
            if (id == null || !IsFinished(state)) return false;

            var table = (JsonObject)state.DeepClone();
            var rows = table["rows"] as JsonArray ?? new JsonArray();
            table.Remove("rows");
            // Under a past match's finished card the last board's tables are not worth their bytes.
            table["rooms"] = new JsonObject();
            table.Remove("roomResults");
            var handviewers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows.OfType<JsonObject>())
            {
                string board = row["board"]?.GetValue<string>() ?? "";
                if (row["open"] is JsonObject open) LinkHandviewer(handviewers, open, board, "Open");
                if (row["closed"] is JsonObject closed) LinkHandviewer(handviewers, closed, board, "Closed");
            }
            string? pbnName = null, pbnText = null;
            if (table["resultFile"] is JsonObject file)
            {
                pbnName = file["name"]?.GetValue<string>() ?? "match.pbn";
                pbnText = file["text"]?.GetValue<string>();
                table["resultFile"] = pbnText == null ? null : new JsonObject { ["name"] = pbnName, ["url"] = "match.pbn" };
            }
            bool? filed;
            lock (_gate) filed = FilePast(id, table, rows, handviewers, pbnName, pbnText, finishedAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (filed == null) return false;
            Log($"Past match {(filed == true ? "filed" : "refiled")}: {table["home"]} v {table["away"]}, {rows.Count} boards");
            return true;
        }

        /// <summary>
        /// Takes a match off the past matches (publish port only: Match Control's Past matches page). The match on screen
        /// is remembered as deleted, or a late post or a restart would file it again; only <see cref="PublishPast"/>,
        /// Match Control filing it anew after it was played on, brings it back. Returns the HTTP status.
        /// </summary>
        public int DeletePast(string? id)
        {
            if (id == null || !PastId.IsMatch(id)) return 400;
            lock (_gate)
            {
                if (!_past.Any(p => p.Id == id)) return 404;
                try
                {
                    if (id == _matchId) File.WriteAllText(PastDeletedFile, id);
                    var left = _past.Where(p => p.Id != id).ToList();
                    WriteAtomic(PastIndexFile, JsonSerializer.Serialize(left, PastJson));
                    _past = left;
                    File.Delete(PastFile(id));
                    if (_beside.RemoveAll(s => s.Id == id) > 0) Invalidate(complete: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log($"Could not delete past match {id}: {ex.Message}");
                    return 500;
                }
                Log($"Past match {id} deleted");
                return 204;
            }
        }

        /// <summary>The match on screen, when it was deleted from the past matches.</summary>
        private string PastDeletedFile => Path.Combine(PastDir, "deleted.txt");

        private bool IsDeleted(string id)
        {
            try { return File.Exists(PastDeletedFile) && File.ReadAllText(PastDeletedFile).Trim() == id; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// Writes one past match and its line in the index. True: filed for the first time; false: filed again
        /// (same id); null: not filed. Under the gate.
        /// </summary>
        private bool? FilePast(string id, JsonObject table, JsonArray rows, IReadOnlyDictionary<string, string> handviewerUrls,
                               string? pbnName, string? pbnText, long finishedAt, JsonObject? analysis = null)
        {
            if (!PastId.IsMatch(id)) return null;
            // Filed again (a refile, a late post) without a review: the one already filed stays, with its audited PBN.
            if (analysis == null && ReadPast(id) is { } before && before["analysis"] is JsonObject kept)
            {
                analysis = (JsonObject)kept.DeepClone();
                if (before["pbnText"]?.GetValue<string>() is string audited) pbnText = audited;
            }
            var state = (JsonObject)table.DeepClone();
            state.Remove("paused");
            state["full"] = true;
            state["rows"] = rows.DeepClone();
            var handviewers = new JsonObject();
            foreach (var (key, url) in handviewerUrls) handviewers[key] = url;
            var file = new JsonObject
            {
                ["state"] = state,
                ["finishedAt"] = finishedAt,
                ["handviewers"] = handviewers,
                ["pbnName"] = pbnName,
                ["pbnText"] = pbnText,
                ["analysis"] = analysis?.DeepClone(),
            };

            int boards = rows.OfType<JsonObject>().Count(r => r["void"] == null && r["carried"]?.GetValue<bool>() != true)
                       + (int)Num(table["carriedBoards"]);
            var entry = new PastMatch
            {
                Id = id,
                Home = table["home"]?.ToString() ?? "",
                Away = table["away"]?.ToString() ?? "",
                Title = table["title"]?.ToString(),
                Status = table["status"]?.ToString(),
                Duplicate = table["duplicate"]?.GetValue<bool>() == true,
                HomeImps = Num(table["homeImps"]) + Num(table["carryHome"]),
                AwayImps = Num(table["awayImps"]) + Num(table["carryAway"]),
                HomeScore = (long)Num(table["homeScore"]),
                Field = FieldResult(table["field"] as JsonObject),
                Boards = boards,
                FinishedAt = finishedAt,
                HasPbn = pbnText != null,
                Recorded = IsRecorded(table),
            };
            try
            {
                Directory.CreateDirectory(PastDir);
                WriteAtomic(PastFile(id), file.ToJsonString());
                bool known = _past.Any(p => p.Id == entry.Id);
                _past = _past.Where(p => p.Id != entry.Id).Append(entry).OrderByDescending(p => p.FinishedAt).ToList();
                WriteAtomic(PastIndexFile, JsonSerializer.Serialize(_past, PastJson));
                return !known;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log($"Could not file the past match: {ex.Message}");
                return null;
            }
        }

        // /past/<id>/ is a match's address from its start, so a link to it (Discord's "Live now") always means that match:
        // while it is on the live page it leads there, once filed it shows the finished match, and in between -- paused, with
        // another match on the page -- it tells how far the match is. Kept in data/unfinished.json.

        private sealed class UnfinishedMatch
        {
            public string Home { get; set; } = "";
            public string Away { get; set; } = "";
            public string? Title { get; set; }
            public double HomeImps { get; set; }
            public double AwayImps { get; set; }
            public int Played { get; set; }
            public int Total { get; set; }
            /// <summary>When it left the page, Unix milliseconds.</summary>
            public long LeftAt { get; set; }
        }

        private const int MaxUnfinished = 100;
        private string UnfinishedFile => Path.Combine(_options.DataDir, "unfinished.json");

        /// <summary>The match on screen gives way to match <paramref name="next"/>: noted when it was not finished. Under the gate.</summary>
        private void LeaveUnfinished(string next)
        {
            ForgetUnfinished(next);   // back on the page
            NoteUnfinished(_main);
        }

        private void ForgetUnfinished(string id)
        {
            var all = ReadUnfinished();
            if (all.Remove(id)) WriteUnfinished(all);
        }

        /// <summary>How far a match is that leaves the page before its end. Under the gate.</summary>
        private void NoteUnfinished(Screen m)
        {
            if (m.Table is not { } table || IsFinished(table) || m.Id is not { } id || !PastId.IsMatch(id)) return;
            var all = ReadUnfinished();
            all[id] = new UnfinishedMatch
            {
                Home = table["home"]?.ToString() ?? "", Away = table["away"]?.ToString() ?? "", Title = table["title"]?.ToString(),
                HomeImps = Num(table["homeImps"]) + Num(table["carryHome"]), AwayImps = Num(table["awayImps"]) + Num(table["carryAway"]),
                Played = (m.Rows ?? new JsonArray()).OfType<JsonObject>().Count(r => r["carried"]?.GetValue<bool>() != true),
                Total = (int)Num(table["boardsTotal"]), LeftAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            WriteUnfinished(all);
        }

        private void WriteUnfinished(Dictionary<string, UnfinishedMatch> all)
        {
            var newest = all.OrderByDescending(m => m.Value.LeftAt).Take(MaxUnfinished).ToDictionary(m => m.Key, m => m.Value);
            try { WriteAtomic(UnfinishedFile, JsonSerializer.Serialize(newest, PastJson)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not note the unfinished match: {ex.Message}"); }
        }

        private Dictionary<string, UnfinishedMatch> ReadUnfinished()
        {
            try
            {
                if (File.Exists(UnfinishedFile)) return JsonSerializer.Deserialize<Dictionary<string, UnfinishedMatch>>(File.ReadAllText(UnfinishedFile), PastJson) ?? new();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log($"Could not read the unfinished matches: {ex.Message}"); }
            return new();
        }

        /// <summary>The page of a match that is neither on the live page nor filed; null = never seen here. It looks again every minute.</summary>
        private static string NotHereHtml(UnfinishedMatch? m, string? live)
        {
            string match = m == null ? "This match" : $"<span class=\"h\">{Html(m.Home)}</span> v <span class=\"a\">{Html(m.Away)}</span>";
            string text = m == null ? "It is not on the live page now. It may be about to start, or it is no longer kept here."
                : $"{(m.Total > 0 ? $"After {m.Played} of {m.Total} boards. " : "")}The match is not finished, and is not on the live page now.";
            return $$"""
                <!doctype html>
                <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><meta http-equiv="refresh" content="60">
                <title>{{(m == null ? "Match" : Html($"{m.Home} v {m.Away}"))}}</title>
                <style>
                  body { margin: 0; background: #0d1f17; color: #f2f5f3; font-family: "Segoe UI", system-ui, sans-serif; text-align: center; }
                  main { max-width: 640px; margin: 12vh auto 0; padding: 32px 24px; background: #10261b; border: 1px solid #2a4b3a; border-radius: 14px; }
                  h1 { font-size: 30px; margin: 0; } .score { font-size: 44px; font-weight: 700; margin: 14px 0; }
                  p { color: #a9c2b4; line-height: 1.5; } a { color: #ffd84a; } .h { color: #4aa3ff; } .a { color: #ff8a5c; }
                </style></head><body><main>
                <h1>{{match}}</h1>
                {{(m == null ? "" : $"<div class=\"score\">{ImpText(m.HomeImps)} &ndash; {ImpText(m.AwayImps)}</div>")}}
                <p>{{text}} Keep this page open: it shows the match when it goes on, and the result when it is over.</p>
                <p><a href="../../">{{(live == null ? "The live page" : "Live now: " + Html(live))}}</a> &middot; <a href="../">Past matches</a></p>
                </main></body></html>
                """;
        }

        private static void Redirect(HttpListenerResponse response, string location)
        {
            // Relative on purpose: the page is served behind the NAS's proxy, which may add a path prefix.
            response.StatusCode = 302;
            response.Headers["Location"] = location;
            response.Close();
        }

        /// <summary>The longest address sent as a redirect: a proxy in front may refuse a reply whose headers fill
        /// its buffer (nginx: 4 KB by default, answered as 502 Bad Gateway).</summary>
        internal const int MaxRedirectLength = 2000;

        /// <summary>Sends the browser on to another site. A handviewer address holds the whole board with every
        /// alert, so a long one goes in a small page that forwards at once, not in a header.</summary>
        private static async Task ForwardAsync(HttpListenerResponse response, string url)
        {
            if (url.Length <= MaxRedirectLength)
            {
                response.Redirect(url);
                response.Close();
                return;
            }
            string target = WebUtility.HtmlEncode(url);
            await WriteAsync(response, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(
                "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Opening the board</title>"
                + $"<meta http-equiv=\"refresh\" content=\"0;url={target}\"></head>"
                + $"<body><p><a href=\"{target}\">Open the board</a></p></body></html>")).ConfigureAwait(false);
        }

        private static void NotFound(HttpListenerResponse response)
        {
            response.StatusCode = 404;
            response.Close();
        }

        private async Task ServePastAsync(HttpListenerResponse response, string path)
        {
            if (path == "/past") { Redirect(response, "past/"); return; }
            string rest = path["/past/".Length..];
            if (rest is "" or "index.html")
            {
                List<PastMatch> list;
                lock (_gate) list = _past.ToList();
                await WriteAsync(response, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PastListHtml(list))).ConfigureAwait(false);
                return;
            }
            if (rest == "index.json")
            {
                string json;
                lock (_gate) json = JsonSerializer.Serialize(_past, PastJson);
                await WriteAsync(response, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
                return;
            }

            int slash = rest.IndexOf('/');
            string id = slash < 0 ? rest : rest[..slash];
            if (!PastId.IsMatch(id)) { NotFound(response); return; }
            // The page's links are relative to its folder: /past/<id> must become /past/<id>/.
            if (slash < 0) { Redirect(response, id + "/"); return; }
            string sub = rest[(slash + 1)..];
            if (sub is "" or "index.html")
            {
                bool onPage, beside;
                string? live = null;
                UnfinishedMatch? unfinished = null;
                lock (_gate)
                {
                    onPage = id == _matchId && _table != null && !IsFinished(_table);
                    beside = _beside.Any(s => s.Id == id && !IsFinished(s.Table));
                    if (_table != null && _mode == LiveMode.Live) live = $"{_table["home"]} v {_table["away"]}";
                    if (!onPage && !File.Exists(PastFile(id))) ReadUnfinished().TryGetValue(id, out unfinished);
                }
                if (onPage) { Redirect(response, "../../"); return; }
                if (beside) { Redirect(response, "../../" + Query(id)); return; }
                if (!File.Exists(PastFile(id)))
                {
                    if (unfinished == null) response.StatusCode = 404;
                    await WriteAsync(response, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(NotHereHtml(unfinished, live))).ConfigureAwait(false);
                    return;
                }
                await WriteAsync(response, "text/html; charset=utf-8", _page).ConfigureAwait(false);
                return;
            }

            JsonObject? file;
            try { file = File.Exists(PastFile(id)) ? JsonNode.Parse(await File.ReadAllTextAsync(PastFile(id)).ConfigureAwait(false)) as JsonObject : null; }
            catch (Exception ex) when (ex is IOException or JsonException) { file = null; }
            if (file == null) { NotFound(response); return; }

            if (sub == "state" && file["state"] is JsonObject state)
            {
                state["host"] = new JsonObject
                {
                    ["mode"] = "finished",
                    ["archive"] = true,
                    ["version"] = Version,
                    ["since"] = file["finishedAt"]?.DeepClone(),
                };
                if (file["analysis"] is JsonObject analysis) state["analysis"] = analysis.DeepClone();
                await WriteAsync(response, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(state.ToJsonString())).ConfigureAwait(false);
                return;
            }
            if (sub == "match.pbn" && file["pbnText"]?.GetValue<string>() is string pbn)
            {
                response.Headers["Content-Disposition"] = $"attachment; filename=\"{SafeFileName(file["pbnName"]?.GetValue<string>())}\"";
                // Filed as SeatMatch wrote it (deal numbers); handed out numbered 1, 2, ... as the page shows it.
                await WriteAsync(response, "application/octet-stream", Encoding.UTF8.GetBytes(Abra.Shared.PbnBoardNumbers.Renumber(pbn))).ConfigureAwait(false);
                return;
            }
            if (sub.StartsWith("hv/", StringComparison.Ordinal)
                && file["handviewers"]?[Uri.UnescapeDataString(sub["hv/".Length..])]?.GetValue<string>() is string target)
            {
                await ForwardAsync(response, WithBoardLabel(target, Uri.UnescapeDataString(sub["hv/".Length..]))).ConfigureAwait(false);
                return;
            }
            NotFound(response);
        }

        private static string Html(string? text) => WebUtility.HtmlEncode(text ?? "");

        private static string ImpText(double x) => Math.Round(x, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The list of past matches, newest first, in the live page's colours.</summary>
        private static string PastListHtml(List<PastMatch> list)
        {
            var sb = new StringBuilder();
            sb.Append("""
                <!doctype html>
                <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Past matches</title>
                <style>
                  :root { --bg: #0d1f17; --panel: #10261b; --ink: #f2f5f3; --muted: #a9c2b4; --line: #2a4b3a; --home: #4aa3ff; --away: #ff8a5c; --act: #ffd84a; }
                  * { box-sizing: border-box; }
                  body { margin: 0; background: var(--bg); color: var(--ink); font-family: "Segoe UI", system-ui, sans-serif; }
                  main { max-width: 980px; margin: 0 auto; padding: 24px 16px 48px; }
                  h1 { font-size: 26px; margin: 0 0 4px; letter-spacing: .04em; }
                  .sub { color: var(--muted); margin-bottom: 18px; }
                  a { color: var(--act); }
                  table { width: 100%; border-collapse: collapse; background: var(--panel); border: 1px solid var(--line); border-radius: 12px; overflow: hidden; }
                  th, td { padding: 9px 12px; text-align: left; border-bottom: 1px solid var(--line); }
                  th { color: var(--muted); font-weight: 600; font-size: 14px; }
                  tr:last-child td { border-bottom: 0; }
                  tbody tr { cursor: pointer; } tbody tr:hover { background: #163324; }
                  td.num, th.num { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
                  td.when { white-space: nowrap; color: var(--muted); }
                  td.match a { color: var(--ink); text-decoration: none; font-weight: 600; }
                  .h { color: var(--home); } .a { color: var(--away); }
                  .title { color: var(--muted); font-size: 13px; font-weight: 400; display: block; }
                  .empty { color: var(--muted); padding: 24px; text-align: center; }
                  .filter { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-bottom: 12px; color: var(--muted); }
                  .filter select { background: var(--panel); color: var(--ink); border: 1px solid var(--line); border-radius: 8px; padding: 6px 8px; font: inherit; }
                  .stats { display: flex; flex-wrap: wrap; gap: 8px 28px; margin: 0 0 12px; padding: 10px 12px; background: var(--panel); border: 1px solid var(--line); border-radius: 12px; }
                  .stats[hidden] { display: none; }
                  .stats div { font-size: 13px; color: var(--muted); }
                  .stats b { display: block; font-size: 18px; color: var(--ink); font-variant-numeric: tabular-nums; }
                  .stats .note { flex-basis: 100%; }
                  th.pbn, td.pbn { text-align: center; white-space: nowrap; }
                  a.dl { display: inline-block; padding: 3px 9px; border: 1px solid var(--line); border-radius: 8px; color: var(--act); text-decoration: none; font-size: 13px; }
                  a.dl:hover { background: #1d3d2c; }
                  tr[hidden] { display: none; }
                  @media (max-width: 640px) { th.boards, td.boards { display: none; } th, td { padding: 8px 6px; } }
                </style></head><body><main>
                <h1>Past matches</h1>
                <div class="sub"><a href="../">&larr; Live view</a> &middot; click a match for its scoresheet</div>
                """);
            if (list.Count == 0)
            {
                sb.Append("<div class=\"empty\">No finished matches yet.</div>");
            }
            else
            {
                // The robot filter: every robot's name, with a self-match's " (home)"/" (away)" taken off. The second robot's
                // choices depend on the first, so the page makes them.
                var played = list.Where(p => p.Recorded != true).ToList();
                var robots = played.SelectMany(p => new[] { RobotName(p.Home), RobotName(p.Away) })
                                 .Where(r => r.Length > 0)
                                 .GroupBy(r => r, StringComparer.OrdinalIgnoreCase)
                                 .Select(g => (Name: g.Key, Count: played.Count(p => string.Equals(RobotName(p.Home), g.Key, StringComparison.OrdinalIgnoreCase)
                                                                               || string.Equals(RobotName(p.Away), g.Key, StringComparison.OrdinalIgnoreCase))))
                                 .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase);
                sb.Append("<div class=\"filter\"><label for=\"robot\">Robot</label> <select id=\"robot\"><option value=\"\">All robots</option>");
                foreach (var (name, count) in robots)
                    sb.Append($"<option value=\"{Html(name)}\">{Html(name)} ({count})</option>");
                sb.Append("</select> <label for=\"against\">against</label> <select id=\"against\" disabled><option value=\"\">Any robot</option>");
                // Which kind: team matches, or tables against a field (MatchJob.EntrantSeat), kept in ?kind=.
                sb.Append("</select> <label for=\"kind\">Show</label> <select id=\"kind\"><option value=\"\">All matches</option>"
                          + "<option value=\"match\">Team matches</option><option value=\"field\">Tables against a field</option></select>");
                sb.Append($" <span id=\"shown\">{list.Count} matches</span></div><div id=\"stats\" class=\"stats\" hidden></div>");

                sb.Append("<table><thead><tr><th>Finished</th><th>Match</th><th class=\"num\">Result</th><th class=\"num boards\">Boards</th><th class=\"pbn\">PBN / replay</th></tr></thead><tbody>");
                foreach (var p in list)
                {
                    string href = Uri.EscapeDataString(p.Id) + "/";
                    string result = p.Duplicate
                        ? $"<span class=\"h\">{ImpText(p.HomeImps)}</span> &ndash; <span class=\"a\">{ImpText(p.AwayImps)}</span>"
                        : p.Field != null ? $"<span class=\"a\" title=\"Against the field\">{Html(p.Field)}</span>"
                        : $"N/S {(p.HomeScore > 0 ? "+" : "")}{p.HomeScore}";
                    string status = string.IsNullOrEmpty(p.Status) || p.Status == "Final" ? "" : $" ({Html(p.Status)})";
                    string title = string.IsNullOrEmpty(p.Title) ? "" : $"<span class=\"title\">{Html(p.Title)}</span>";
                    // Replay: a request to play the same boards with the same robots again -- a line on the request list
                    // that the Match Control operator accepts or declines, like any other request.
                    string pbn = p.HasPbn == false
                        ? "<td class=\"pbn\"></td>"
                        : $"<td class=\"pbn\"><a class=\"dl\" href=\"{href}match.pbn\" download title=\"Download the match's PBN\">&#x2B73; PBN</a> "
                          + (p.Recorded == true || p.Field != null ? "</td>" :
                             $"<a class=\"dl\" href=\"../request?replay={Uri.EscapeDataString(p.Id)}\" title=\"Ask for this match to be played again: the same robots and boards\">&#x21BB; Replay</a></td>");
                    sb.Append($"<tr data-href=\"{href}\" data-home=\"{Robot(p, p.Home)}\" data-away=\"{Robot(p, p.Away)}\" data-boards=\"{p.Boards}\"{Imps(p)} data-kind=\"{(p.Field != null ? "field" : "match")}\"><td class=\"when\" data-ms=\"{p.FinishedAt}\"></td>")
                      .Append($"<td class=\"match\"><a href=\"{href}\"><span class=\"h\">{Html(p.Home)}</span> vs <span class=\"a\">{Html(p.Away)}</span></a>{status}{title}</td>")
                      .Append($"<td class=\"num\">{result}</td><td class=\"num boards\">{p.Boards}</td>{pbn}</tr>");
                }
                sb.Append("</tbody></table>");
            }
            sb.Append("""
                </main><script>
                for (const td of document.querySelectorAll("td.when")) {
                  const d = new Date(+td.dataset.ms);
                  td.textContent = d.toLocaleDateString([], { day: "numeric", month: "short", year: "numeric" }) + " " + d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
                }
                document.querySelector("tbody")?.addEventListener("click", e => {
                  const tr = e.target.closest("tr[data-href]");
                  if (tr && !e.target.closest("a")) location.href = tr.dataset.href;
                });
                // Robot filter: the matches of one robot, or of two against each other. Kept in ?robot= and &against=, so a
                // filtered list can be linked.
                const pick = document.getElementById("robot"), against = document.getElementById("against"), kind = document.getElementById("kind");
                if (pick) {
                  const rows = [...document.querySelectorAll("tbody tr[data-href]")];
                  const shown = document.getElementById("shown");
                  // The other robot in this match, or null when r is not in it. A robot that met itself is its own opponent.
                  const opponent = (tr, r) => tr.dataset.home.toLowerCase() === r ? tr.dataset.away
                                            : tr.dataset.away.toLowerCase() === r ? tr.dataset.home : null;
                  const choose = (select, name) => {
                    const o = [...select.options].find(o => o.value.toLowerCase() === (name || "").toLowerCase());
                    select.value = o ? o.value : "";
                  };
                  // Only the robots the first one has met, with the number of matches.
                  const fillAgainst = name => {
                    const r = pick.value.toLowerCase(), met = new Map();
                    for (const tr of r ? rows : []) {
                      const other = opponent(tr, r);
                      if (!other) continue;
                      const m = met.get(other.toLowerCase()) || { name: other, n: 0 };
                      m.n++;
                      met.set(other.toLowerCase(), m);
                    }
                    against.length = 1;
                    for (const m of [...met.values()].sort((a, b) => a.name.localeCompare(b.name)))
                      against.add(new Option(`${m.name} (${m.n})`, m.name));
                    against.disabled = !r;
                    choose(against, name);
                  };
                  // The chosen robot's results in the matches shown, seen from its side. A match against itself, or one without
                  // IMPs (a single table), has no winner and is left out of everything but the number of matches and boards.
                  const stats = document.getElementById("stats");
                  const showStats = (r, on) => {
                    stats.replaceChildren();
                    stats.hidden = !r || !on.length;
                    if (stats.hidden) return;
                    let all = 0, boards = 0, won = 0, drawn = 0, lost = 0, own = 0, other = 0;
                    for (const tr of on) {
                      const d = tr.dataset, home = d.home.toLowerCase() === r;
                      all += +d.boards;
                      if (d.homeImps === undefined || d.home.toLowerCase() === d.away.toLowerCase()) continue;
                      const a = +(home ? d.homeImps : d.awayImps), b = +(home ? d.awayImps : d.homeImps);
                      boards += +d.boards; own += a; other += b;
                      if (a > b) won++; else if (a < b) lost++; else drawn++;
                    }
                    const add = (value, label) => {
                      const div = document.createElement("div"), b = document.createElement("b");
                      b.textContent = value;
                      div.append(b, label);
                      stats.append(div);
                    };
                    const signed = (x, digits) => {
                      const t = Math.abs(x).toFixed(digits);
                      return (+t === 0 ? "" : x > 0 ? "+" : "\u2212") + t;
                    };
                    const plain = x => String(Math.round(x * 100) / 100);
                    const counted = won + drawn + lost;
                    add(on.length, "Matches");
                    add(all, "Boards");
                    if (!counted) return;
                    add(`${won} \u2013 ${drawn} \u2013 ${lost}`, "Won \u2013 drawn \u2013 lost");
                    add(`${plain(own)} \u2013 ${plain(other)}`, "IMPs for \u2013 against");
                    if (boards) add(signed((own - other) / boards, 2), "Average IMPs per board");
                    add(signed((own - other) / counted, 1), "Average IMPs per match");
                    if (counted < on.length) {
                      const note = document.createElement("div"), n = on.length - counted;
                      note.className = "note";
                      note.textContent = `${n} ${n === 1 ? "match" : "matches"} against itself or without IMPs not counted in the results.`;
                      stats.append(note);
                    }
                  };
                  const apply = () => {
                    const r = pick.value.toLowerCase(), v = against.value.toLowerCase(), k = kind.value;
                    const list = [];
                    for (const tr of rows) {
                      const other = r ? opponent(tr, r) : "";
                      const on = (!r || (other !== null && (!v || other.toLowerCase() === v))) && (!k || tr.dataset.kind === k);
                      tr.hidden = !on;
                      if (on) list.push(tr);
                    }
                    const n = list.length;
                    showStats(r, list);
                    shown.textContent = n + (n === 1 ? " match" : " matches");
                    const u = new URL(location.href);
                    for (const [key, select] of [["robot", pick], ["against", against], ["kind", kind]])
                      if (select.value) u.searchParams.set(key, select.value); else u.searchParams.delete(key);
                    history.replaceState(null, "", u);
                  };
                  const want = new URLSearchParams(location.search);
                  choose(pick, want.get("robot"));
                  fillAgainst(want.get("against"));
                  choose(kind, want.get("kind"));
                  kind.addEventListener("change", apply);
                  pick.addEventListener("change", () => { fillAgainst(against.value); apply(); });
                  against.addEventListener("change", apply);
                  apply();
                }
                </script></body></html>
                """);
            return sb.ToString();

            static string Robot(PastMatch p, string team) => p.Recorded == true ? "" : Html(RobotName(team));
            static string Imps(PastMatch p) => p.Duplicate ? $" data-home-imps=\"{ImpText(p.HomeImps)}\" data-away-imps=\"{ImpText(p.AwayImps)}\"" : "";
        }

        private static readonly System.Text.RegularExpressions.Regex SelfMatchSide =
            new(@"\s*\((home|away)\)\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>A team name as the robot filter lists it: a self-match's "RoboBridge (home)" is RoboBridge.</summary>
        private static string RobotName(string team) => SelfMatchSide.Replace(team ?? "", "").Trim();

        private static async Task WriteAsync(HttpListenerResponse response, string contentType, byte[] body, bool cache = false)
        {
            response.ContentType = contentType;
            if (!cache) response.Headers["Cache-Control"] = "no-store";
            response.ContentLength64 = body.Length;
            await response.OutputStream.WriteAsync(body).ConfigureAwait(false);
            response.Close();
        }

        private sealed class Viewer
        {
            /// <summary>The browser tab, as the page names it (a random id): the same one after F5. A stream without one counts by itself.</summary>
            public required string Tab { get; init; }
            public Channel<bool> Signal { get; } = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            });
            /// <summary>The match it chose (<c>?match=</c>); null = the page's own.</summary>
            public string? Match { get; init; }
            /// <summary>The match it was last sent, and how much of it: another one is sent whole.</summary>
            public Screen? Seen { get; set; }
            public int SeenVersion { get; set; } = -1;
        }

        private async Task StreamAsync(HttpListenerResponse response, string? tab, string? match)
        {
            var viewer = new Viewer { Tab = tab is { Length: > 0 and <= 64 } ? tab : Guid.NewGuid().ToString("N"), Match = match };
            lock (_gate)
            {
                if (_viewers.Count >= _options.MaxViewers)
                {
                    response.StatusCode = 503;
                    response.Close();
                    return;
                }
                _viewers.Add(viewer);
                viewer.Signal.Writer.TryWrite(true);
            }

            response.ContentType = "text/event-stream";
            response.Headers["Cache-Control"] = "no-store";
            // nginx (the NAS's reverse proxy) buffers responses by default, which would hold every
            // state back until the buffer fills: this header switches that off for this response.
            response.Headers["X-Accel-Buffering"] = "no";
            response.SendChunked = true;
            try
            {
                var output = response.OutputStream;
                // The count first, so the page shows it at once rather than 15 s later.
                await output.WriteAsync(ViewerCountFrame(), _stop.Token).ConfigureAwait(false);
                while (!_stop.IsCancellationRequested)
                {
                    byte[] frame;
                    using (var tick = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                    {
                        // Something every 15 s: the proxy's idle timeout (60 s) never fires, and a
                        // dead connection is found and dropped. It is the viewer count rather than a
                        // comment, so the count rides on traffic we send anyway -- putting it in the
                        // shared state frames would rebuild them and wake every viewer on each join.
                        tick.CancelAfter(TimeSpan.FromSeconds(15));
                        try
                        {
                            await viewer.Signal.Reader.ReadAsync(tick.Token).ConfigureAwait(false);
                            lock (_gate) frame = FrameFor(viewer);
                        }
                        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
                        {
                            frame = ViewerCountFrame();
                        }
                    }
                    await output.WriteAsync(frame, _stop.Token).ConfigureAwait(false);
                    await output.FlushAsync(_stop.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                lock (_gate) _viewers.Remove(viewer);
                try { response.Abort(); } catch { }
            }
        }

        /// <summary>
        /// How many browser tabs are watching; call it under the lock. Not the number of streams: one that was closed is only
        /// noticed when a write to it fails, up to 30 s later, so every F5 would count its tab once more until then.
        /// </summary>
        private int ViewerCount() => _viewers.Select(v => v.Tab).Distinct(StringComparer.Ordinal).Count();

        /// <summary>A named SSE event carrying the number of tabs watching -- tabs, not people.</summary>
        private byte[] ViewerCountFrame()
        {
            int count;
            lock (_gate) count = ViewerCount();
            return Encoding.UTF8.GetBytes($"event: viewers\ndata: {count}\n\n");
        }

        public void Dispose()
        {
            _tick.Dispose();
            lock (_gate) if (_dirty) Save();
            _stop.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { }
            Log("Stopped");
        }
    }
}
