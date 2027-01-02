using System.Text.Json;
using System.Text.Json.Nodes;
using SeatApi;

namespace Abra.MatchControl
{
    /// <summary>One engine a match can be started with: a line of engines.json.</summary>
    public sealed class EngineDef
    {
        public string Name { get; init; } = "";
        /// <summary>
        /// How SeatMatch seats it (<c>--*-kind</c>). No default: it used to be <c>ben</c>, so a line without one
        /// was seated as BEN, and read as BEN-21GF when it had no <c>system</c> either. A missing kind is an error.
        /// <c>ben</c> is BEN's own gameapi; every other Seat Robot API server is <c>seatapi</c>, with a <c>system</c>.
        /// </summary>
        public string Kind { get; init; } = "";
        public string? System { get; init; }
        private string _url = "";
        public string Url { get => _url; init => _url = value; }
        public string? ClosedUrl { get; init; }
        /// <summary>
        /// A second server for the same engine, played only by a match started with "Use backup servers"
        /// (<see cref="MatchJob.UseBackup"/>), and probed on the page's engine list so it can be checked. Null = none.
        /// BBAZBridge: every match plays the author's image in our compose stack (container bba-zbridge, 2026-12-03);
        /// the author's own server, zbridge.club, is the backup.
        /// </summary>
        public string? BackupUrl { get; init; }

        /// <summary>
        /// This engine as a match plays it: a copy at <see cref="BackupUrl"/> when the match uses the backups
        /// (<c>engine.For(job)</c>, MatchRunner.cs). It takes the flag, not the MatchJob, so this file compiles
        /// on its own: Brill.RobotProbe links it to ask a robot what Match Control sends it (--opponents).
        /// </summary>
        public EngineDef For(bool useBackup)
        {
            if (!useBackup || string.IsNullOrWhiteSpace(BackupUrl)) return this;
            var copy = (EngineDef)MemberwiseClone();
            copy._url = BackupUrl;
            return copy;
        }

        /// <summary>
        /// The cards this engine can be entered with, the default first (engines.json <c>"cards"</c>): for a server
        /// whose <c>GET /</c> lists none or lists more than it should be entered with. Null = learned from its
        /// <c>GET /</c> <c>playsSystems</c> (EngineCards.cs).
        /// </summary>
        public string[]? Cards { get; init; }
        /// <summary>
        /// The card it plays when none is chosen, if that is not the default its <c>GET /</c> states; null = as it states. For two
        /// entries on one server that play different systems.
        /// </summary>
        public string? Plays { get => _plays; init => _plays = value; }
        /// <summary>
        /// The card its opponents are told when it plays its default, if that describes it better than the name its server gives
        /// (a robot whose server says only 21GF, but which has a convention card of its own). Null = the card it plays.
        /// </summary>
        public string? ToldAs { get => _toldAs; init => _toldAs = value; }
        private string? _plays, _toldAs;
        public string? TokenEnv { get; init; }
        public string? Note { get; init; }
        /// <summary>Offered to visitors on the live page's request form (default yes). False for a robot only you should start.</summary>
        public bool Requestable { get; init; } = true;
        /// <summary>
        /// How many matches may use this engine at once; 0 = no limit. Absent: 1 for a container PAIR (a
        /// closedUrl: one robot per room, which can sit at one table), unlimited for a server that answers
        /// both rooms itself (Brill.Service, BEN, Pidgin, Creole, the authors' own servers).
        /// </summary>
        public int? MaxMatches { get => _maxMatches; init => _maxMatches = value; }
        private int? _maxMatches;
        internal void EditMaxMatches(int max) => _maxMatches = max;

        /// <summary>
        /// Extra request parameters sent on every call to this engine (SeatMatch <c>--*-param key=value</c>),
        /// after the ones ABRA adds. For a robot that wants to be asked in words of its own, and to let two entries share one server and differ in a
        /// play setting alone -- an A/B of a <c>/play</c> query option (e.g. <c>weightedAvgTricks</c>).
        /// </summary>
        public Dictionary<string, string>? Params { get => _params; init => _params = value; }
        private Dictionary<string, string>? _params;
        internal void EditCards(RobotCards cards) => (_plays, _toldAs, _params) = (cards.Plays, cards.ToldAs, cards.Params is { Count: > 0 } p ? p : null);

        /// <summary>
        /// Send this engine the opponents' explanations without the alert marker (SeatMatch
        /// <c>--*-withhold-alerts</c>). For a server that breaks on an alerted <c>meanings</c> entry:
        /// RoboBridge (build of 2026-11-25) throws IndexOutOfRangeException in its rule parser on
        /// WBridge5's "* 6-12 total points, ..." and voided board 1 of RoboBridge v WBridge5.
        /// </summary>
        public bool WithholdAlerts { get; init; }

        /// <summary>
        /// Check that the server is up before a match is started with it (<see cref="EngineHealth"/>; default yes).
        /// False for a server that answers <c>GET</c> with a 502/503/504 even when it plays.
        /// </summary>
        public bool HealthCheck { get; init; } = true;

        /// <summary><see cref="MaxMatches"/> with its default applied.</summary>
        public int MatchLimit => MaxMatches ?? (string.IsNullOrEmpty(ClosedUrl) ? 0 : 1);

        /// <summary>
        /// How much of the match PC one seat of this engine uses while it plays, in cores (engines.json
        /// <c>"load"</c>): a match counts its two engines' loads, and the parallel pool starts a match only
        /// while the running matches stay within MAX_PARALLEL_LOAD (<see cref="MatchRunner.FitsLoad"/>).
        /// Absent: <see cref="DefaultHostedLoad"/> for an engine that runs here, 0 for an author's own server.
        /// </summary>
        public double? Load { get; init; }

        /// <summary>The load of an engine hosted here with no <c>"load"</c> of its own.</summary>
        public const double DefaultHostedLoad = 2;

        /// <summary><see cref="Load"/> with its default applied.</summary>
        public double CpuLoad => Load ?? (IsHostedHere ? DefaultHostedLoad : 0);

        /// <summary>
        /// Who runs this engine, and where to mail them: when a match requested from the live page ends,
        /// each engine's owner gets the PBN and the logs Match Control has for that engine (RequestMail.cs).
        /// Several addresses may be given, separated by commas. Null = nobody is mailed.
        /// </summary>
        public string? Owner { get => _owner; init => _owner = value; }
        public string? OwnerEmail { get => _ownerEmail; init => _ownerEmail = value; }
        private string? _owner, _ownerEmail;
        internal void EditOwner(RobotOwner owner) => (_owner, _ownerEmail) = (owner.Name.Length == 0 ? null : owner.Name, owner.Email.Length == 0 ? null : owner.Email);

        /// <summary>
        /// When the engine may play, in the arena's time zone (<see cref="EngineHours"/>): "06:00-12:00". Outside them a
        /// match with it waits in the queue, and a running one pauses after the board in play until they open.
        /// Null = always.
        /// </summary>
        public string? Hours { get => _hoursText; set { _hoursText = value; _hoursParsed = false; } }
        private string? _hoursText;

        /// <summary>The engines.json line's own <see cref="Hours"/> when the Engines page has replaced them (<see cref="EngineEdits"/>); null when not edited.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string? FileHours { get; private set; }

        /// <summary>Whether <see cref="Hours"/> were set on the Engines page rather than in engines.json.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool HoursEdited { get; private set; }

        internal void EditHours(string hours)
        {
            FileHours = Hours;
            HoursEdited = true;
            Hours = hours.Length == 0 ? null : hours;
        }

        private EngineHours? _hours;
        private bool _hoursParsed;

        /// <summary><see cref="Hours"/> parsed (checked when the catalog loads); null = always open.</summary>
        public EngineHours? OpeningHours
        {
            get
            {
                if (!_hoursParsed) { _hours = EngineHours.Parse(Hours); _hoursParsed = true; }
                return _hours;
            }
        }

        public bool IsOpen(DateTime utc) => OpeningHours?.IsOpen(utc) ?? true;

        /// <summary><c>"hours": "closed"</c>: listed, but never plays (a match with it is refused).</summary>
        public bool Closed => OpeningHours?.Never == true;

        /// <summary>Offered on the live page's request form and to teams tournaments: requestable and not closed.</summary>
        public bool OfferedToVisitors => Requestable && !Closed;

        /// <summary>
        /// The Linux container of our compose stack this engine runs in (BEN <c>ben</c>, Pidgin <c>pidgin</c>, ...).
        /// Its log for the time a match ran is what the engine's owner gets as its logs (DockerLogs.cs). Null = none.
        /// </summary>
        public string? Container { get; init; }

        /// <summary>
        /// Folders, as Match Control sees them, where this engine writes its own daily <c>Trace-&lt;UTC date&gt;.txt</c>
        /// (TraceLogs.cs): for a robot in a Windows container on the match PC, whose log the Docker socket cannot
        /// give -- RoboBridge's pair, <c>/robotlogs/RoboBridge/rr-rb-open</c> and <c>.../rr-rb-closed</c>. The
        /// lines from the match's span go to the engine's owner as its logs. Null = none.
        /// </summary>
        public string[]? LogDirs { get; init; }

        /// <summary>
        /// Runs on our own site: a container of the compose stack (a URL host with no dot -- <c>brill-service</c>,
        /// <c>ben</c>, <c>pidgin</c>) or a computer on the local network. Not an author's own server (Rusty, Meadowlark, DownTwo) or
        /// BBO's. Only such an engine's logs are ever mailed to its owner (RequestMail.cs).
        /// </summary>
        public bool IsHostedHere
            => Uri.TryCreate(Url, UriKind.Absolute, out var u)
               && (!u.Host.Contains('.') || u.Host == "host.docker.internal" || u.IsLoopback || IsPrivate(u.Host));

        /// <summary>An IPv4 address of a private network (10/8, 172.16/12, 192.168/16).</summary>
        internal static bool IsPrivate(string host)
            => global::System.Net.IPAddress.TryParse(host, out var ip) && ip.GetAddressBytes() is { Length: 4 } b
               && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168));
    }

    /// <summary>
    /// engines.json: <c>&lt;data&gt;/engines.json</c> when there is one, else the copy beside the program.
    /// Read on every request, so an edit takes effect without a restart.
    /// </summary>
    public static class EngineCatalog
    {
        private static readonly string[] Kinds = { "brill", "lia", "ben", "bboben", "bridgebaron", "robo", "seatapi" };

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        public static string PathFor(string dataDir)
        {
            string over = Path.Combine(dataDir, "engines.json");
            return File.Exists(over) ? over : Path.Combine(AppContext.BaseDirectory, "engines.json");
        }

        /// <summary>
        /// The catalog, or an exception naming the file and what is wrong with it. With the Engines page's edits
        /// applied (<see cref="EngineEdits"/>: added robots, deleted engines left out, hours replaced); without the last two when
        /// <paramref name="withEdits"/> is false.
        /// </summary>
        public static List<EngineDef> Load(string dataDir, bool withEdits = true)
        {
            string path = PathFor(dataDir);
            List<EngineDef> list;
            try { list = JsonSerializer.Deserialize<List<EngineDef>>(File.ReadAllText(path), Options) ?? new(); }
            catch (JsonException ex) { throw new InvalidOperationException($"{path}: {ex.Message}"); }
            var edits = EngineEdits.Load(dataDir);
            // engines.json wins when a robot added on the page is later written there too.
            list.AddRange(edits.Added.Where(a => !list.Any(e => a.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase))).Select(a => a.ToEngine()).ToList());
            if (withEdits)
            {
                list.RemoveAll(e => edits.IsRemoved(e.Name));
                foreach (var e in list)
                {
                    if (edits.Hours.TryGetValue(e.Name, out var hours)) e.EditHours(hours);
                    if (edits.MatchesAtOnce.TryGetValue(e.Name, out int max)) e.EditMaxMatches(max);
                    if (edits.Owners.TryGetValue(e.Name, out var owner)) e.EditOwner(owner);
                    if (edits.Cards.TryGetValue(e.Name, out var cards)) e.EditCards(cards);
                }
                if (File.Exists(EngineEdits.PathFor(dataDir))) path += $" (with {EngineEdits.PathFor(dataDir)})";
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in list)
            {
                if (string.IsNullOrWhiteSpace(e.Name)) throw new InvalidOperationException($"{path}: an engine has no name.");
                if (!seen.Add(e.Name)) throw new InvalidOperationException($"{path}: '{e.Name}' is listed twice.");
                try { _ = e.OpeningHours; }
                catch (FormatException ex) { throw new InvalidOperationException($"{path}: '{e.Name}' has {ex.Message}."); }
                // A closed engine never plays, so it may be listed before it has a server (Jack).
                if (string.IsNullOrWhiteSpace(e.Url) && !e.Closed) throw new InvalidOperationException($"{path}: '{e.Name}' has no url.");
                if (string.IsNullOrWhiteSpace(e.Kind)) throw new InvalidOperationException($"{path}: '{e.Name}' has no kind (use {string.Join(", ", Kinds)}).");
                if (!Kinds.Contains(e.Kind)) throw new InvalidOperationException($"{path}: '{e.Name}' has kind '{e.Kind}' (use {string.Join(", ", Kinds)}).");
                // seatapi is any Seat Robot API server: no system to assume, so Brill would read its calls with Brill's.
                if (e.Kind == "seatapi" && string.IsNullOrWhiteSpace(e.System))
                    throw new InvalidOperationException($"{path}: '{e.Name}' has kind 'seatapi' and no system (the system Brill reads its calls with).");
                if (e.MaxMatches < 0) throw new InvalidOperationException($"{path}: '{e.Name}' has maxMatches {e.MaxMatches} (use 0 for no limit).");
                if (e.Load < 0) throw new InvalidOperationException($"{path}: '{e.Name}' has load {e.Load} (cores it uses here; 0 for a remote server).");
            }
            return list;
        }
    }

    /// <summary>The Abra.SeatMatch arguments for one team.</summary>
    public static class TeamArguments
    {
        /// <summary>
        /// <paramref name="card"/> / <paramref name="opponentCard"/>: the cards the two teams are entered with; null, or the engine's
        /// own default, = its default. <paramref name="reads"/>: what <paramref name="engine"/>'s GET / says it reads
        /// (EngineCards.ReadsOf); the opponents' card is told as <see cref="CardAlignment"/> finds it.
        /// </summary>
        public static List<string> For(string side, EngineDef engine, EngineDef opponent, string? card = null, string? opponentCard = null, EngineReads? reads = null)
        {
            reads ??= new EngineReads(null, false);
            string? chosen = Chosen(engine, card);
            string own = chosen ?? SharedNameOf(engine);
            string? theirChosen = Chosen(opponent, opponentCard);
            string theirs = theirChosen ?? SharedNameOf(opponent);
            var a = new List<string> { $"--{side}-kind", engine.Kind, $"--{side}-name", TeamName(side, engine, opponent, card, opponentCard), $"--{side}", engine.Url };
            // Brill reads the team with the card's system where it has one (SeatApiSystems), else the engine's own.
            if (ReadWith(engine, chosen) is { Length: > 0 } system) a.AddRange(new[] { $"--{side}-system", system });
            if (!string.IsNullOrEmpty(engine.ClosedUrl)) a.AddRange(new[] { $"--{side}-closed", engine.ClosedUrl });
            if (!string.IsNullOrEmpty(engine.TokenEnv)) a.AddRange(new[] { $"--{side}-token-env", engine.TokenEnv });
            if (engine.WithholdAlerts) a.Add($"--{side}-withhold-alerts");

            // SeatMatch itself tells a server the opponents' own card where it lists it; anything else is said here. A Brill-kind team
            // reads by --*-system, and theirSystem beside that is a 400.
            if (engine.Kind != "brill")
            {
                string? told = CardAlignment.For(engine, opponent, opponentCard, reads).Told;
                if (told != null && reads.ReadsSystems == null)
                {
                    // A server that lists nothing is told what was written for it, in its own words: "name", or "name / carding".
                    var words = told.Split(" / ", 2, StringSplitOptions.TrimEntries);
                    Param(a, side, "theirSystem", words[0]);
                    if (words.Length == 2) Param(a, side, "theirCarding", words[1]);
                }
                else if (told == null) a.Add($"--{side}-told-nothing");
                else if (!SeatApiCardNames.Same(told, theirs)) a.AddRange(new[] { $"--{side}-reads-system", told });
                // A Table Manager robot goes by the players' names unless it is told a card in this way.
                if (told != null && reads.Players) Param(a, side, "opponentCard", told);
                // Their leads and signals: by their own card where it is listed, else by the card they are read as.
                if (reads.Cardings is { } cardings
                    && CardAlignment.NamesOf(opponent, theirChosen).Append(told).Where(n => n != null).Select(n => CardAlignment.Listed(n!, cardings)).FirstOrDefault(n => n != null) is { } carding
                    && !SeatApiCardNames.Same(carding, theirs))
                    a.AddRange(new[] { $"--{side}-reads-carding", carding });
            }
            // The engine's own extra parameters, e.g. one side of a play-setting A/B.
            if (engine.Params != null)
                foreach (var kv in engine.Params)
                    Param(a, side, kv.Key, kv.Value);
            // Every match here is teams, so every engine is told IMPs. A name its own parameters already set is left to them.
            foreach (var name in ScoringNames(engine))
                if (engine.Params == null || !engine.Params.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)))
                    Param(a, side, name, Scoring);
            // What each team plays; SeatMatch sends a server ourSystem / theirSystem from these only where its GET / lists the name.
            a.AddRange(new[] { $"--{side}-shared-system", own, $"--{side}-shared-carding", own });
            // Chosen for this match, or set for this robot: the server's own preferred ourSystem / ourCarding must not replace it.
            if (chosen != null || !string.IsNullOrEmpty(engine.Plays)) a.Add($"--{side}-card-chosen");
            return a;
        }

        private static void Param(List<string> a, string side, string key, string value) => a.AddRange(new[] { $"--{side}-param", $"{key}={value}" });

        /// <summary>The scoring every Match Control match is played at: teams, so IMPs.</summary>
        public const string Scoring = "IMP";

        /// <summary>
        /// The parameter names an engine reads its scoring from. The Seat Robot API's is <c>matchtype</c>; a robot that wants another
        /// one as well gets it in its extra parameters.
        /// </summary>
        public static string[] ScoringNames(EngineDef engine) => engine.Kind switch
        {
            "brill" => new[] { "scoring" },
            "lia" => new[] { "scoring", "matchtype" },
            "ben" or "bboben" or "bridgebaron" => new[] { "tournament", "matchtype" },
            _ => new[] { "matchtype" },
        };

        /// <summary>
        /// The team's name in SeatMatch. A robot against itself keeps its plain name, as a Table Manager robot picks the opponents'
        /// card from the names -- but on a card of its choice that the other team does not play it is "X (card)": SeatMatch keys each
        /// team's session, notes and requests by its name, and both plain gave the PBN header one team's requests for both.
        /// </summary>
        public static string TeamName(string side, EngineDef engine, EngineDef opponent, string? card = null, string? opponentCard = null)
            => engine.Name == opponent.Name && Chosen(engine, card) is { } chosen
               && !string.Equals(chosen, Chosen(opponent, opponentCard), StringComparison.OrdinalIgnoreCase) ? $"{engine.Name} ({chosen})" : engine.Name;

        /// <summary>
        /// The card <paramref name="engine"/> plays when none is chosen: the one set for it, else the default its server states, else
        /// the system written when it was added. A Brill-kind engine is named by the card of the system engines.json gives it.
        /// </summary>
        public static string SharedNameOf(EngineDef engine)
            => engine.Kind == "brill" ? GivenCard(engine) : engine.Plays is { Length: > 0 } plays ? plays : AdvertisedDefault(engine) ?? GivenCard(engine);

        /// <summary>The card the list gives it (Plays, else System), whatever its server says.</summary>
        internal static string GivenCard(EngineDef engine)
        {
            string system = (engine.Plays is { Length: > 0 } plays ? plays : engine.System)?.Trim() ?? "";
            if (system.Length == 0) return engine.Kind == "brill" ? "Brill-21GF" : engine.Name;
            if (SeatApiCardNames.GenericSystems.Contains(system)) return system.ToUpperInvariant();
            // engines.json may name the Brill system that reads its calls (BBOGib, Shark): the card is that system's.
            return SeatApiSystems.SharedNameFor(system) ?? SeatApiCardNames.CardOrSelf(system);
        }

        /// <summary>
        /// The default card an engine's own <c>GET /</c> states (EngineCards: <c>defaults.ourSystem</c>), set at start-up; null when
        /// none is known.
        /// </summary>
        public static Func<EngineDef, string?> AdvertisedDefault { get; set; } = _ => null;

        /// <summary>The cards an engine's own <c>GET /</c> says are near to one of its cards (<c>"nearest"</c>); set at start-up.</summary>
        public static Func<EngineDef, string, IReadOnlyList<string>> StatedNearest { get; set; } = (_, _) => Array.Empty<string>();

        /// <summary>The card an engine is entered with when it is not its default (<see cref="SharedNameOf"/>); null otherwise.</summary>
        public static string? Chosen(EngineDef engine, string? card)
            => string.IsNullOrWhiteSpace(card) || SeatApiCardNames.Same(card.Trim(), SharedNameOf(engine)) ? null : card.Trim();

        /// <summary>
        /// The Systems/&lt;name&gt; Brill reads the team with: a chosen card's system where Brill has one
        /// (<c>SeatApiSystems.SystemFor</c>), else the engine's own (engines.json <c>system</c>).
        /// </summary>
        public static string? ReadWith(EngineDef engine, string? chosen)
            => chosen == null ? engine.System
             : SeatApiSystems.SystemFor(chosen) ?? (SeatApiCardNames.GenericByName(chosen) is { } general ? SeatApiSystems.SystemFor(general) : null) ?? engine.System;

        /// <summary>One line for the page and the run log: the card <paramref name="engine"/> plays.</summary>
        public static string Describe(EngineDef engine, string? card)
            => Chosen(engine, card) is { } chosen ? $"{engine.Name} plays {chosen} (chosen; its default is {SharedNameOf(engine)})" : $"{engine.Name} plays {SharedNameOf(engine)}";
    }
}
