using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Abra.LiveHost
{
    /// <summary>One visitor's request for a robot match.</summary>
    public sealed class MatchRequest
    {
        public string Id { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public string Home { get; set; } = "";
        public string Away { get; set; } = "";
        /// <summary>
        /// The card each robot is to play, one of its <see cref="MatchRequests.RequestableEngine.Cards"/>; null
        /// = its default. Shown on the public list.
        /// </summary>
        public string? HomeCard { get; set; }
        public string? AwayCard { get; set; }
        public int Boards { get; set; }
        /// <summary>The uploaded file's name (kept as requests/&lt;id&gt;.pbn); null = generated deals.</summary>
        public string? PbnName { get; set; }
        public string Name { get; set; } = "";
        /// <summary>How to reach the requester. Never shown on the public list.</summary>
        public string? Contact { get; set; }
        /// <summary>A note to the operator. Never shown on the public list.</summary>
        public string? Comment { get; set; }
        /// <summary>pending | accepted | rejected.</summary>
        public string Status { get; set; } = "pending";
        /// <summary>The operator's reason, shown publicly (a rejection's, typically).</summary>
        public string? Note { get; set; }
        /// <summary>Match Control's job id, once accepted.</summary>
        public string? JobId { get; set; }
        /// <summary>The job's state as Match Control last reported it (Queued, Running, Finished, ...).</summary>
        public string? MatchState { get; set; }
        /// <summary>A hash of the visitor's address: one open request per visitor.</summary>
        public string ClientKey { get; set; } = "";
        /// <summary>The visitor's address (behind the proxy: X-Real-IP), for the operator. Never shown on the public list.</summary>
        public string? ClientAddress { get; set; }
        /// <summary>
        /// The Bridge Challenge username the visitor came with (that site's links add ?user=), whatever they
        /// typed as their name. Unverified -- a hint for the operator. Never shown on the public list.
        /// </summary>
        public string? User { get; set; }
        /// <summary>
        /// A replay: the past match (its job id, <c>/past/&lt;id&gt;/</c>) whose boards and engines this request asks
        /// to play again. Its PBN is that match's, kept as for an upload. Null for an ordinary request.
        /// </summary>
        public string? ReplayOf { get; set; }
        /// <summary>
        /// The pace the visitor chose (ms between decisions on the live page), one of <see cref="MatchRequests.Paces"/>;
        /// null = Match Control's default. Accept plays it; the operator can still change it while the match plays.
        /// </summary>
        public int? Pace { get; set; }
        /// <summary>
        /// The BigDeal seed the visitor gave for generated boards: every match dealt from one seed plays the
        /// same boards. Null = new random boards. Shown on the public list.
        /// </summary>
        public string? Seed { get; set; }
        /// <summary>
        /// Whether the visitor wants the match on the live page. Null or true = streamed, as every request was before
        /// 2026-12-11, so it waits for the one streamed lane. False = played off the stream, beside whatever is on the
        /// page, so it skips that queue; it is filed in the past matches when it ends, and Match Control may still put
        /// it on the live page while that is idle. Accept can change it.
        /// </summary>
        public bool? Stream { get; set; }
    }

    /// <summary>A filed past match, as a replay request needs it: its teams and its PBN.</summary>
    public sealed record ReplaySource(string Id, string Home, string Away, string PbnName, string PbnText);

    /// <summary>
    /// The public side of match requests: a visitor of the live page asks for a match, the request is
    /// kept here (<c>requests.json</c>, an uploaded PBN as <c>requests/&lt;id&gt;.pbn</c>), and Match
    /// Control -- LAN-only, over the publish port -- lists them, fetches the boards and sets the
    /// status when the operator accepts or rejects one. Nothing is started from here: a request is a
    /// line on a list until someone at Match Control decides.
    /// </summary>
    public sealed class MatchRequests
    {
        public const int MaxBoards = 64;
        public const long MaxPbnBytes = 2 * 1024 * 1024;
        /// <summary>The paces the public form offers (request.html's Speed): anything else is refused.</summary>
        public static readonly int[] Paces = { 0, 100, 200, 800, 1500 };
        /// <summary>A guard against a flood: no more open requests than this, from everyone together.</summary>
        private const int MaxPending = 50;
        /// <summary>Decided requests kept (newest first); older ones and their files are dropped.</summary>
        private const int MaxKept = 200;

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
        };

        private readonly object _gate = new();
        private readonly string _file, _dir;
        private readonly Action<string> _log;
        private List<MatchRequest> _requests = new();
        private List<RequestableEngine> _engines = new();

        public sealed class RequestableEngine
        {
            public string Name { get; set; } = "";
            public string? Note { get; set; }
            /// <summary>False: listed on the form (greyed out) like in Match Control, but a request for it is refused.</summary>
            public bool Available { get; set; } = true;
            /// <summary>The cards it can be entered with, the default first, as Match Control learned them. Null
            /// from an older Match Control.</summary>
            public List<string>? Cards { get; set; }
            /// <summary>The card it plays when none is chosen.</summary>
            public string? DefaultCard { get; set; }
            /// <summary>
            /// How it reads each other offered robot on each of its cards (opponent -> card -> reading), from
            /// Match Control's card alignment. The form shows both directions of a pairing before it is sent.
            /// Null from an older Match Control.
            /// </summary>
            public Dictionary<string, Dictionary<string, CardRead>>? Reads { get; set; }
        }

        /// <summary>
        /// One reading: <c>quality</c> exact | nearest | generic | none | table | unchecked; <c>told</c> the card name it
        /// is told (for Brill, its model <c>Systems/X</c>); <c>robot</c> the robot its own table reads it as.
        /// </summary>
        public sealed class CardRead
        {
            public string Quality { get; set; } = "";
            public string? Told { get; set; }
            public string? Robot { get; set; }
        }

        public MatchRequests(string dataDir, Action<string> log)
        {
            _file = Path.Combine(dataDir, "requests.json");
            _dir = Path.Combine(dataDir, "requests");
            _log = log;
            try
            {
                if (File.Exists(_file)) _requests = JsonSerializer.Deserialize<List<MatchRequest>>(File.ReadAllText(_file), Json) ?? new();
                string engines = Path.Combine(dataDir, "request-engines.json");
                if (File.Exists(engines)) _engines = JsonSerializer.Deserialize<List<RequestableEngine>>(File.ReadAllText(engines), Json) ?? new();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { log($"Could not read the match requests: {ex.Message}"); }
        }

        private string EnginesFile => Path.Combine(Path.GetDirectoryName(_file)!, "request-engines.json");

        public string PbnPath(string id) => Path.Combine(_dir, id + ".pbn");

        // ------------------------------------------------------------------ Engines (from Match Control)

        /// <summary>The engines a visitor may pick, as Match Control last posted them. Returns false for a bad body.</summary>
        public bool SetEngines(string body)
        {
            List<RequestableEngine>? list;
            try { list = JsonSerializer.Deserialize<List<RequestableEngine>>(body, Json); }
            catch (JsonException) { return false; }
            if (list == null || list.Any(e => string.IsNullOrWhiteSpace(e.Name))) return false;
            lock (_gate)
            {
                string before = JsonSerializer.Serialize(_engines, Json), after = JsonSerializer.Serialize(list, Json);
                if (before == after) return true;
                _engines = list;
                try { WriteAtomic(EnginesFile, after); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"Could not save the requestable engines: {ex.Message}"); }
                _log($"Requestable engines: {string.Join(", ", list.Select(e => e.Name))}");
            }
            return true;
        }

        public string EnginesJson()
        {
            lock (_gate) return JsonSerializer.Serialize(_engines, Json);
        }

        // ------------------------------------------------------------------ Public

        public sealed class Submission
        {
            public string? Home { get; set; }
            public string? Away { get; set; }
            /// <summary>The card each robot is to play, from its list; blank = its default.</summary>
            public string? HomeCard { get; set; }
            public string? AwayCard { get; set; }
            public int Boards { get; set; }
            public string? Name { get; set; }
            public string? Contact { get; set; }
            public string? Comment { get; set; }
            public string? PbnName { get; set; }
            public string? Pbn { get; set; }
            /// <summary>A field no person sees or fills: anything in it is a bot.</summary>
            public string? Website { get; set; }
            /// <summary>The Bridge Challenge username, if the visitor came from there signed in.</summary>
            public string? User { get; set; }
            /// <summary>A past match's id: play it again (teams, boards and PBN come from the match, not from here).</summary>
            public string? ReplayOf { get; set; }
            /// <summary>The chosen pace in ms, one of <see cref="Paces"/>; null = the default.</summary>
            public int? Pace { get; set; }
            /// <summary>A seed for generated boards (ignored with a file or a replay); blank = new random boards.</summary>
            public string? Seed { get; set; }
            /// <summary>False = play it off the live page, without waiting for the stream; null or true = streamed.</summary>
            public bool? Stream { get; set; }
        }

        /// <summary>
        /// The card a visitor chose for a robot: one of the cards Match Control published for it, in that
        /// spelling. Blank, or the robot's default, = null (its default). A robot published with no cards (an
        /// older Match Control) takes no choice.
        /// </summary>
        private static (string? Card, string? Error) CardOf(RequestableEngine engine, string? asked)
        {
            string card = Clean(asked, 40);
            if (card.Length == 0) return (null, null);
            var listed = engine.Cards?.FirstOrDefault(c => c.Equals(card, StringComparison.OrdinalIgnoreCase));
            if (listed == null) return (null, $"{engine.Name} does not play {card}: pick one of its cards from the list.");
            return (listed.Equals(engine.DefaultCard, StringComparison.OrdinalIgnoreCase) ? null : listed, null);
        }

        /// <summary>
        /// The same rule as Match Control's BigDeal.CheckSeed (letters, digits, '-' and '_', 2-60), so a seed
        /// the form takes is one Match Control can deal from. Returns why not, or null.
        /// </summary>
        public static string? CheckSeed(string seed)
        {
            if (seed.Length < 2 || seed.Length > 60) return "A seed is 2-60 characters.";
            if (!seed.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_'))
                return "A seed holds only letters, digits, '-' and '_'.";
            return null;
        }

        /// <summary>
        /// A visitor's request. Returns (the request, null) or (null, why it was refused, as the visitor reads it).
        /// <paramref name="replay"/>: a replay of that past match -- its teams, every one of its boards and its PBN,
        /// whatever the submission says (our own file, so neither the 64-board nor the file-size limit applies).
        /// </summary>
        public (MatchRequest? Request, string? Error, int Status) Submit(Submission s, string clientAddress, ReplaySource? replay = null)
        {
            if (!string.IsNullOrEmpty(s.Website)) return (null, "Refused.", 400);
            string name = Clean(s.Name, 60);
            if (name.Length == 0) return (null, "Please give your name.", 400);
            string? contact = Clean(s.Contact, 120) is { Length: > 0 } c ? c : null;
            string? comment = Clean(s.Comment, 1000, multiline: true) is { Length: > 0 } m ? m : null;
            if (s.Pace is int p && !Paces.Contains(p)) return (null, "Pick a speed from the list.", 400);
            if (replay != null)
            {
                s.Home = replay.Home;
                s.Away = replay.Away;
                s.Pbn = replay.PbnText;
                s.PbnName = replay.PbnName;
                s.Boards = CountBoards(replay.PbnText);
                if (s.Boards == 0) return (null, "That match's file holds no boards, so it cannot be replayed.", 400);
            }
            else if (s.Boards < 1 || s.Boards > MaxBoards) return (null, $"Boards must be 1-{MaxBoards}.", 400);

            // A seed only means something for generated boards: a file or a replay brings its own.
            string? seed = replay == null && string.IsNullOrEmpty(s.Pbn) && (s.Seed ?? "").Trim() is { Length: > 0 } sd ? sd : null;
            if (seed != null && CheckSeed(seed) is { } badSeed) return (null, badSeed, 400);

            string? pbnName = null;
            if (replay != null) pbnName = SafePbnName(replay.PbnName);
            else if (!string.IsNullOrEmpty(s.Pbn))
            {
                if (Encoding.UTF8.GetByteCount(s.Pbn) > MaxPbnBytes) return (null, $"The file is larger than {MaxPbnBytes / (1024 * 1024)} MB.", 400);
                int boards = CountBoards(s.Pbn);
                if (boards == 0) return (null, "That file holds no boards with a [Deal] -- is it a PBN file?", 400);
                if (boards < s.Boards) return (null, $"The file holds {boards} board{(boards == 1 ? "" : "s")}; you asked for {s.Boards}.", 400);
                pbnName = SafePbnName(s.PbnName);
            }

            string key = ClientKey(clientAddress);
            lock (_gate)
            {
                var homeEngine = _engines.FirstOrDefault(e => e.Available && e.Name.Equals(s.Home, StringComparison.OrdinalIgnoreCase));
                var awayEngine = _engines.FirstOrDefault(e => e.Available && e.Name.Equals(s.Away, StringComparison.OrdinalIgnoreCase));
                string? home = homeEngine?.Name, away = awayEngine?.Name;
                if (home == null || away == null)
                    return replay == null ? (null, "Pick two robots from the list.", 400)
                        : (null, $"{(home == null ? replay.Home : replay.Away)} cannot be requested right now, so this match cannot be replayed.", 400);
                var (homeCard, homeCardError) = CardOf(homeEngine!, s.HomeCard);
                var (awayCard, awayCardError) = CardOf(awayEngine!, s.AwayCard);
                if ((homeCardError ?? awayCardError) is { } badCard) return (null, badCard, 400);
                // home == away is allowed: a robot against itself tests that it plays deterministically.
                if (_requests.Any(r => r.Status == "pending" && r.ClientKey == key))
                    return (null, "You already have a request waiting. It has to be accepted or declined before you can ask for another.", 409);
                if (_requests.Count(r => r.Status == "pending") >= MaxPending)
                    return (null, "The request list is full right now. Please try again later.", 503);

                var request = new MatchRequest
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    CreatedUtc = DateTime.UtcNow,
                    UpdatedUtc = DateTime.UtcNow,
                    Home = home,
                    Away = away,
                    HomeCard = homeCard,
                    AwayCard = awayCard,
                    Boards = s.Boards,
                    PbnName = pbnName,
                    Name = name,
                    Contact = contact,
                    Comment = comment,
                    ClientKey = key,
                    ClientAddress = Clean(clientAddress, 64) is { Length: > 0 } a ? a : null,
                    User = Clean(s.User, 60) is { Length: > 0 } u ? u : null,
                    ReplayOf = replay?.Id,
                    Pace = s.Pace,
                    Seed = seed,
                    Stream = s.Stream == false ? false : null,
                };
                if (pbnName != null)
                {
                    Directory.CreateDirectory(_dir);
                    WriteAtomic(PbnPath(request.Id), s.Pbn!);
                }
                _requests.Insert(0, request);
                Trim();
                Save();
                _log($"Match request {request.Id}: {home}{(homeCard != null ? $" ({homeCard})" : "")} v {away}{(awayCard != null ? $" ({awayCard})" : "")}, {s.Boards} boards{(replay != null ? " (replay of " + replay.Id + ")" : pbnName != null ? " from " + pbnName : seed != null ? " seed " + seed : "")}, by {name}{(request.User != null && request.User != name ? $" (user {request.User})" : "")}{(request.Stream == false ? ", off the live page" : "")}");
                return (request, null, 200);
            }
        }

        /// <summary>
        /// The list as a visitor sees it: no contact, no comment, no client key, address or user. <paramref name="isPast"/>
        /// says whether a job id is filed in the past matches: such a request carries it as <c>pastId</c>, which the
        /// page links as <c>past/&lt;id&gt;/</c>.
        /// </summary>
        public string PublicJson(Func<string, bool> isPast)
        {
            lock (_gate)
                return JsonSerializer.Serialize(_requests.Take(50).Select(r => new
                {
                    r.Id, r.CreatedUtc, r.Home, r.Away, r.HomeCard, r.AwayCard, r.Boards, r.PbnName, r.Name, r.Status, r.Note, r.MatchState, r.ReplayOf, r.Seed,
                    Stream = r.Stream != false,
                    PastId = r.JobId != null && isPast(r.JobId) ? r.JobId : null,
                }), Json);
        }

        // ------------------------------------------------------------------ Match Control (publish port)

        /// <summary>Everything, contact, comment, address and user included -- for the publish port only.</summary>
        public string FullJson()
        {
            lock (_gate)
                return JsonSerializer.Serialize(_requests.Select(r => new
                {
                    r.Id, r.CreatedUtc, r.UpdatedUtc, r.Home, r.Away, r.HomeCard, r.AwayCard, r.Boards, r.PbnName, r.Name, r.Contact, r.Comment,
                    r.Status, r.Note, r.JobId, r.MatchState, r.ClientAddress, r.User, r.ReplayOf, r.Pace, r.Seed,
                    Stream = r.Stream != false,
                }), Json);
        }

        public sealed class Update
        {
            public string? Status { get; set; }
            public string? Note { get; set; }
            public string? JobId { get; set; }
            public string? MatchState { get; set; }
            /// <summary>The count Match Control will play, when the operator changed it on accepting.</summary>
            public int? Boards { get; set; }
            /// <summary>Whether the accepted match is streamed, when the operator decided on accepting; null = unchanged.</summary>
            public bool? Stream { get; set; }
        }

        /// <summary>Match Control's decision, or a later state of the accepted match. Returns an HTTP status.</summary>
        public int Apply(string id, string body)
        {
            Update? u;
            try { u = JsonSerializer.Deserialize<Update>(body, Json); }
            catch (JsonException) { return 400; }
            if (u == null) return 400;
            if (u.Status != null && u.Status is not ("pending" or "accepted" or "rejected")) return 400;
            lock (_gate)
            {
                var r = _requests.FirstOrDefault(x => x.Id == id);
                if (r == null) return 404;
                if (u.Status != null && u.Status != r.Status)
                {
                    _log($"Match request {id} ({r.Home} v {r.Away}, {r.Name}): {r.Status} -> {u.Status}{(string.IsNullOrEmpty(u.Note) ? "" : ": " + u.Note)}");
                    r.Status = u.Status;
                }
                if (u.Note != null) r.Note = Clean(u.Note, 300) is { Length: > 0 } n ? n : null;
                if (u.JobId != null) r.JobId = u.JobId;
                if (u.MatchState != null) r.MatchState = u.MatchState;
                if (u.Boards is >= 1 and <= 2000) r.Boards = u.Boards.Value;
                if (u.Stream is bool streamed) r.Stream = streamed ? null : false;
                r.UpdatedUtc = DateTime.UtcNow;
                Save();
                return 204;
            }
        }

        // ------------------------------------------------------------------ Helpers

        /// <summary>Distinct boards that carry a deal: what SeatMatch will be able to play.</summary>
        internal static int CountBoards(string pbn)
        {
            int deals = 0;
            var boards = new HashSet<string>();
            foreach (var raw in pbn.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("[Board ", StringComparison.Ordinal)) boards.Add(line);
                else if (line.StartsWith("[Deal ", StringComparison.Ordinal)) deals++;
            }
            return Math.Min(boards.Count, deals);
        }

        private static string SafePbnName(string? name)
        {
            string n = Path.GetFileName(name ?? "");
            n = new string(n.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ').ToArray()).Trim();
            if (n.Length > 80) n = n[..80];
            if (!n.EndsWith(".pbn", StringComparison.OrdinalIgnoreCase)) n += ".pbn";
            return n == ".pbn" ? "boards.pbn" : n;
        }

        private static string Clean(string? text, int max, bool multiline = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var chars = text.Where(c => !char.IsControl(c) || (multiline && c == '\n')).ToArray();
            string s = new string(chars).Trim();
            return s.Length <= max ? s : s[..max].TrimEnd();
        }

        /// <summary>The visitor's address, hashed: the one-open-request key (the address itself is kept apart, for the operator).</summary>
        private static string ClientKey(string address)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("brill-live-request:" + address)))[..16];

        /// <summary>Under the gate. Keeps every open request and the newest decided ones.</summary>
        private void Trim()
        {
            var decided = _requests.Where(r => r.Status != "pending").Skip(MaxKept).ToList();
            foreach (var r in decided)
            {
                _requests.Remove(r);
                try { File.Delete(PbnPath(r.Id)); } catch { }
            }
        }

        /// <summary>Under the gate.</summary>
        private void Save()
        {
            try { WriteAtomic(_file, JsonSerializer.Serialize(_requests, Json)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"Could not save the match requests: {ex.Message}"); }
        }

        private static void WriteAtomic(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
        }
    }
}
