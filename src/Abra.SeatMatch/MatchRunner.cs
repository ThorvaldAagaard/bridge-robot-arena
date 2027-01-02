using System.Diagnostics;
using SeatApi;
using Abra.SeatMatch;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>Which implementation fills a team's two seats.</summary>
    public enum SeatRobotKind
    {
        /// <summary>Brill.Service over HTTP -- one /bid per call, one /lead or /play per card.</summary>
        BrillService,

        /// <summary>A Seat Robot API server as Lia implements it (lia.exe --seat-api).</summary>
        Lia,

        /// <summary>
        /// BEN's Seat Robot API server (gameapi.exe, default port 8085). The same wire format as
        /// <see cref="Lia"/>, so the same robot seats it; a kind of its own for the name, the system
        /// (BEN) and how it is started.
        /// </summary>
        Ben,

        /// <summary>
        /// RoboBridge's Seat Robot API server (RoboBridge.Brill.Client.exe, default port 5000).
        /// The same wire format as <see cref="Lia"/> again, so the same robot seats it; a kind of
        /// its own for the name, the system (RoboBridge) and how it is started.
        /// </summary>
        RoboBridge,

        /// <summary>
        /// BBO's hosted BEN ("BBO Ben", <c>http://ml01.bridgebase.com:8090</c>). The same wire format
        /// as <see cref="Lia"/> again; a kind of its own for the name and the default URL. Nothing to
        /// start -- it is a remote server -- and plain HTTP is allowed for its host only
        /// (<see cref="SeatRobotTransport.PlainHttpAllowedHosts"/>).
        /// </summary>
        BboBen,

        /// <summary>
        /// Bridge Baron, now owned by BBO and hosted beside BBO Ben
        /// (<c>http://ml01.bridgebase.com:8091</c>). The same wire format, the same remote host and
        /// so the same plain-HTTP exception; a kind of its own for the name and the default URL.
        /// </summary>
        BridgeBaron,

        /// <summary>
        /// Any other Seat Robot API server: the Table Manager robots behind Abra.TmSeatApi (QPlus,
        /// WBridge5, GIB, ...), Pidgin, the authors' own servers. The same wire format and robot as
        /// <see cref="Lia"/>; no default URL or system. Before it these were seated as
        /// <see cref="Ben"/>, so a match header said QPlus "connects as Ben".
        /// </summary>
        SeatApi,
    }

    /// <summary>
    /// One side of the match: a name, how its seats are reached, and what it is playing.
    ///
    /// <para>Both seats of a team IN ONE ROOM share a robot object -- a seat robot holds no
    /// per-seat state (the whole position travels on every request), so a second instance would
    /// buy nothing but a second socket pool. The two ROOMS are a different matter: give a team a
    /// <see cref="ClosedBaseUrl"/> and its Closed-room seats are served by a different process,
    /// which is what makes <see cref="MatchOptions.ParallelRooms"/> pay properly. Measured
    /// 2026-09-10, both rooms against one Lia: its per-card time rose 879ms -> 1330ms under two
    /// concurrent requests, so parallel rooms bought 25% instead of 50%. The engine serialises
    /// internally; two rooms need two PROCESSES, not two connections.</para>
    ///
    /// <para><b>One process per seat</b> (<see cref="PartnerBaseUrl"/>, 2026-11-14). A tournament
    /// may require each player to answer from its own process, so the two partners cannot
    /// share anything but the table -- which is how a Table Manager team has always been seated
    /// (one engine per seat per room). Give the second seat of the pair its own URL and the
    /// pair's two seats get two robots: the FIRST seat is North or East (whichever of the pair
    /// comes first in N, E, S, W), the SECOND is South or West. A Closed room with no URLs of
    /// its own reuses the same two, so "player 1" sits North in one room and East in the other.
    /// Dummy's cards are asked of the DECLARER's robot, so each process still decides only its
    /// own seat's calls and cards and declarer's dummy.</para>
    /// </summary>
    public sealed record TeamSpec
    {
        public required string Name { get; init; }
        public required SeatRobotKind Kind { get; init; }

        /// <summary>
        /// Base URL for this team's Open-room seats, and the default for the Closed room. With
        /// per-seat servers (<see cref="PartnerBaseUrl"/>) it serves the FIRST seat of the pair only.
        /// </summary>
        public required string BaseUrl { get; init; }

        /// <summary>
        /// Base URL for this team's CLOSED-room seats. Null or empty means "the same server as the
        /// Open room", which is the single-server behaviour.
        /// </summary>
        public string? ClosedBaseUrl { get; init; }

        /// <summary>
        /// The SECOND seat's server (South or West) in the Open room -- and in the Closed room too
        /// unless <see cref="ClosedBaseUrl"/> is set, when <see cref="ClosedPartnerBaseUrl"/> is.
        /// Null: both seats of the pair are served by one process (<see cref="SeatsAreSplit"/> false).
        /// Written <c>--home first,second</c>.
        /// </summary>
        public string? PartnerBaseUrl { get; init; }

        /// <summary>The second seat's server in the Closed room, when the Closed room has its own (<c>--home-closed first,second</c>).</summary>
        public string? ClosedPartnerBaseUrl { get; init; }

        /// <summary>
        /// A Seat Robot API team whose CARDS are played by another server (<c>--home-play</c> /
        /// <c>--away-play</c>): its <c>/lead</c> and <c>/play</c> go there, its <c>/bid</c> to
        /// <see cref="BaseUrl"/>. Null: one server does both. With per-seat servers this is the
        /// first seat's and <see cref="PartnerPlayBaseUrl"/> the second's.
        /// </summary>
        public string? PlayBaseUrl { get; init; }

        /// <summary>The second seat's card server (<c>--home-play first,second</c>).</summary>
        public string? PartnerPlayBaseUrl { get; init; }

        /// <summary>
        /// The team whose server <paramref name="error"/> names, for the viewers of a match paused by it: its name and never the
        /// address. "" when it names none, or both.
        /// </summary>
        internal static string AtFault(string error, params TeamSpec[] teams)
        {
            var named = teams.Where(t => new[] { t.BaseUrl, t.ClosedBaseUrl, t.PartnerBaseUrl, t.ClosedPartnerBaseUrl, t.PlayBaseUrl, t.PartnerPlayBaseUrl }
                .Any(u => !string.IsNullOrWhiteSpace(u) && error.Contains(u.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))).ToList();
            return named.Count == 1 ? named[0].Name : "";
        }

        /// <summary>The server this team's FIRST seat (North or East) uses in <paramref name="room"/>.</summary>
        public string BaseUrlFor(string room)
            => room == MatchRunner.ClosedRoom && !string.IsNullOrWhiteSpace(ClosedBaseUrl)
                ? ClosedBaseUrl!
                : BaseUrl;

        /// <summary>
        /// The server this team's seat <paramref name="seatInPair"/> (0 = North/East, 1 = South/West)
        /// uses in <paramref name="room"/>. Without per-seat servers both are <see cref="BaseUrlFor"/>.
        /// </summary>
        public string SeatBaseUrlFor(string room, int seatInPair)
        {
            if (seatInPair == 0 || !SeatsAreSplit) return BaseUrlFor(room);
            return room == MatchRunner.ClosedRoom && !string.IsNullOrWhiteSpace(ClosedBaseUrl)
                ? ClosedPartnerBaseUrl ?? ClosedBaseUrl!
                : PartnerBaseUrl!;
        }

        /// <summary>The distinct servers this team's seats use in <paramref name="room"/>, first seat first.</summary>
        public IReadOnlyList<string> ServersFor(string room)
            => new[] { SeatBaseUrlFor(room, 0), SeatBaseUrlFor(room, 1) }
                .DistinctBy(u => u.TrimEnd('/'), StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>Every server this team's seats use, in both rooms, without repeats.</summary>
        public IReadOnlyList<string> AllServers
            => ServersFor(MatchRunner.OpenRoom).Concat(ServersFor(MatchRunner.ClosedRoom))
                .DistinctBy(u => u.TrimEnd('/'), StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>
        /// One row per server a report should name: per room and seat when the seats are split, per
        /// room when only the rooms are, else the one server.
        /// </summary>
        public IEnumerable<(string Room, int SeatInPair, string Url)> ServerRows(bool duplicate)
        {
            var rooms = duplicate ? new[] { MatchRunner.OpenRoom, MatchRunner.ClosedRoom } : new[] { MatchRunner.OpenRoom };
            foreach (var room in rooms)
            {
                if (SeatsAreSplit)
                {
                    yield return (room, 0, SeatBaseUrlFor(room, 0));
                    yield return (room, 1, SeatBaseUrlFor(room, 1));
                }
                else if (room == MatchRunner.OpenRoom || RoomsAreSplit)
                    yield return (room, 0, BaseUrlFor(room));
            }
        }

        /// <summary>
        /// "North" .. "West": the seat <paramref name="seatInPair"/> of this team's pair is in
        /// <paramref name="room"/>. Home holds North/South in the Open room and East/West in the Closed one.
        /// </summary>
        public string SeatLabel(bool isHome, string room, int seatInPair)
        {
            bool ns = isHome == (room == MatchRunner.OpenRoom);
            return (ns, seatInPair) switch
            {
                (true, 0) => "North",
                (true, _) => "South",
                (false, 0) => "East",
                _ => "West",
            };
        }

        /// <summary>True when the two rooms are served by different processes.</summary>
        public bool RoomsAreSplit
            => !string.IsNullOrWhiteSpace(ClosedBaseUrl)
               && !string.Equals(ClosedBaseUrl!.TrimEnd('/'), BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// True when each seat of the pair has a server of its own (<see cref="PartnerBaseUrl"/>).
        /// </summary>
        public bool SeatsAreSplit
            => !string.IsNullOrWhiteSpace(PartnerBaseUrl)
               && !string.Equals(PartnerBaseUrl!.TrimEnd('/'), BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// True when no two of this team's seats share a process: per-seat servers, or a Table
        /// Manager team, whose engines are one per seat per room by construction.
        /// </summary>
        public bool OneProcessPerSeat => SeatsAreSplit;

        /// <summary>
        /// The system this team bids. Sent to a service seat as nsSystem/ewSystem on every request,
        /// so a host carrying that system's package bids and reads with it.
        /// </summary>
        public string SystemName { get; init; } = "Brill";

        /// <summary>Play engine for a Brill.Service seat ("brill", "ace", "pimc", "cardbot"). Meaningless to a foreign seat.</summary>
        public string EngineName { get; init; } = "brill";

        /// <summary>Extra query parameters this engine takes of its own (Lia's <c>samples</c>, <c>scoring</c>, ...).</summary>
        public IReadOnlyList<string> ExtraQueryParams { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Bearer token for a Seat Robot API team (lia / ben / robo), sent as
        /// <c>Authorization: Bearer</c>. Read from the environment variable <c>--home-token-env</c> /
        /// <c>--away-token-env</c> names, so it never appears on a command line or in a log.
        /// </summary>
        public string? BearerToken { get; init; }

        /// <summary>
        /// <c>--home-withhold-alerts</c> / <c>--away-withhold-alerts</c>: this team's robots are not
        /// told that an opponent's call was ALERTED -- TMJob's per-seat "don't send alerts", for an
        /// engine that stops for a human on an alert and whose server cannot say so itself in
        /// <c>GET /</c> (<c>"manualAlerts": true</c>, which is followed without this). The explanations
        /// still go (an alert says the call is artificial, an explanation what it means), and the
        /// alerts are still recorded in the PBN: they come from the calling team's answer.
        /// </summary>
        public bool WithholdAlerts { get; init; }

        /// <summary>
        /// What this team plays, in the Seat Robot API's shared names (the Seat Robot API section 3:
        /// <c>21GF-GIB</c>, <c>SAYC</c>, <c>SHARK:...</c>) -- <c>--home-shared-system</c> /
        /// <c>--home-shared-carding</c>. A Seat Robot API team is sent its own as <c>ourSystem</c> /
        /// <c>ourCarding</c> and the OTHER team's as <c>theirSystem</c> / <c>theirCarding</c>, each only where
        /// its <c>GET /</c> advertises the name. Null: unknown, never sent. The carding defaults to the system's
        /// name (the spec's "carding that goes with that system").
        /// </summary>
        public string? SharedSystem { get; init; }
        public string? SharedCarding { get; init; }
        public string? EffectiveSharedCarding => SharedCarding ?? SharedSystem;

        /// <summary>
        /// The carding this team's server is told it plays, when that is not the name the opponents know it by
        /// (<c>--home-own-carding</c>): a robot read as another robot still leads by its own default card.
        /// </summary>
        public string? OwnCarding { get; init; }

        /// <summary>What this team's server is sent as <c>ourCarding</c>.</summary>
        public string? OurCarding => OwnCarding ?? EffectiveSharedCarding;

        /// <summary>
        /// <see cref="SharedSystem"/> was chosen for this match (<c>--home-card-chosen</c>), so the server's own
        /// <c>preferred</c> <c>ourSystem</c> / <c>ourCarding</c> does not replace it (<see cref="SessionPreferences"/>).
        /// False: the team plays its default, which its server may change.
        /// </summary>
        public bool CardChosen { get; init; }

        /// <summary>
        /// The name this team's server is told the opponents play, in place of their own: given (<c>--home-reads-system</c>,
        /// <c>--home-reads-carding</c>), or asked for by the server itself in the <c>preferred</c> of its <c>GET /</c>, which replaces
        /// the given one (<see cref="SessionPreferences"/>). Null: the opponents' names.
        /// </summary>
        public string? ReadsOpponentsAsSystem { get; init; }
        public string? ReadsOpponentsAsCarding { get; init; }

        /// <summary><c>--home-told-nothing</c>: its server is not told the opponents' system, unless it asks for one itself.</summary>
        public bool ToldNothing { get; init; }

        /// <summary>What this team's server is told the opponents play: its own choice, else their names.</summary>
        public string? TheirSystemFor(TeamSpec? opponents) => ReadsOpponentsAsSystem ?? (ToldNothing ? null : opponents?.SharedSystem);
        public string? TheirCardingFor(TeamSpec? opponents) => ReadsOpponentsAsCarding ?? opponents?.EffectiveSharedCarding;

        /// <summary>
        /// A robot for this team's seats in <paramref name="room"/>, playing against
        /// <paramref name="opponents"/> (whose shared names a Seat Robot API server is told, when it reads them).
        /// </summary>
        public ISeatRobot CreateRobot(string room, TimeSpan timeout, TeamSpec? opponents = null)
            => CreateRobot(room, 0, timeout, opponents);

        /// <summary>
        /// The robot for seat <paramref name="seatInPair"/> of this team's pair (0 = North/East,
        /// 1 = South/West) in <paramref name="room"/>. Differs from seat 0's only when
        /// <see cref="SeatsAreSplit"/> -- see <see cref="CreatePair"/>.
        /// </summary>
        public ISeatRobot CreateRobot(string room, int seatInPair, TimeSpan timeout, TeamSpec? opponents = null)
        {
            string baseUrl = SeatBaseUrlFor(room, seatInPair);
            string? playUrl = seatInPair == 1 && !string.IsNullOrWhiteSpace(PartnerPlayBaseUrl) ? PartnerPlayBaseUrl : PlayBaseUrl;
            SeatApiRobot SeatApi(string name) => new(name, baseUrl, NewHttpClient(timeout))
            {
                ExtraQueryParams = ExtraQueryParams,
                PlayBaseUrl = playUrl,
                BearerToken = BearerToken,
                OurSystem = SharedSystem,
                OurCarding = OurCarding,
                TheirSystem = TheirSystemFor(opponents),
                TheirCarding = TheirCardingFor(opponents),
                SendAlerts = WithholdAlerts ? false : null,
            };
            return Kind switch
            {
                SeatRobotKind.Lia => SeatApi("Lia"),
                // BEN's gameapi speaks the same Seat Robot API, so the same robot seats it. The kind is
                // also the plain API client for any other such server (Pidgin, BRL), so the timing
                // table names the team (--*-name, "BEN" by default), not always BEN.
                SeatRobotKind.Ben => SeatApi(Name),
                SeatRobotKind.SeatApi => SeatApi(Name),
                // RoboBridge's client is a third server of the same API (the Seat Robot API).
                SeatRobotKind.RoboBridge => SeatApi("RoboBridge"),
                SeatRobotKind.BboBen => SeatApi("BBO Ben"),
                SeatRobotKind.BridgeBaron => SeatApi("Bridge Baron"),
                SeatRobotKind.BrillService => new BrillServiceSeatRobot(baseUrl, SystemName, EngineName, NewHttpClient(timeout))
                {
                    PlayQueryParams = ExtraQueryParams,
                },
                _ => throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "Unknown seat robot kind."),
            };
        }

        /// <summary>
        /// The robots for this team's two seats in <paramref name="room"/>: ONE object for both
        /// unless the seats have servers of their own. A Table Manager robot is always one object --
        /// it already starts an engine per seat itself, and two of them would start eight.
        /// </summary>
        public RobotPair CreatePair(string room, TimeSpan timeout, TeamSpec? opponents = null)
        {
            var first = CreateRobot(room, 0, timeout, opponents);
            if (!SeatsAreSplit) return new RobotPair(first, first);
            return new RobotPair(first, CreateRobot(room, 1, timeout, opponents));
        }

        // Accepts the ASP.NET Core dev certificate on LOOPBACK only: a seat pointed at
        // https://localhost otherwise fails validation on every request. A remote robot's
        // certificate must validate -- accepting any would hand its bearer token to whoever answers.
        private static HttpClient NewHttpClient(TimeSpan timeout)
            => new(new HttpClientHandler { ServerCertificateCustomValidationCallback = SeatRobotTransport.ValidateCertificate })
            {
                Timeout = timeout,
            };
    }

    /// <summary>
    /// A team's two seats in one room: <see cref="First"/> North or East, <see cref="Second"/>
    /// South or West. The same object twice when one process serves the pair.
    /// </summary>
    public sealed class RobotPair : IDisposable
    {
        public RobotPair(ISeatRobot first, ISeatRobot second) { First = first; Second = second; }
        public ISeatRobot First { get; }
        public ISeatRobot Second { get; }
        public void Dispose()
        {
            First.Dispose();
            if (!ReferenceEquals(First, Second)) Second.Dispose();
        }
    }

    /// <summary>A deal to be played, independent of any one room's record of it.</summary>
    public sealed record MatchBoard(string Number, PbnPlayer Dealer, PbnVulnerability Vulnerable, string DealString)
    {
        /// <summary>
        /// A generated board's number in Brill's deal generator (<c>DealGenerator.GenerateDeal</c>), which
        /// is what reproduces its cards. <see cref="Number"/> is then the board's place in the match (1, 2, ...)
        /// and the dealer and vulnerability follow THAT number; the PBN keeps this one as
        /// <c>% BoardNumber &lt;deal&gt;</c>. Null for a board read from a PBN file, which keeps its own numbers.
        /// </summary>
        public int? DealNumber { get; init; }

        /// <summary>
        /// A FRESH game for one room. <see cref="RobotTableSession"/> writes the auction, the
        /// contract and the declarer onto the game it is given, so the two rooms must never be
        /// handed the same object -- the Closed room would inherit the Open room's auction and
        /// then overwrite it.
        /// </summary>
        public PbnGame NewGame()
        {
            string block =
                $"[Board \"{Number}\"]\n" +
                $"[Dealer \"{Dealer}\"]\n" +
                $"[Vulnerable \"{Vulnerable.ToPbnString()}\"]\n" +
                $"[Deal \"{DealString}\"]";
            var game = new SimplePbnParser().ParseGame(block);
            if (game?.Deal == null)
                throw new InvalidOperationException($"Board {Number} could not be rebuilt from its deal string.");
            return game;
        }
    }

    /// <summary>One room's play of one board.</summary>
    public sealed record RoomResult(string Room, PbnGame Game, RobotTableResult Table, TimeSpan Wall)
    {
        /// <summary>The score from North/South's point of view, which is how a room is compared with its twin.</summary>
        public int NsScore => Table.NsScore;
    }

    /// <summary>
    /// One board across both rooms -- or the reason it could not be played.
    ///
    /// <para>A board is VOID when either room failed, never half-scored: the two rooms are one
    /// comparison, and counting the room that finished would score the deal rather than the
    /// difference between the engines. A void board is excluded from the IMPs and reported by
    /// name, which is the opposite of hiding it -- an engine that crashes on one position should
    /// cost that board and not the other seven.</para>
    /// </summary>
    public sealed record BoardOutcome(MatchBoard Board, RoomResult? Open, RoomResult? Closed, string? Error = null)
    {
        /// <summary>
        /// Elapsed time for the board, MEASURED rather than derived from the two rooms. Summing
        /// them is right only when the rooms run one after the other; under
        /// <see cref="MatchOptions.ParallelRooms"/> it reports roughly double the time the board
        /// actually took, which is exactly the figure that dial exists to move.
        /// </summary>
        public TimeSpan Wall { get; init; }

        public bool IsVoid => Error != null || Open == null;

        /// <summary>
        /// IMPs to the HOME team. Home sits North/South in the Open room and East/West in the
        /// Closed room, so its net on the board is <c>openNS + (-closedNS)</c> -- the ordinary
        /// teams arithmetic -- and that difference is what the IMP table converts. Null in a
        /// single-room match, where there is nothing to compare against, and on a void board.
        /// </summary>
        public int? HomeImps => IsVoid || Closed == null ? null : Scoring.DifferenceToImps(Open!.NsScore - Closed.NsScore);

    }

    /// <summary>
    /// One answering process: the robot name plus the transport it was reached on. Two rooms
    /// split across two servers give the same engine two keys, which is what lets the report say
    /// whether the split is actually being used.
    /// </summary>
    public readonly record struct RobotKey(string Name, string Transport)
    {
        public string Endpoint
            => Uri.TryCreate(Transport, UriKind.Absolute, out var u) ? u.Authority : Transport;
    }

    /// <summary>
    /// One decision, tagged with the room it was made in. The room is not on
    /// <see cref="RobotDecision"/> itself -- that record belongs to a single-table page, where
    /// there is only one room to be in. Under <see cref="MatchOptions.ParallelRooms"/> the two
    /// rooms report into the same stream at the same time, so without this a verbose run is two
    /// auctions shuffled together with no way to tell them apart.
    /// </summary>
    public sealed record MatchDecision(string Room, RobotDecision Decision);

    /// <summary>Engine thinking time for one robot, split by phase. Not wall clock -- transport is outside it.</summary>
    public sealed class RobotTiming
    {
        public int BidCount { get; private set; }
        public TimeSpan BidTime { get; private set; }
        public int PlayCount { get; private set; }
        public TimeSpan PlayTime { get; private set; }

        public int Count => BidCount + PlayCount;
        public TimeSpan Total => BidTime + PlayTime;

        public void Add(RobotDecision decision)
        {
            if (decision.Phase == RobotDecisionPhase.Bid) { BidCount++; BidTime += decision.Elapsed; }
            else { PlayCount++; PlayTime += decision.Elapsed; }
        }
    }

    /// <summary>One team's clock in one room at the end of a match: what it used against what it had.</summary>
    public sealed record MatchClockSummary(string Team, string Room, TimeSpan Used, TimeSpan Limit)
    {
        public bool Over => Used > Limit;
    }

    public sealed record MatchResult(
        IReadOnlyList<BoardOutcome> Boards,
        IReadOnlyDictionary<RobotKey, RobotTiming> Timing,
        TimeSpan Wall)
    {
        /// <summary>
        /// Each team's clock per room, over the boards that counted (<see cref="MatchOptions.SideTimePerBoard"/>).
        /// Empty when the match kept no time.
        /// </summary>
        public IReadOnlyList<MatchClockSummary> Clocks { get; init; } = Array.Empty<MatchClockSummary>();

        public int HomeImps => Boards.Sum(b => Math.Max(b.HomeImps ?? 0, 0));
        public int AwayImps => Boards.Sum(b => Math.Max(-(b.HomeImps ?? 0), 0));

        public IReadOnlyList<BoardOutcome> VoidBoards => Boards.Where(b => b.IsVoid).ToList();
        public int PlayedCount => Boards.Count(b => !b.IsVoid);
    }

    /// <summary>What to do with a board that failed: see <see cref="MatchOptions.VoidGate"/>.</summary>
    public enum VoidDecision
    {
        /// <summary>Leave it void -- named, excluded from the result -- and play on.</summary>
        Skip,

        /// <summary>Play both rooms of it again from the start.</summary>
        Replay,
    }

    public sealed record MatchOptions
    {
        public required TeamSpec Home { get; init; }
        public required TeamSpec Away { get; init; }
        public required IReadOnlyList<MatchBoard> Boards { get; init; }

        /// <summary>Play the Closed room (seats swapped) as well, which is what makes the result IMPs.</summary>
        public bool Duplicate { get; init; } = true;

        /// <summary>
        /// Play the two rooms at the same time. Halves the wall clock and is the single biggest
        /// speed dial here -- but it doubles the concurrent load on BOTH servers, and Lia's own
        /// answer to the spec says one request at a time per process is safest. Off by default.
        /// </summary>
        public bool ParallelRooms { get; init; }

        /// <summary>
        /// With <see cref="ParallelRooms"/>: each room goes on to its next board as soon as it finishes
        /// one, instead of waiting for the slower room (lockstep). A board is scored -- and reported,
        /// in board order -- once BOTH rooms have played it, so the result and the PBN are what
        /// lockstep produces; only the wall clock and the live view change (the two tables can show
        /// different boards). Ignored without <see cref="ParallelRooms"/> and when
        /// <see cref="VoidGate"/> is set: replaying a void board in both rooms needs them in step.
        /// A room's clocks are committed when THAT room finishes the board, so a board the other
        /// room voids still counts against them (the clocks are advisory).
        /// </summary>
        public bool IndependentRooms { get; init; }

        public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Each side's thinking time per board, sent to every seat as the Seat Robot API's time
        /// control (spec section 3, "Time"); null keeps no time. A side's two seats share one clock
        /// per room. On a field table (<see cref="EntrantSeat"/>) only the entrant's side has a clock:
        /// the whole of this, shared by the entrant and our seat beside it, whose time is charged to
        /// it as well -- time is per partnership, not per seat. Advisory: nothing is enforced beyond
        /// <see cref="RequestTimeout"/>.
        /// </summary>
        public TimeSpan? SideTimePerBoard { get; init; }

        /// <summary>
        /// The archive identity each room's boards are filed under by a Brill.Service seat. Not
        /// optional: without a pbn_label the service falls back to the bare board tag, so the
        /// board lands in its archive as "5.pbn" and the other room's board 5 overwrites it.
        /// The two rooms therefore get two session stems.
        /// </summary>
        public required RobotTableArchive OpenArchive { get; init; }
        public required RobotTableArchive ClosedArchive { get; init; }

        /// <summary>
        /// Also POST each finished board to the service's /pbn/finalize. Off by default: it
        /// writes to a shared service's archive, which is not something a benchmark run should
        /// do without being asked.
        /// </summary>
        public bool Archive { get; init; }

        /// <summary>
        /// Copies each room's decision logs for the board off every Brill.Service seat's server
        /// once the room is over -- including a room that FAILED, whose logs are the evidence.
        /// Null turns it off. See <see cref="ServiceLogCollector"/>.
        /// </summary>
        public ServiceLogCollector? ServiceLogs { get; init; }

        /// <summary>
        /// Abandon the whole match on the first board that fails, rather than voiding that board
        /// and playing on. Off by default: driving a foreign engine, a crash on one position is
        /// the ordinary case, and it should cost one board rather than the other seven. On for
        /// bisecting a defect, where the first failure is the whole point.
        /// </summary>
        public bool StopOnError { get; init; }

        /// <summary>
        /// Awaited BETWEEN boards, before each one starts. A gate that does not return until the
        /// match is un-paused is how a long run yields the machine without losing what it has
        /// played -- see <c>PauseController</c> in Program.cs for the shipped one (a sentinel file
        /// and, on an interactive console, the P key).
        ///
        /// <para>BETWEEN boards, not between decisions, deliberately. A board in progress holds a
        /// position in every seat robot -- a foreign engine's included -- and an open HTTP request
        /// whose timeout keeps running while we wait, so a pause taken mid-trick would be a pause
        /// that expires into a failed board. A board boundary is the only place this process holds
        /// nothing but the score so far.</para>
        ///
        /// <para>The match wall clock is STOPPED across the gate, so a paused hour does not turn
        /// the "per board" figure into fiction. Engine timings are per call and unaffected.</para>
        /// </summary>
        public Func<CancellationToken, Task>? PauseGate { get; init; }

        /// <summary>
        /// Whether a pause is asked for right now, without taking it. With
        /// <see cref="IndependentRooms"/> the rooms are on different boards, so a pause must wait
        /// until EVERY room still playing has reached its own board boundary: a room that finds a
        /// pause asked for parks there, and only when the last room has parked is
        /// <see cref="PauseGate"/> called (once, for all of them) -- so its "PAUSED" line means that
        /// nothing is in play anywhere, which is what a deploy waiting for it relies on. If the pause
        /// is withdrawn while rooms are parked, they carry on. Null: each room goes through
        /// <see cref="PauseGate"/> on its own, and the first to arrive reports the pause while the
        /// other may still be playing (the behaviour before 2026-11-28).
        /// </summary>
        public Func<bool>? PauseRequested { get; init; }

        /// <summary>
        /// Called when a board fails (with <see cref="IndependentRooms"/>: when one room's board fails), with
        /// the board and why, before anything is reported: true when it has asked for a pause, and the failed
        /// board is then played AGAIN once <see cref="PauseGate"/> lets the match go on -- it is never voided.
        /// False, or null (the default), leaves the board to <see cref="VoidGate"/> or void, as before.
        /// SeatMatch <c>--pause-on-failure</c>: Match Control pauses a match "for a technical problem" at the
        /// first failed board and resumes it when the engine answers again, where a server that went down used
        /// to void every board left, or a request timeout ended the match.
        /// </summary>
        public Func<MatchBoard, string, bool>? PauseOnFailure { get; init; }

        /// <summary>
        /// Asked when a board goes VOID, BEFORE that outcome is reported or written: the answer is
        /// whether to play the board again or leave it void. Null (the default) leaves it void, as
        /// it always was.
        ///
        /// <para>A replay is decided here, inside the loop, and not by the caller after the fact,
        /// because a void board is reported -- and its finished room written to the PBN -- the
        /// moment it is added to the results. Reporting it and then playing it again would put
        /// the same board in the file twice.</para>
        ///
        /// <para>Like <see cref="PauseGate"/> it is awaited at a board boundary and the match wall
        /// clock is stopped across it, so the minutes a person takes to answer (usually: to finish
        /// a deployment that voided a dozen boards in a row) are not billed to the boards. Engine
        /// time the failed attempt already spent stays counted -- it was spent.</para>
        /// </summary>
        public Func<BoardOutcome, CancellationToken, Task<VoidDecision>>? VoidGate { get; init; }

        /// <summary>
        /// A FIELD table instead of a match: AWAY occupies this one seat and HOME the other three, in one room
        /// -- the table a daily event seats an engine entrant at. Null is the ordinary two-team match.
        ///
        /// <para>Brill's three seats are told exactly what the browser's seat loop tells them, or
        /// the entrant would be compared against a different Brill from the rest of the field:
        /// every seat is read through HOME's system (the loop sends no nsSystem/ewSystem, so the
        /// service reads the entrant through its own rules, as it does BEN and Lia), and the
        /// entrant's calls are marked external (the loop sends <c>external=S</c>).</para>
        /// </summary>
        public PbnPlayer? EntrantSeat { get; init; }

        /// <summary>
        /// Follows the match as it is played -- each room's deal, every call and card, each trick
        /// and each board's result -- for a live viewer (<c>--watch</c>, <see cref="MatchWatchServer"/>).
        /// Called from both rooms at once under <see cref="ParallelRooms"/>, so an implementation
        /// must be thread-safe. Null: nobody is watching.
        /// </summary>
        public IMatchWatcher? Watcher { get; init; }
    }

    /// <summary>
    /// What a live viewer is told while a match is played. Every call is made on the match's own
    /// thread for that room and must return quickly: a viewer that blocks would slow the engines.
    /// </summary>
    public interface IMatchWatcher
    {
        /// <summary>A room is about to play <paramref name="board"/> (again, if a void board is replayed).</summary>
        void RoomStarting(string room, MatchBoard board, IReadOnlyDictionary<PbnPlayer, string> playerNames);

        /// <summary>A call or a card.</summary>
        void Decision(MatchDecision decision);

        /// <summary>A trick was completed in <paramref name="room"/>.</summary>
        void Trick(string room, RobotTrick trick);

        /// <summary>A room finished the board (passed out, or all thirteen tricks played).</summary>
        void RoomFinished(RoomResult result);

        /// <summary>Both rooms are done, or the board is void and will not be replayed.</summary>
        void BoardFinished(BoardOutcome outcome);
    }

    /// <summary>
    /// Runs a duplicate match between two engines that both speak the Seat Robot API, with no
    /// Table Manager, no tournament and no GUI. The table rules and every answer's validation
    /// come from <see cref="RobotTableSession"/> -- the Robot Table page's own session -- so a
    /// board played here is the same board that page plays, and a foreign engine's illegal call
    /// or revoke fails the board loudly rather than corrupting the scoresheet.
    /// </summary>
    public static class MatchRunner
    {
        public const string OpenRoom = "Open";
        public const string ClosedRoom = "Closed";

        public static async Task<MatchResult> RunAsync(
            MatchOptions options,
            IProgress<BoardOutcome>? boardProgress = null,
            IProgress<MatchDecision>? decisionProgress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(options);

            // One robot per team PER ROOM. When a team gives no ClosedBaseUrl both robots point at
            // the same server and this is only a second connection pool; when it does, the two
            // rooms are served by different processes and can genuinely run at once.
            // On a field table the entrant's opponents are HOME as well, so the pairing is the same.
            // A team with per-seat servers (TeamSpec.SeatsAreSplit) gets a robot per SEAT instead,
            // so the two partners never share a process.
            if (options.EntrantSeat != null && (options.Home.SeatsAreSplit || options.Away.SeatsAreSplit))
                throw new ArgumentException("A field table (EntrantSeat) seats one robot of the entrant and Home in the other three; per-seat servers do not apply.", nameof(options));
            using var homeOpen = options.Home.CreatePair(OpenRoom, options.RequestTimeout, options.Away);
            using var homeClosed = options.Home.CreatePair(ClosedRoom, options.RequestTimeout, options.Away);
            using var awayOpen = options.Away.CreatePair(OpenRoom, options.RequestTimeout, options.Home);
            using var awayClosed = options.Away.CreatePair(ClosedRoom, options.RequestTimeout, options.Home);

            // Home sits North/South in the Open room and East/West in the Closed one; the same
            // deal is therefore held by each team in turn, which is the whole point of playing
            // it twice.
            var openSeats = Seating(homeOpen, awayOpen);
            var closedSeats = Seating(awayClosed, homeClosed);
            var openSystems = Systems(options.Home, options.Away);
            var closedSystems = Systems(options.Away, options.Home);
            if (options.EntrantSeat is PbnPlayer entrantSeat)
            {
                if (options.Duplicate)
                    throw new ArgumentException("A field table (EntrantSeat) is one room; set Duplicate to false.", nameof(options));
                openSeats = Seating(homeOpen, homeOpen);
                openSeats[entrantSeat] = new FieldTableEntrant(awayOpen.First);
                openSystems = Systems(options.Home, options.Home);
            }

            // The clocks. Per room as well as per side: each room is the side's own session.
            Dictionary<PbnPlayer, SeatClock>? openClocks = null, closedClocks = null;
            if (options.SideTimePerBoard is TimeSpan perSide && perSide > TimeSpan.Zero && options.Boards.Count > 0)
            {
                int boardCount = options.Boards.Count;
                if (options.EntrantSeat is PbnPlayer entrant)
                {
                    // Time is per PARTNERSHIP, never per seat: the entrant and our seat beside it
                    // share the side's whole clock. A declarer plays dummy's cards on it, and the
                    // opening leader may take far more than its partner -- a fixed half each could
                    // say neither. Our seat's time is charged to it too.
                    var side = new SeatClock(perSide, boardCount);
                    openClocks = new() { [entrant] = side, [entrant.GetPartner()] = side };
                }
                else
                {
                    openClocks = SideClocks(new SeatClock(perSide, boardCount), new SeatClock(perSide, boardCount));
                    closedClocks = SideClocks(new SeatClock(perSide, boardCount), new SeatClock(perSide, boardCount));
                }
            }

            var outcomes = new List<BoardOutcome>();
            var timing = new Dictionary<RobotKey, RobotTiming>();
            var matchWall = Stopwatch.StartNew();

            if (options.Duplicate && options.ParallelRooms && options.IndependentRooms && options.VoidGate == null)
            {
                await PlayRoomsIndependentlyAsync().ConfigureAwait(false);
                matchWall.Stop();
                return new MatchResult(outcomes, timing, matchWall.Elapsed)
                {
                    Clocks = ClockSummary(openClocks, closedClocks, options),
                };
            }

            // Each room runs through the boards on its own. A board is scored once both rooms have
            // played it, and boards are reported strictly in order, so everything downstream (the
            // PBN written after each board, the scoresheet, --resume) sees what lockstep produces.
            async Task PlayRoomsIndependentlyAsync()
            {
                int count = options.Boards.Count;
                var openDone = new RoomAttempt?[count];
                var closedDone = new RoomAttempt?[count];
                int nextToReport = 0;
                var reportLock = new object();
                // One room at a time through the pause gate: the first to arrive waits out the pause
                // and the other, finishing its own board meanwhile, queues behind it -- so a pause
                // holds BOTH tables, each after the board it was playing.
                using var gate = new SemaphoreSlim(1, 1);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                // With PauseRequested: a pause is taken only once both rooms are between boards.
                var barrier = options.PauseGate != null && options.PauseRequested != null ? new RoomPauseBarrier(2) : null;

                void ReportReady()
                {
                    lock (reportLock)
                    {
                        while (nextToReport < count && openDone[nextToReport] is { } o && closedDone[nextToReport] is { } c)
                        {
                            if (o.Result != null) Accumulate(timing, o.Result);
                            if (c.Result != null) Accumulate(timing, c.Result);
                            var board = options.Boards[nextToReport];
                            string? error = o.Error ?? c.Error;
                            var wall = o.Wall > c.Wall ? o.Wall : c.Wall;
                            var outcome = error == null && o.Result != null && c.Result != null
                                ? new BoardOutcome(board, o.Result, c.Result) { Wall = wall }
                                : new BoardOutcome(board, o.Result, c.Result, error ?? "a room did not finish") { Wall = wall };
                            outcomes.Add(outcome);
                            boardProgress?.Report(outcome);
                            options.Watcher?.BoardFinished(outcome);
                            nextToReport++;
                        }
                    }
                }

                async Task RoomAsync(string room, IReadOnlyDictionary<PbnPlayer, ISeatRobot> seats, IReadOnlyDictionary<PbnPlayer, string> systems,
                    Dictionary<PbnPlayer, SeatClock>? clocks, RobotTableArchive archive, RoomAttempt?[] done)
                {
                    // A room with no boards left (or failed) no longer holds a pause up for the other.
                    try
                    {
                        for (int i = 0; i < count; i++)
                        {
                            stop.Token.ThrowIfCancellationRequested();
                            if (barrier != null)
                            {
                                if (options.PauseRequested!())
                                    await barrier.HoldAsync(options.PauseGate!, options.PauseRequested, stop.Token).ConfigureAwait(false);
                                stop.Token.ThrowIfCancellationRequested();
                            }
                            else if (options.PauseGate != null)
                            {
                                await gate.WaitAsync(stop.Token).ConfigureAwait(false);
                                try { await options.PauseGate(stop.Token).ConfigureAwait(false); }
                                finally { gate.Release(); }
                                stop.Token.ThrowIfCancellationRequested();
                            }

                            var wall = Stopwatch.StartNew();
                            RoomResult? result = null;
                            string? error = null;
                            try
                            {
                                result = await PlayRoomAsync(room, options.Boards[i], seats, systems, clocks, options, archive, decisionProgress, stop.Token).ConfigureAwait(false);
                            }
                            // A request that timed out is a failed board, not the run being stopped: only our own token cancels.
                            catch (Exception ex) when ((ex is not OperationCanceledException || !stop.Token.IsCancellationRequested) && !options.StopOnError)
                            {
                                error = FailureText(ex, options);
                            }
                            wall.Stop();
                            // Paused for a technical problem: back to the top for the SAME board, where the
                            // pause is taken with the other room (the barrier), then this room plays it again.
                            if (error != null && options.PauseOnFailure?.Invoke(options.Boards[i], error) == true)
                            {
                                i--;
                                continue;
                            }
                            if (result != null && clocks != null)
                                foreach (var clock in AllClocks(clocks))
                                    clock.CommitBoard();
                            done[i] = new RoomAttempt(result, error, wall.Elapsed);
                            ReportReady();
                        }
                    }
                    finally { barrier?.Leave(); }
                }

                var openTask = RoomAsync(OpenRoom, openSeats, openSystems, openClocks, options.OpenArchive, openDone);
                var closedTask = RoomAsync(ClosedRoom, closedSeats, closedSystems, closedClocks, options.ClosedArchive, closedDone);
                // A room that fails for good (--stop-on-error, or the run cancelled) stops the other.
                _ = openTask.ContinueWith(_ => CancelQuietly(stop), TaskContinuationOptions.NotOnRanToCompletion);
                _ = closedTask.ContinueWith(_ => CancelQuietly(stop), TaskContinuationOptions.NotOnRanToCompletion);
                try { await Task.WhenAll(openTask, closedTask).ConfigureAwait(false); }
                catch
                {
                    // Rethrow the room that FAILED, not the other room's resulting cancellation.
                    var failed = new[] { openTask, closedTask }.FirstOrDefault(t => t.IsFaulted);
                    if (failed != null && !cancellationToken.IsCancellationRequested)
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed.Exception!.InnerException!).Throw();
                    throw;
                }
            }

            foreach (var board in options.Boards)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (options.PauseGate != null)
                {
                    // Stopped across the wait so a pause is not billed to the boards either side
                    // of it. Stopwatch resumes where it left off, so the total stays exact.
                    matchWall.Stop();
                    try { await options.PauseGate(cancellationToken).ConfigureAwait(false); }
                    finally { matchWall.Start(); }
                    cancellationToken.ThrowIfCancellationRequested();
                }

                BoardOutcome outcome;
                while (true)
                {
                    RoomResult? open = null;
                    RoomResult? closed = null;
                    string? error = null;
                    var boardWall = Stopwatch.StartNew();

                    try
                    {
                        if (options.Duplicate && options.ParallelRooms)
                        {
                            var openTask = PlayRoomAsync(OpenRoom, board, openSeats, openSystems, openClocks, options, options.OpenArchive, decisionProgress, cancellationToken);
                            var closedTask = PlayRoomAsync(ClosedRoom, board, closedSeats, closedSystems, closedClocks, options, options.ClosedArchive, decisionProgress, cancellationToken);
                            // Await both before reading either, so a failure in one room does not
                            // leave the other room's task -- and its exception -- unobserved.
                            try { await Task.WhenAll(openTask, closedTask).ConfigureAwait(false); }
                            catch { /* the per-task awaits below rethrow with the room named */ }
                            open = await openTask.ConfigureAwait(false);
                            closed = await closedTask.ConfigureAwait(false);
                        }
                        else
                        {
                            open = await PlayRoomAsync(OpenRoom, board, openSeats, openSystems, openClocks, options, options.OpenArchive, decisionProgress, cancellationToken).ConfigureAwait(false);
                            if (options.Duplicate)
                                closed = await PlayRoomAsync(ClosedRoom, board, closedSeats, closedSystems, closedClocks, options, options.ClosedArchive, decisionProgress, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    // A request that timed out is a failed board, not the run being stopped: only our own token cancels.
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        if (options.StopOnError) throw;
                        error = FailureText(ex, options);
                    }

                    boardWall.Stop();

                    // A room that DID finish still cost the engines their time, and hiding that
                    // would understate what the match actually asked of them.
                    if (open != null) Accumulate(timing, open);
                    if (closed != null) Accumulate(timing, closed);

                    // Void the board rather than half-score it: the two rooms are one comparison.
                    outcome = error == null && (!options.Duplicate || closed != null)
                        ? new BoardOutcome(board, open, closed) { Wall = boardWall.Elapsed }
                        : new BoardOutcome(board, open, closed, error ?? "the Closed room did not finish") { Wall = boardWall.Elapsed };

                    // The board's time joins each clock's session only when the board COUNTS; a void
                    // one is replayed or dropped, and the next BeginBoard discards what it cost.
                    if (!outcome.IsVoid)
                        foreach (var clock in AllClocks(openClocks, closedClocks))
                            clock.CommitBoard();

                    // Paused for a technical problem: wait it out (the wall clock stopped, as across any pause)
                    // and play the board again -- it is not reported, so nothing of it reaches the PBN.
                    if (outcome.IsVoid && options.PauseGate != null && options.PauseOnFailure?.Invoke(board, outcome.Error!) == true)
                    {
                        matchWall.Stop();
                        try { await options.PauseGate(cancellationToken).ConfigureAwait(false); }
                        finally { matchWall.Start(); }
                        cancellationToken.ThrowIfCancellationRequested();
                        continue;
                    }

                    if (!outcome.IsVoid || options.VoidGate == null) break;

                    // Stopped across the question for the same reason as across the pause gate.
                    matchWall.Stop();
                    VoidDecision decision;
                    try { decision = await options.VoidGate(outcome, cancellationToken).ConfigureAwait(false); }
                    finally { matchWall.Start(); }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (decision != VoidDecision.Replay) break;
                }
                outcomes.Add(outcome);
                boardProgress?.Report(outcome);
                options.Watcher?.BoardFinished(outcome);
            }

            matchWall.Stop();
            return new MatchResult(outcomes, timing, matchWall.Elapsed)
            {
                Clocks = ClockSummary(openClocks, closedClocks, options),
            };
        }

        /// <summary>North/South share one clock, East/West the other.</summary>
        private static Dictionary<PbnPlayer, SeatClock> SideClocks(SeatClock ns, SeatClock ew) => new()
        {
            [PbnPlayer.N] = ns,
            [PbnPlayer.S] = ns,
            [PbnPlayer.E] = ew,
            [PbnPlayer.W] = ew,
        };

        /// <summary>
        /// The name of whoever sits at <paramref name="seat"/> in <paramref name="room"/>: the team's
        /// name, Home holding N/S in the Open room and E/W in the Closed one -- or, on a field table,
        /// the entrant at its seat and Home everywhere else. The one statement of the seating: the
        /// PBN's player tags and the Seat Robot API's <c>north</c>..<c>west</c> both read it.
        /// </summary>
        internal static string NameAt(string room, PbnPlayer seat, MatchOptions options)
        {
            if (options.EntrantSeat is PbnPlayer entrant)
                return seat == entrant ? options.Away.Name : options.Home.Name;
            bool homeIsNs = room == OpenRoom;
            bool nsSeat = seat is PbnPlayer.N or PbnPlayer.S;
            return homeIsNs == nsSeat ? options.Home.Name : options.Away.Name;
        }

        private static IReadOnlyDictionary<PbnPlayer, string> PlayerNames(string room, MatchOptions options)
            => PbnPlayerExtensions.AllPlayers.ToDictionary(seat => seat, seat => NameAt(room, seat, options));

        /// <summary>
        /// Why a board failed, as the void line and the pause name it. A request's timeout surfaces as a cancellation
        /// ("A task was canceled."), which says nothing; before 2026-12-11 it also ended the whole match as if someone
        /// had pressed Ctrl+C (DownTwo v Lia, board 255).
        /// </summary>
        internal static string FailureText(Exception ex, MatchOptions options) =>
            ex is OperationCanceledException
                ? $"a request got no answer within {options.RequestTimeout.TotalMinutes:0.#} min ({ex.Message})"
                : ex.Message;

        /// <summary>Cancels <paramref name="cts"/> unless it is already disposed (the match ended first).</summary>
        private static void CancelQuietly(CancellationTokenSource cts)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        /// <summary>One room's attempt at a board, under <see cref="MatchOptions.IndependentRooms"/>.</summary>
        private sealed record RoomAttempt(RoomResult? Result, string? Error, TimeSpan Wall);

        private static IEnumerable<SeatClock> AllClocks(params Dictionary<PbnPlayer, SeatClock>?[] rooms)
            => rooms.Where(r => r != null).SelectMany(r => r!.Values).Distinct();

        /// <summary>
        /// Each clock's session as the match left it, named by team and room, for the end-of-match
        /// line. Home holds N/S in the Open room and E/W in the Closed one.
        /// </summary>
        private static IReadOnlyList<MatchClockSummary> ClockSummary(
            Dictionary<PbnPlayer, SeatClock>? open, Dictionary<PbnPlayer, SeatClock>? closed, MatchOptions options)
        {
            var list = new List<MatchClockSummary>();
            if (open == null) return list;
            if (options.EntrantSeat is PbnPlayer entrant)
            {
                var c = open[entrant];
                list.Add(new MatchClockSummary(options.Away.Name, $"field table, {entrant}", c.SessionUsed, c.SessionLimit));
                return list;
            }
            list.Add(new MatchClockSummary(options.Home.Name, OpenRoom, open[PbnPlayer.N].SessionUsed, open[PbnPlayer.N].SessionLimit));
            list.Add(new MatchClockSummary(options.Away.Name, OpenRoom, open[PbnPlayer.E].SessionUsed, open[PbnPlayer.E].SessionLimit));
            if (closed != null && options.Duplicate)
            {
                list.Add(new MatchClockSummary(options.Home.Name, ClosedRoom, closed[PbnPlayer.E].SessionUsed, closed[PbnPlayer.E].SessionLimit));
                list.Add(new MatchClockSummary(options.Away.Name, ClosedRoom, closed[PbnPlayer.N].SessionUsed, closed[PbnPlayer.N].SessionLimit));
            }
            return list;
        }

        private static async Task<RoomResult> PlayRoomAsync(
            string room,
            MatchBoard board,
            IReadOnlyDictionary<PbnPlayer, ISeatRobot> seats,
            IReadOnlyDictionary<PbnPlayer, string> systems,
            IReadOnlyDictionary<PbnPlayer, SeatClock>? clocks,
            MatchOptions options,
            RobotTableArchive archive,
            IProgress<MatchDecision>? decisionProgress,
            CancellationToken cancellationToken)
        {
            var game = board.NewGame();
            var watcher = options.Watcher;
            var names = PlayerNames(room, options);
            watcher?.RoomStarting(room, board, names);
            // The table reports a bare RobotDecision; tag each one with the room on the way out.
            IProgress<RobotDecision>? tagged =
                decisionProgress == null && watcher == null ? null : new RoomTagged(room, decisionProgress, watcher);
            IProgress<RobotTrick>? tricks =
                watcher == null ? null : new WatchedTricks(room, watcher);
            var sw = Stopwatch.StartNew();
            RobotTableResult table;
            try
            {
                table = await RobotTableSession
                    .RunAsync(game, seats, systems, tagged, tricks, cancellationToken, archive,
                        // A field table records how Brill read the entrant's calls; a match does not.
                        recordBrillReadings: options.EntrantSeat != null,
                        clocks: clocks,
                        playerNames: names,
                        // The room goes with the players (spec section 3, "Players"); a field table is no room of a match.
                        room: options.EntrantSeat == null ? room : null)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The failed room's logs are the evidence for the void board, so they are
                // collected before the failure goes up.
                await CollectServiceLogsAsync(room, board, seats, options, archive, cancellationToken).ConfigureAwait(false);
                // The type is named unless it is one of ours with a message written to be read: a
                // framework exception's default text ("One of the identified items was in an
                // invalid format.") says nothing about where it came from.
                string reason = ex is InvalidOperationException or HttpRequestException or TimeoutException
                    ? ex.Message
                    : $"{ex.GetType().Name}: {ex.Message}";
                throw new InvalidOperationException($"Board {board.Number}, {room} room: {reason}", ex);
            }
            sw.Stop();

            if (options.Archive)
            {
                // Best effort, exactly as the page treats it: the board has been played and
                // scored, and a service that refuses the snapshot costs an archived PBN.
                await RobotTableArchiver.FileAsync(archive, game, table, seats, cancellationToken).ConfigureAwait(false);
            }

            await CollectServiceLogsAsync(room, board, seats, options, archive, cancellationToken).ConfigureAwait(false);

            var roomResult = new RoomResult(room, game, table, sw.Elapsed);
            watcher?.RoomFinished(roomResult);
            return roomResult;
        }

        /// <summary>
        /// Copies this room's logs for the board off every Brill.Service seat's server. The label is
        /// the one <see cref="RobotTableSession"/> sent on every request, so it names exactly the
        /// files those requests wrote.
        /// </summary>
        private static Task CollectServiceLogsAsync(
            string room,
            MatchBoard board,
            IReadOnlyDictionary<PbnPlayer, ISeatRobot> seats,
            MatchOptions options,
            RobotTableArchive archive,
            CancellationToken cancellationToken)
        {
            if (options.ServiceLogs == null) return Task.CompletedTask;
            var servers = seats.Values.OfType<BrillServiceSeatRobot>().Select(r => r.BaseUrl);
            return options.ServiceLogs.CollectAsync(room, board.Number, archive.LabelFor(board.Number), servers, cancellationToken);
        }

        /// <summary>Adds the room to each decision as it is reported.</summary>
        private sealed class RoomTagged : IProgress<RobotDecision>
        {
            private readonly string _room;
            private readonly IProgress<MatchDecision>? _outer;
            private readonly IMatchWatcher? _watcher;
            public RoomTagged(string room, IProgress<MatchDecision>? outer, IMatchWatcher? watcher)
            {
                _room = room; _outer = outer; _watcher = watcher;
            }
            public void Report(RobotDecision value)
            {
                var tagged = new MatchDecision(_room, value);
                _outer?.Report(tagged);
                _watcher?.Decision(tagged);
            }
        }

        /// <summary>Hands each completed trick to the watcher, with the room it was played in.</summary>
        private sealed class WatchedTricks : IProgress<RobotTrick>
        {
            private readonly string _room;
            private readonly IMatchWatcher _watcher;
            public WatchedTricks(string room, IMatchWatcher watcher) { _room = room; _watcher = watcher; }
            public void Report(RobotTrick value) => _watcher.Trick(_room, value);
        }

        /// <summary>
        /// The entrant's robot as the browser's seat loop presents it to the table: its calls are
        /// ALWAYS reported as external, whatever the robot is, because the loop sends
        /// <c>external=S</c> at every field table (<c>RobotAutoplay.EXTERNAL_SEATS</c>, since
        /// 2026-10-21; see <see cref="MatchOptions.EntrantSeat"/>). Until 2026-10-23 this said
        /// false -- the loop's old behaviour -- and the two paths sampled South differently: Daily
        /// IMP 2026-10-22 board 5, the five TM tables led S5 and every browser table DT, same
        /// auction. Does not own the robot -- the runner disposes it.
        /// </summary>
        private sealed class FieldTableEntrant : ISeatRobot, ISeatRobotBoardObserver
        {
            private readonly ISeatRobot _inner;
            public FieldTableEntrant(ISeatRobot inner) => _inner = inner;

            public string Name => _inner.Name;
            public string Transport => _inner.Transport;
            public bool IsExternal => true;

            public Task<SeatBidResult> GetBidAsync(SeatBidRequest request, CancellationToken cancellationToken)
                => _inner.GetBidAsync(request, cancellationToken);

            public Task<SeatCardResult> GetCardAsync(SeatCardRequest request, CancellationToken cancellationToken)
                => _inner.GetCardAsync(request, cancellationToken);

            public Task OnBoardCompletedAsync(SeatBoardCompletion completion, CancellationToken cancellationToken)
                => _inner is ISeatRobotBoardObserver observer
                    ? observer.OnBoardCompletedAsync(completion, cancellationToken)
                    : Task.CompletedTask;

            public Task OnCardPlayedAsync(SeatBoardCompletion playSoFar, CancellationToken cancellationToken)
                => _inner is ISeatRobotBoardObserver observer
                    ? observer.OnCardPlayedAsync(playSoFar, cancellationToken)
                    : Task.CompletedTask;

            public void Dispose() { }
        }

        /// <summary>
        /// North/South to <paramref name="ns"/>, East/West to <paramref name="ew"/>: each pair's
        /// first robot to North / East, its second to South / West.
        /// </summary>
        private static Dictionary<PbnPlayer, ISeatRobot> Seating(RobotPair ns, RobotPair ew) => new()
        {
            [PbnPlayer.N] = ns.First,
            [PbnPlayer.S] = ns.Second,
            [PbnPlayer.E] = ew.First,
            [PbnPlayer.W] = ew.Second,
        };

        private static Dictionary<PbnPlayer, string> Systems(TeamSpec ns, TeamSpec ew) => new()
        {
            [PbnPlayer.N] = ns.SystemName,
            [PbnPlayer.S] = ns.SystemName,
            [PbnPlayer.E] = ew.SystemName,
            [PbnPlayer.W] = ew.SystemName,
        };

        /// <summary>
        /// Timing is keyed by robot AND transport, not by robot alone: with the rooms split across
        /// two servers the same engine answers from two processes, and summing them would hide the
        /// very thing the split was made to show -- whether the second server is actually carrying
        /// its half.
        /// </summary>
        private static void Accumulate(Dictionary<RobotKey, RobotTiming> timing, RoomResult room)
        {
            foreach (var decision in room.Table.Decisions)
            {
                var key = new RobotKey(decision.RobotName, decision.Transport);
                if (!timing.TryGetValue(key, out var t))
                    timing[key] = t = new RobotTiming();
                t.Add(decision);
            }
        }
    }

    /// <summary>
    /// Takes a pause for rooms that run apart (<see cref="MatchOptions.IndependentRooms"/>) only once
    /// every room still playing is between boards (<see cref="MatchOptions.PauseRequested"/>).
    ///
    /// <para>A room that finds a pause asked for at its board boundary calls <see cref="HoldAsync"/>
    /// and parks. The FIRST to park waits for the rest, then calls the pause gate once for all of
    /// them and releases everyone when it returns; the others just wait for that release. A room
    /// that has played its last board (or failed) <see cref="Leave"/>s, so it never holds the
    /// others up. If the pause is withdrawn while the first is still waiting, everyone parked is
    /// released without one.</para>
    /// </summary>
    internal sealed class RoomPauseBarrier
    {
        private readonly object _lock = new();
        private int _active;
        private int _parked;
        private TaskCompletionSource _allParked = NewSignal();
        private TaskCompletionSource _released = NewSignal();

        /// <param name="rooms">The rooms that will call <see cref="HoldAsync"/> (two for a match).</param>
        public RoomPauseBarrier(int rooms) => _active = rooms;

        /// <summary>Called by a room at a board boundary while a pause is asked for: returns when the room may play on.</summary>
        public async Task HoldAsync(Func<CancellationToken, Task> pauseGate, Func<bool> pauseRequested, CancellationToken cancellationToken)
        {
            bool first;
            Task allParked, released;
            lock (_lock)
            {
                first = ++_parked == 1;
                allParked = _allParked.Task;
                released = _released.Task;
                if (_parked >= _active) _allParked.TrySetResult();
            }
            if (!first)
            {
                await released.WaitAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            try
            {
                // The other rooms are finishing the boards they are playing. Withdrawn meanwhile: no pause.
                while (!allParked.IsCompleted)
                {
                    if (!pauseRequested()) return;
                    await Task.WhenAny(allParked, Task.Delay(500, cancellationToken)).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                await pauseGate(cancellationToken).ConfigureAwait(false);
            }
            finally { Release(); }
        }

        /// <summary>A room with no boards left: the pause no longer waits for it.</summary>
        public void Leave()
        {
            lock (_lock)
            {
                _active--;
                if (_parked > 0 && _parked >= _active) _allParked.TrySetResult();
            }
        }

        private void Release()
        {
            lock (_lock)
            {
                _parked = 0;
                var released = _released;
                _released = NewSignal();
                _allParked = NewSignal();
                released.TrySetResult();
            }
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
