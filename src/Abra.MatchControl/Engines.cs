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
        public string Reads { get; init; } = "none";

        /// <summary>
        /// The cards this engine can be entered with, the default first (engines.json <c>"cards"</c>): for a server
        /// whose <c>GET /</c> lists none or lists more than it should be entered with. Null = learned from its
        /// <c>GET /</c> <c>playsSystems</c> (EngineCards.cs).
        /// </summary>
        public string[]? Cards { get; init; }
        /// <summary>
        /// The robot the opponent tables read this engine as, when it plays another robot's system:
        /// BBA ZBridge is <c>"BBA"</c> (BBA's bidding on BBA's card, ZBridge's play), so every opponent
        /// reads it as it reads BBA, and its shared name is BBA's. Null = the engine's own name.
        /// </summary>
        public string? ReadAs { get; init; }
        /// <summary>The robot an added one was recognised as (<see cref="KnownRobots"/>), whatever it is called on the list; null = not recognised.</summary>
        [global::System.Text.Json.Serialization.JsonIgnore]
        public string? KnownAs { get; init; }
        /// <summary>The card a recognised robot plays by default, if its GET / lists it; null = the default GET / states.</summary>
        [global::System.Text.Json.Serialization.JsonIgnore]
        public string? KnownCard { get; init; }
        /// <summary>The card that describes a recognised robot best; null = the one it plays.</summary>
        [global::System.Text.Json.Serialization.JsonIgnore]
        public string? DescribedBy { get; init; }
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
        /// after the ones its <see cref="Reads"/> mode adds. Lets two entries share one server and differ in a
        /// play setting alone -- an A/B of a <c>/play</c> query option (e.g. <c>weightedAvgTricks</c>).
        /// </summary>
        public Dictionary<string, string>? Params { get; init; }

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
        private static readonly string[] ReadModes = { "none", "forced", "pidgin", "creole", "lia", "ben", "robobridge", "bba", "bbaseat" };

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
                if (!ReadModes.Contains(e.Reads)) throw new InvalidOperationException($"{path}: '{e.Name}' has reads '{e.Reads}' (use {string.Join(", ", ReadModes)}).");
                if (e.MaxMatches < 0) throw new InvalidOperationException($"{path}: '{e.Name}' has maxMatches {e.MaxMatches} (use 0 for no limit).");
                if (e.Load < 0) throw new InvalidOperationException($"{path}: '{e.Name}' has load {e.Load} (cores it uses here; 0 for a remote server).");
            }
            return list;
        }
    }

    /// <summary>
    /// The Abra.SeatMatch arguments for one team. Keep the tables in step with the script.
    /// </summary>
    public static class TeamArguments
    {
        /// <summary>
        /// <paramref name="card"/> / <paramref name="opponentCard"/>: the cards the two teams are entered with;
        /// null, or the engine's own default, = as before. <paramref name="reads"/>: what <paramref
        /// name="engine"/>'s GET / says it reads (EngineCards.ReadsOf). With it, the opponents' card is told as
        /// <see cref="CardAlignment"/> aligns it: for a chosen card always, for a default card where it beats
        /// the name SeatMatch would pick. Without it (Brill.RobotProbe), as before.
        /// </summary>
        public static List<string> For(string side, EngineDef engine, EngineDef opponent, string? card = null, string? opponentCard = null, EngineReads? reads = null)
        {
            string? chosen = Chosen(engine, card);
            string own = chosen ?? SharedNameOf(engine);
            string? theirChosen = Chosen(opponent, opponentCard);
            string theirCard = theirChosen ?? SharedNameOf(opponent);
            var reading = reads != null ? CardAlignment.For(engine, opponent, opponentCard, reads) : null;
            // The robot the robot-keyed tables read the opponents as: theirs, or for a chosen card the robot of the
            // nearest card any robot plays.
            string theirRobot = theirChosen == null ? Robot(opponent)
                : reading?.Robot ?? CardAlignment.RobotFor(theirCard).Robot ?? Robot(opponent);
            // The opponents' own default carding, where this engine lists it: they lead by it, not by the robot they are read as.
            string? theirCarding = theirChosen == null && reads is { Players: false, Cardings: { } readable } && engine.Kind != "brill"
                                   && OwnDefault(opponent, theirCard) is { } theirDefault ? SeatApiCardNames.Advertised(theirDefault, readable) : null;
            var a = new List<string> { $"--{side}-kind", engine.Kind, $"--{side}-name", TeamName(side, engine, opponent, card, opponentCard),$"--{side}", engine.Url };
            // Brill reads the team with the card's system where it has one (SeatApiSystems), else the engine's own.
            if (ReadWith(engine, chosen) is { Length: > 0 } system) a.AddRange(new[] { $"--{side}-system", system });
            if (!string.IsNullOrEmpty(engine.ClosedUrl)) a.AddRange(new[] { $"--{side}-closed", engine.ClosedUrl });
            if (!string.IsNullOrEmpty(engine.TokenEnv)) a.AddRange(new[] { $"--{side}-token-env", engine.TokenEnv });
            if (engine.WithholdAlerts) a.Add($"--{side}-withhold-alerts");
            switch (ReadsBy(engine, opponent, reads))
            {
                case "forced":
                    // Sent as they are, not checked against GET / (BBO's servers advertise nothing), so in the
                    // old names they were given -- 21GF-GIB, not GIB-BBO -- until they say they read the card names.
                    Param(a, side, "ourSystem", ForcedName(own));
                    Param(a, side, "theirSystem", ForcedName(theirCard));
                    Param(a, side, "ourCarding", ForcedName(own));
                    Param(a, side, "theirCarding", ForcedName(theirCard));
                    break;
                case "pidgin":
                    string read = PidginReadName(theirRobot);
                    Param(a, side, "theirSystem", read);
                    Param(a, side, "theirCarding", OpponentCards.PidginReadCarding(theirRobot));
                    break;
                case "lia":
                {
                    // Lia names its cards by PAIR. {our} / {their} are filled in per request from the seat being
                    // asked (SeatApiRobot), because the teams change sides between the rooms.
                    var theirs = LiaCard(theirRobot);
                    Param(a, side, "system_{our}", LiaOwnSystem);
                    Param(a, side, "carding_{our}", LiaOwnCarding);
                    Param(a, side, "system_{their}", theirs.System);
                    Param(a, side, "carding_{their}", theirs.Carding);
                    break;
                }
                case "ben":
                    // The opponent's card name, which BEN lists in readsSystems; nothing for an engine with no card.
                    // A chosen card: the nearest card BEN lists (CardAlignment), else its table for that card's robot.
                    // An older BEN lacks the newest cards and answers 400 to a name it does not list: it is told the nearest it lists, if any.
                    string? benName = theirChosen == null ? BenReadName(opponent) : reading?.Told ?? OpponentCards.BenReadName(theirRobot, theirRobot);
                    if (benName != null && reads?.ReadsSystems is { } benLists && CardAlignment.Listed(benName, benLists) == null)
                        benName = CardAlignment.Walk(theirCard, n => CardAlignment.Listed(n, benLists)).Found ?? benName;
                    if (benName is { } benCard)
                    {
                        Param(a, side, "theirSystem", benCard);
                        Param(a, side, "theirCarding", theirCarding ?? benCard);
                    }
                    break;
                case "robobridge":
                    // RoboBridge.Brill.Client is not behind Abra.TmSeatApi: it ignores the players' names and
                    // plays whatever ourSystem/theirSystem say. Without them it played its Brill card and read
                    // every opponent as Brill (the 2026-11-22 tournament). Get-RoboBridgeParams.
                    Param(a, side, "ourSystem", chosen ?? RoboBridgeOwnSystem);
                    if ((theirChosen == null ? RoboBridgeCard(opponent) : reading?.Told ?? RoboBridgeCard(theirRobot)) is { } roboCard)
                        Param(a, side, "theirSystem", roboCard);
                    break;
                case "bba":
                    // A BBA served by its author's partner (BBA ZBridge): it plays its own card, BBA-ZBridge
                    // (the author's file, which our BBA reads it with), and reads the opponent with the card
                    // our BBA reads them with (TmRobotSeating.BbaCard), by the card's name, which is what its
                    // readsSystems lists.
                    Param(a, side, "ourSystem", chosen ?? BbaZBridgeOwnSystem);
                    Param(a, side, "theirSystem", theirChosen == null ? BbaReadName(Robot(opponent)) : reading?.Told ?? BbaReadName(theirRobot));
                    break;
                case "bbaseat":
                    // BBA serving its own Seat API: it plays our BBA's round-robin card and reads the opponent
                    // with the card our BBA reads them with, by the card's file name in C:\bba (no BBA ZBridge
                    // alias).
                    Param(a, side, "ourSystem", chosen ?? BbaOwnSystem);
                    Param(a, side, "theirSystem", theirChosen == null ? BbaCardName(Robot(opponent)) : reading?.Told ?? BbaCardName(theirRobot));
                    break;
                case "creole":
                    // GIB 2/1 as BBO plays it (its gib_bbo, the daily's too), read through Creole.bbsa, a copy of
                    // GIB-BBO.bbsa: told "2/1" it played no card of ours (BEN-21GF probe score 37, 2026-12-06).
                    Param(a, side, "ourSystem", CreoleOwnSystem);
                    Param(a, side, "theirSystem", CreoleReadName(theirRobot));
                    Param(a, side, "ourCarding", "STANDARD");
                    // UDCA where the opponent's carding.json says low encourages.
                    Param(a, side, "theirCarding", OpponentCards.CreoleReadCarding(opponent.KnownAs ?? opponent.Name, theirRobot));
                    break;
                // A Brill-kind team (Brill, BrilliaNN) reads by --*-system; its reading's "Systems/<name>" only describes
                // that, and sent as theirSystem it is a 400 (BrilliaNN v WBridge5, 2026-12-12).
                case "none" when engine.Kind == "brill":
                    break;
                case "none" when reading?.Told is { } told && reads!.Players:
                    // Abra.TmSeatApi: the chosen card, as the nearest card it reads, wins over the players' names.
                    Param(a, side, "opponentCard", told);
                    break;
                case "none" when reading?.Told is { } told && reads!.ReadsSystems is { } list
                                 && !string.Equals(told, SeatApiCardNames.AdvertisedOrFamily(theirCard, list), StringComparison.OrdinalIgnoreCase):
                    // An author's server: SeatMatch would send the card as listed, else its generic system. The nearest
                    // card it lists is better (DownTwo-21GF to a server that lists GIB-BBO), so it is set by hand.
                    Param(a, side, "theirSystem", told);
                    if (reads.Cardings is { } cardings && CardAlignment.Listed(told, cardings) is { } carding) Param(a, side, "theirCarding", carding);
                    break;
            }
            // A team on its default card whose server states a default of its own that is not the shared name (MortyAI,
            // read as GIB: shared name GIB-BBO, which its GET / does not list, so SeatMatch sent it no ourSystem at all):
            // told that default as ourSystem, so every request says which card it plays. Only its own requests change;
            // the opponents are still told the shared name (--*-shared-system), which robots that do not know MortyAI read.
            // Never for a Brill-kind team: it is sent nsSystem/ewSystem (--*-system), and ourSystem beside them is a 400.
            if (chosen == null && OwnDefault(engine, own) is { } stated
                && !HasParam(a, "ourSystem") && engine.Params?.Keys.Any(k => k.Equals("ourSystem", StringComparison.OrdinalIgnoreCase)) != true)
            {
                Param(a, side, "ourSystem", stated);
                // And the carding of that card, where it lists it: CardBot on CardBot-RL was told to lead as BEN. Not a
                // parameter, which the server's own preferred carding could not replace.
                if (reads?.Cardings is { } cardings && SeatApiCardNames.Advertised(stated, cardings) is { } itsCarding)
                    a.AddRange(new[] { $"--{side}-own-carding", itsCarding });
            }
            if (theirCarding != null && !HasParam(a, "theirCarding")) a.AddRange(new[] { $"--{side}-reads-carding", theirCarding });
            // The engine's own extra parameters (engines.json "params"), e.g. one side of a play-setting A/B.
            if (engine.Params != null)
                foreach (var kv in engine.Params)
                    Param(a, side, kv.Key, kv.Value);
            // Every match here is teams, so every engine is told IMPs, under the name(s) it reads. A name
            // the engine's own params already set is left to them.
            foreach (var name in ScoringNames(engine))
                if (engine.Params == null || !engine.Params.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)))
                    Param(a, side, name, Scoring);
            // What each team plays in the Seat Robot API's shared names; SeatMatch sends a server
            // ourSystem/theirSystem from these only where its GET / advertises the name.
            a.AddRange(new[] { $"--{side}-shared-system", own, $"--{side}-shared-carding", own });
            // Chosen for this match: the server's own preferred ourSystem / ourCarding must not replace it.
            if (chosen != null) a.Add($"--{side}-card-chosen");
            return a;
        }

        /// <summary>
        /// The default card the engine's own GET / states, when that is not <paramref name="shared"/>, the name its opponents
        /// are told. Null for a Brill-kind team, which is told its system in its own way.
        /// </summary>
        private static string? OwnDefault(EngineDef engine, string shared)
            => engine.Kind != "brill" && AdvertisedDefault(engine) is { } stated && !SeatApiCardNames.Same(stated, shared) ? stated : null;

        private static void Param(List<string> a, string side, string key, string value) => a.AddRange(new[] { $"--{side}-param", $"{key}={value}" });

        /// <summary>Whether a <c>--*-param</c> named <paramref name="key"/> is already among <paramref name="a"/>.</summary>
        private static bool HasParam(List<string> a, string key)
            => a.Where((_, i) => i > 0 && a[i - 1].EndsWith("-param", StringComparison.Ordinal))
                .Any(p => p.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));

        /// <summary>The scoring every Match Control match is played at: teams, so IMPs.</summary>
        public const string Scoring = "IMP";

        /// <summary>
        /// The parameter names an engine reads its scoring from -- the dailies' table. The Seat Robot API's own
        /// name is <c>matchtype</c>; RoboBridge warns "MatchType or Event must be specified" on every request
        /// without it. Brill.Service reads all three names and has always been sent <c>scoring</c>; Lia reads
        /// <c>scoring</c>; the pinned BEN reads only <c>tournament</c>; which name BBO's two servers read is not
        /// confirmed, so they get both.
        /// </summary>
        public static string[] ScoringNames(EngineDef engine) => engine.Kind switch
        {
            "brill" => new[] { "scoring" },
            "lia" => new[] { "scoring", "matchtype" },
            "bboben" or "bridgebaron" => new[] { "tournament", "matchtype" },
            _ when engine.Reads == "ben" => new[] { "tournament" },
            // A robot added on the page has no kind: recognised, it is told under every name it may read.
            _ when engine.KnownAs is "BEN" or "BENCB" or "BBOBen" or "BridgeBaron" => new[] { "tournament", "matchtype" },
            _ when engine.KnownAs == "Lia" => new[] { "scoring", "matchtype" },
            _ => new[] { "matchtype" },
        };

        /// <summary>
        /// The team's name in SeatMatch. An engine against itself (a determinism test) plays as
        /// "X (home)" / "X (away)", so the scoresheet and timing table can tell the teams apart -- except
        /// a <c>reads: none</c> engine, which may be a Abra.TmSeatApi container that picks the opponent's
        /// card from the players' names: it keeps its plain name.
        /// </summary>
        /// <remarks>A team entered on a card of its choice that the other team does not play is "X (card)"
        /// instead of "X (side)", whatever its reads: the two teams then differ, and SeatMatch keys each team's
        /// session, notes and requests by its name. Both plain "MortyAINovel" (reads none, one on its default,
        /// one on MortyAI-Precision, 2026-12-11) gave the PBN header one team's requests for both, so it said
        /// ourSystem=MortyAI-Precision was sent to the team that was sent none. The team on the default card
        /// keeps the plain name (reads none) or "X (side)".</remarks>
        public static string TeamName(string side, EngineDef engine, EngineDef opponent, string? card = null, string? opponentCard = null)
        {
            if (engine.Name != opponent.Name) return engine.Name;
            string? chosen = Chosen(engine, card);
            if (chosen != null && !string.Equals(chosen, Chosen(opponent, opponentCard), StringComparison.OrdinalIgnoreCase))
                return $"{engine.Name} ({chosen})";
            return engine.Reads == "none" ? engine.Name : $"{engine.Name} ({side})";
        }

        /// <summary>
        /// The robot an engine IS, for the opponent-naming tables: its name, except that every Brill.Service
        /// (Brill-DDS3, Brill-BridgeSolver, ...) is Brill. Without this an A/B Brill read as an unknown robot:
        /// the tables' defaults (BEN 21GF, Creole 2/1, RoboBridge Ben21), and a shared name "BRILL-DDS3:OWN"
        /// nobody advertises, so the Abra.TmSeatApi containers -- which do not recognise the player name
        /// either -- kept the previous match's card.
        /// An engine that bids Brill's system without being a Brill.Service (engines.json "system": "Brill",
        /// BrilliaNN) is Brill too: BrilliaNN v WBridge5 (2026-11-25) sent "BRILLIANN:OWN", which WBridge5's
        /// container does not know, so it played its own INI unswapped -- its own card in the Open room, the
        /// card meant for reading Brill in the Closed room -- and read BrilliaNN's calls as its own system.
        /// </summary>
        // A Brill-kind engine on a system of its own (BrilliaNN on BBOGib) is read as its readAs robot (BBOBen = GIB-BBO),
        // like BENCB; without one, and for Brill itself, as Brill.
        public static string Robot(EngineDef engine) =>
            engine.Kind == "brill" && BrillKindCard(engine) != null && !string.IsNullOrEmpty(engine.ReadAs) ? engine.ReadAs
            : engine.Kind == "brill" || string.Equals(engine.System, "Brill", StringComparison.OrdinalIgnoreCase)
                ? "Brill" : !string.IsNullOrEmpty(engine.ReadAs) ? engine.ReadAs : engine.KnownAs ?? engine.Name;

        /// <summary>
        /// How <paramref name="engine"/> is told about <paramref name="opponent"/>: its read mode. For a recognised robot that mode's table
        /// is a help, and what the robot itself lists decides: a name it does not list could be refused, so it is then told by its list.
        /// </summary>
        public static string ReadsBy(EngineDef engine, EngineDef opponent, EngineReads? reads)
        {
            if (engine.KnownAs == null || reads?.ReadsSystems is not { } list) return engine.Reads;
            string? told = engine.Reads switch
            {
                "pidgin" => PidginReadName(Robot(opponent)),
                "robobridge" => RoboBridgeCard(opponent),
                "bba" => BbaReadName(Robot(opponent)),
                _ => null,
            };
            return told != null && CardAlignment.Listed(told, list) != null ? engine.Reads : "none";
        }

        // The opponent tables live in Shared/OpponentCards.cs.
        public const string BbaOwnSystem = OpponentCards.BbaOwnSystem;
        public const string BbaZBridgeOwnSystem = OpponentCards.BbaZBridgeOwnSystem;
        public const string CreoleOwnSystem = OpponentCards.CreoleOwnSystem;
        public const string RoboBridgeOwnSystem = OpponentCards.RoboBridgeOwnSystem;
        public const string LiaOwnSystem = OpponentCards.LiaOwnSystem;
        public const string LiaOwnCarding = OpponentCards.LiaOwnCarding;
        public const string LiaBrillUdcaCarding = TmRobotSeating.LiaBrillUdcaCarding;

        public static string BbaReadName(string opponent) => OpponentCards.BbaReadName(opponent);
        public static string BbaCardName(string opponent) => OpponentCards.BbaCardName(opponent);
        public static string SharedName(string engine) => OpponentCards.SharedName(engine);

        /// <summary>
        /// The shared name of the card <paramref name="engine"/> plays. A robot read as another (BBA ZBridge,
        /// "readAs": "BBA") still plays its own card, BBA-ZBridge, so it is named by that, not by BBA's.
        /// </summary>
        public static string SharedNameOf(EngineDef engine)
            => engine.Reads == "bba" ? BbaZBridgeOwnSystem
             : BrillKindCard(engine) ?? StatedCard(engine) ?? SharedName(Robot(engine));

        /// <summary>
        /// A robot the card tables do not know plays the card engines.json gives it (<c>"system"</c>), when that is a
        /// shared name: SAYC, 21GF, WBridge5-Sayc. Null for a robot with a card of its own in the tables.
        /// </summary>
        private static string? StatedCard(EngineDef engine)
        {
            string robot = Robot(engine), known = SharedName(robot);
            if (known != robot || SeatApiCardNames.RobotForCard(known) != null || string.IsNullOrWhiteSpace(engine.System)) return null;
            string stated = engine.System.Trim();
            if (SeatApiCardNames.GenericSystems.Contains(stated)) return stated.ToUpperInvariant();
            return SeatApiCardNames.RobotForCard(stated) != null ? SeatApiCardNames.CardOrSelf(stated) : null;
        }

        /// <summary>
        /// A Brill-kind engine bids the system engines.json gives it (BrilliaNN: BBOGib), so its card is that system's
        /// card (GIB-BBO), not Brill's: before, every Brill-kind team was named Brill-21GF -- on the match page and to
        /// the opponents -- and a GIB-BBO card pinned on BrilliaNN then counted as a stated default that differed, which
        /// added ourSystem beside nsSystem, a 400 from Brill.Service (BrilliaNN v Brill, 2026-12-12). Null for Brill
        /// itself (no system, or "Brill") and for a system without a card.
        /// </summary>
        private static string? BrillKindCard(EngineDef engine)
            => engine.Kind == "brill" && !string.IsNullOrEmpty(engine.System)
               && !string.Equals(engine.System, "Brill", StringComparison.OrdinalIgnoreCase)
                ? SeatApiSystems.SharedNameFor(engine.System) : null;

        /// <summary>
        /// The default card an engine's own <c>GET /</c> states (EngineCards: <c>defaults.ourSystem</c>), set at start-up;
        /// null when none is known. A robot read as another (<c>readAs</c>) can advertise a default of its own:
        /// MortyAI and MortyAINovel are read as GIB, so <see cref="SharedNameOf"/> is GIB-BBO, but their servers'
        /// default is MortyAI. Without this, the card the request form preselects counted as chosen, and the
        /// TM robots were told GIB-BBO instead of reading MortyAI.bbsa / MortyAINovel.bbsa from their own tables.
        /// </summary>
        public static Func<EngineDef, string?> AdvertisedDefault { get; set; } = _ => null;

        /// <summary>Whether an engine's own <c>GET /</c> lists a card among those it plays; set at start-up, false when not known.</summary>
        public static Func<EngineDef, string, bool> AdvertisedCard { get; set; } = (_, _) => false;

        /// <summary>
        /// The card an engine is entered with when it is not its default (<see cref="SharedNameOf"/>, or the default its
        /// GET / states, <see cref="AdvertisedDefault"/>); null otherwise.
        /// </summary>
        public static string? Chosen(EngineDef engine, string? card)
        {
            if (string.IsNullOrWhiteSpace(card)) return null;
            string c = card.Trim();
            // The name its opponents know it by is a choice when its server plays that card and has another default: Blue Chip
            // entered on BlueChip-Sayc was told ACOL, its server's default (found 2026-12-27).
            if (SeatApiCardNames.Same(c, SharedNameOf(engine)))
                return AdvertisedDefault(engine) is { } other && !SeatApiCardNames.Same(c, other) && AdvertisedCard(engine, c) ? c : null;
            return AdvertisedDefault(engine) is { } stated && SeatApiCardNames.Same(c, stated) ? null : c;
        }

        /// <summary>
        /// The Systems/&lt;name&gt; Brill reads the team with: a chosen card's system where Brill has one
        /// (<c>SeatApiSystems.SystemFor</c>), else the engine's own (engines.json <c>system</c>).
        /// </summary>
        public static string? ReadWith(EngineDef engine, string? chosen)
            => chosen != null && CardAlignment.Walk(chosen, SeatApiSystems.SystemFor).Found is { } system ? system : engine.System;

        public static string ForcedName(string sharedName) => OpponentCards.ForcedName(sharedName);
        public static string PidginReadName(string opponent) => OpponentCards.PidginReadName(opponent);
        public static string CreoleReadName(string opponent) => OpponentCards.CreoleReadName(opponent);
        public static string RoboBridgeCard(string opponent) => OpponentCards.RoboBridgeCard(opponent);
        public static string? RoboBridgeCard(EngineDef opponent) => OpponentCards.RoboBridgeCard(opponent.KnownAs ?? opponent.Name, Robot(opponent));
        public static (string System, string Carding) LiaCard(string opponent) => OpponentCards.LiaCard(opponent);
        public static string? BenReadName(EngineDef opponent) => OpponentCards.BenReadName(opponent.KnownAs ?? opponent.Name, Robot(opponent));

        /// <summary>
        /// One line for the page and the run log: how <paramref name="engine"/> is told who it meets, after the card
        /// it plays when one was chosen.
        /// </summary>
        public static string Describe(EngineDef engine, EngineDef opponent, string? card, string? opponentCard)
        {
            string line = Describe(engine, opponent, Chosen(opponent, opponentCard) is { } theirs ? ReadWith(opponent, theirs) : null);
            if (Chosen(engine, card) is { } chosen)
                line = $"{engine.Name} plays {chosen} (chosen; its default is {SharedNameOf(engine)}"
                     + (SeatApiSystems.SystemFor(chosen) is { } s ? $", Brill reads it with Systems/{s}" : $", Brill has no model of it and reads it with Systems/{engine.System}")
                     + "). " + line;
            return line;
        }

        /// <summary>One line for the page and the run log: how <paramref name="engine"/> is told who it meets.</summary>
        public static string Describe(EngineDef engine, EngineDef opponent, string? readWith = null)
        {
            switch (engine.Reads)
            {
                case "lia":
                    var c = LiaCard(Robot(opponent));
                    return $"{engine.Name} plays {LiaOwnSystem}; reads {opponent.Name} as {c.System} / {(c.Carding.Length > 30 ? "UDCA conventions" : c.Carding)} (per request)";
                case "ben": return BenReadName(opponent) is { } card
                    ? $"{engine.Name} reads {opponent.Name} with {card} (per request)"
                    : $"{engine.Name} is told nothing about {opponent.Name} (no card): it reads it as an unknown opponent";
                case "pidgin": return $"{engine.Name} reads {opponent.Name} as {PidginReadName(Robot(opponent))} (per request)";
                case "robobridge": return $"{engine.Name} plays {RoboBridgeOwnSystem}; reads {opponent.Name} with {RoboBridgeCard(opponent) ?? "its default card (no card fits)"} (per request)";
                case "bba": return $"{engine.Name} plays {BbaZBridgeOwnSystem}; reads {opponent.Name} with {BbaReadName(Robot(opponent))} (per request, as our BBA reads them)";
                case "bbaseat": return $"{engine.Name} plays {BbaOwnSystem}; reads {opponent.Name} with {BbaCardName(Robot(opponent))} (per request, as our BBA reads them)";
                case "creole": return $"{engine.Name} plays {CreoleOwnSystem}; reads {opponent.Name} as {CreoleReadName(Robot(opponent))} (per request)";
                case "forced": return $"{engine.Name} is sent theirSystem={ForcedName(SharedNameOf(opponent))} (it ignores it today)";
            }
            if (engine.Kind == "brill")
                return $"{engine.Name} reads {opponent.Name} with Systems/{readWith ?? opponent.System ?? DefaultSystem(opponent.Kind)}"
                     + (engine.Params is { Count: > 0 } p ? $" ({string.Join(", ", p.Select(kv => $"{kv.Key}={kv.Value}"))})" : "");
            if (!string.IsNullOrEmpty(engine.ClosedUrl))
                return $"{engine.Name} learns {opponent.Name} from the players' names and plays that opponent's card";
            return $"{engine.Name} is not told who it meets";
        }

        /// <summary>SeatMatch's DefaultSystem for a team given no --*-system.</summary>
        private static string DefaultSystem(string kind) => kind switch
        {
            "lia" => "Lia",
            "ben" => "BEN-21GF",
            "bboben" => "BBOGib",
            "bridgebaron" => "BridgeBaron",
            "robo" => "RoboBridge",
            _ => "Brill",
        };
    }
}
