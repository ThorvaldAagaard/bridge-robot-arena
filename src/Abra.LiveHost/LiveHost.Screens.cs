using System.Text.Json;
using System.Text.Json.Nodes;

namespace Abra.LiveHost
{
    /// <summary>
    /// Several matches live at once on the one address. The page's own match (<see cref="_main"/>) is what a visitor sees who
    /// chose none, as when there is only one; beside it stand the matches Match Control names (<c>POST /publish-screens</c>),
    /// each at <c>/?match=&lt;id&gt;</c>. Every state carries its match id, so all are posted to the same <c>/publish</c>. A viewer is
    /// sent only the match it watches, and the list of the others (<c>host.screens</c>) for the page's tabs.
    /// </summary>
    public sealed partial class LiveHost
    {
        /// <summary>One match as last published, what was derived from it, and its frames.</summary>
        private sealed class Screen
        {
            public string? Raw;
            public string? Id;
            public JsonObject? Table;               // slimmed, without rows
            public JsonArray? Rows;                 // slimmed
            public string? RowsJson;
            // Each room's finished results not scored yet (room -> board -> result), for an older SeatMatch: KeepRoomResults.
            public readonly Dictionary<string, Dictionary<string, JsonNode>> RoomResults = new();
            public readonly Dictionary<string, string> Handviewers = new(StringComparer.OrdinalIgnoreCase);
            public string? PbnText, PbnName;
            public JsonObject? Analysis;
            public string? AnalysisPbn;
            public LiveMode Mode = LiveMode.Idle;
            public DateTime LastPostUtc = DateTime.MinValue;
            public DateTime? FinishedAtUtc;
            // Frames, rebuilt lazily after a change. "Complete" replaces the page's state; "table" merges.
            public int CompleteVersion;
            public byte[]? CompleteFrame, TableFrame;
        }

        /// <summary>At most this many beside the page's own match.</summary>
        internal const int MaxBeside = 7;
        /// <summary>A match beside that is over, or has gone silent, keeps its tab this long.</summary>
        private static readonly TimeSpan BesideKept = TimeSpan.FromMinutes(30);
        /// <summary>A state already on its way when its match left the page must not take the page from the match that is on it.</summary>
        private static readonly TimeSpan LateStates = TimeSpan.FromSeconds(15);

        private Screen _main = new();
        /// <summary>The matches beside it, by id, in the order they came.</summary>
        private readonly List<Screen> _beside = new();
        /// <summary>The ids Match Control shows beside the page's own match; kept in data/screens.json, or after a restart their
        /// states would be taken for new matches on the page.</summary>
        private List<string> _besideIds = new();
        private readonly Dictionary<string, DateTime> _left = new();
        private string ScreensFile => Path.Combine(_options.DataDir, "screens.json");

        // The page's own match, by the names the rest of this class uses.
        private string? _matchRaw { get => _main.Raw; set => _main.Raw = value; }
        private string? _matchId { get => _main.Id; set => _main.Id = value; }
        private JsonObject? _table => _main.Table;
        private JsonArray? _rows => _main.Rows;
        private string? _pbnText { get => _main.PbnText; set => _main.PbnText = value; }
        private JsonObject? _analysis { get => _main.Analysis; set => _main.Analysis = value; }
        private string? _analysisPbn { get => _main.AnalysisPbn; set => _main.AnalysisPbn = value; }
        private LiveMode _mode { get => _main.Mode; set => _main.Mode = value; }
        private DateTime _lastPostUtc { get => _main.LastPostUtc; set => _main.LastPostUtc = value; }
        private DateTime? _finishedAtUtc { get => _main.FinishedAtUtc; set => _main.FinishedAtUtc = value; }

        /// <summary>The match with this id where it is shown now, else null. Under the gate.</summary>
        private Screen? ScreenOf(string? id)
            => string.IsNullOrEmpty(id) ? null : id == _main.Id && _main.Table != null ? _main : _beside.FirstOrDefault(s => s.Id == id);

        /// <summary>Under the gate.</summary>
        private void ReadScreens()
        {
            try
            {
                if (File.Exists(ScreensFile))
                    _besideIds = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ScreensFile)) ?? new();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log($"Could not read which matches are shown beside: {ex.Message}"); }
        }

        /// <summary>
        /// Match Control says which matches are live: <paramref name="main"/> on the page itself, <paramref name="beside"/> beside
        /// it. A match that moves from beside to the page takes its viewers along, and the match it follows, if over, keeps a tab
        /// for a while. A match no longer named loses its tab, unless it is over.
        /// </summary>
        public void SetScreens(string? main, IEnumerable<string> beside)
        {
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                var ids = beside.Where(id => PastId.IsMatch(id) && id != main).Distinct().Take(MaxBeside).ToList();
                bool changed = !ids.SequenceEqual(_besideIds);
                foreach (string gone in _besideIds.Where(id => id != main && !ids.Contains(id))) _left[gone] = now;
                foreach (string id in ids.Append(main ?? "")) _left.Remove(id);
                _besideIds = ids;
                if (changed)
                {
                    try { WriteAtomic(ScreensFile, JsonSerializer.Serialize(ids)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not save which matches are shown beside: {ex.Message}"); }
                }

                if (main != null && main != _main.Id && _beside.FirstOrDefault(s => s.Id == main) is { } next)
                {
                    var before = _main;
                    _beside.Remove(next);
                    if (before.Table != null && before.Mode != LiveMode.Idle && before.Id is { } old && (IsFinished(before.Table) || ids.Contains(old))) _beside.Add(before);
                    else NoteUnfinished(before);
                    ForgetUnfinished(main);
                    _main = next;
                    Log($"{Describe(next)} is the page's own match now");
                    SetAsideEventUnlessPlaying(next.Table!);
                    Save();
                    changed = true;
                }
                foreach (var s in _beside.Where(s => !ids.Contains(s.Id!) && !IsFinished(s.Table)).ToList())
                {
                    _beside.Remove(s);
                    NoteUnfinished(s);
                    changed = true;
                }
                if (changed) Invalidate(complete: true);
            }
        }

        /// <summary>
        /// The page's own match was taken off it and plays on elsewhere: the page is idle until the next match, and a state still
        /// on its way does not bring this one back. Nothing when the page has another match already, or this one is over.
        /// </summary>
        public void Leave(string id)
        {
            lock (_gate)
            {
                if (id != _main.Id || _main.Table == null || IsFinished(_main.Table)) return;
                _left[id] = DateTime.UtcNow;
                NoteUnfinished(_main);
                SetMode(LiveMode.Idle);
                Save();
            }
        }

        /// <summary>
        /// A state of a match that is shown beside the page's own. False: it is not one of those, and is the page's. Under the gate.
        /// </summary>
        private bool TakeBeside(string id, string body, JsonObject state)
        {
            if (id.Length == 0) return false;
            if (id == _main.Id) return _left.TryGetValue(id, out var gone) && DateTime.UtcNow - gone < LateStates;   // Leave
            var screen = _beside.FirstOrDefault(s => s.Id == id);
            if (screen == null)
            {
                if (_left.TryGetValue(id, out var left))
                {
                    if (DateTime.UtcNow - left < LateStates) return true;
                    _left.Remove(id);
                }
                if (!_besideIds.Contains(id)) return false;
                screen = new Screen { Id = id };
                _beside.Add(screen);
                ForgetUnfinished(id);
                Log($"Beside the page's match: {state["home"]} v {state["away"]}, {state["boardsTotal"]} boards");
            }
            screen.LastPostUtc = DateTime.UtcNow;
            screen.Raw = body;
            Slim(screen, state);
            bool finished = IsFinished(screen.Table);
            if (finished) screen.FinishedAtUtc ??= DateTime.UtcNow;
            SetBesideMode(screen, finished ? LiveMode.Finished : LiveMode.Live);
            Invalidate(screen, complete: false);
            if (finished) Archive(screen);
            return true;
        }

        /// <summary>A match beside starts, ends or goes silent: every page's tabs say so. Under the gate.</summary>
        private void SetBesideMode(Screen screen, LiveMode mode)
        {
            if (screen.Mode == mode) return;
            Log($"Beside: {screen.Mode} -> {mode}: {Describe(screen)}");
            screen.Mode = mode;
            Invalidate(complete: true);
        }

        /// <summary>The 5 s tick for the matches beside. Under the gate.</summary>
        private void TickBeside(DateTime now)
        {
            foreach (var s in _beside.ToList())
            {
                if (s.Mode == LiveMode.Live && now - s.LastPostUtc > TimeSpan.FromSeconds(_options.InterruptedSeconds)) SetBesideMode(s, LiveMode.Interrupted);
                if (s.Mode is LiveMode.Finished or LiveMode.Interrupted && now - (s.FinishedAtUtc ?? s.LastPostUtc) > BesideKept)
                {
                    _beside.Remove(s);
                    if (!IsFinished(s.Table)) NoteUnfinished(s);
                    Invalidate(complete: true);
                }
            }
            foreach (string id in _left.Where(l => now - l.Value > LateStates).Select(l => l.Key).ToList()) _left.Remove(id);
        }

        /// <summary>The live matches for the page's tabs, the page's own first; null with fewer than two. Under the gate.</summary>
        private JsonArray? ScreensPart()
        {
            var shown = new[] { _main }.Where(s => s.Table != null && s.Id is { Length: > 0 } && s.Mode != LiveMode.Idle).Concat(_beside).ToList();
            if (shown.Count < 2) return null;
            return new JsonArray(shown.Select(s => (JsonNode)new JsonObject
            {
                ["id"] = s.Id,
                ["home"] = s.Table!["home"]?.DeepClone(),
                ["away"] = s.Table!["away"]?.DeepClone(),
                ["mode"] = s.Mode.ToString().ToLowerInvariant(),
            }).ToArray());
        }

        private static string Query(string? id) => string.IsNullOrEmpty(id) ? "" : "?match=" + Uri.EscapeDataString(id);
    }
}
