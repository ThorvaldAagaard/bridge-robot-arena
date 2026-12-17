using Abra.Pbn;

namespace SeatApi
{
    /// <summary>
    /// One seat's decision-maker at a table with no Table Manager. The Robot Table page owns
    /// four of these and drives them itself, so a board is bid and played entirely inside the
    /// app -- no TM protocol, no tournament, no scoresheet.
    ///
    /// Two implementations ship today: <see cref="BrillDirectSeatRobot"/> (in-process, needs no
    /// server) and <see cref="BrillServiceSeatRobot"/> (HTTP to Brill.Service). A foreign robot
    /// -- BEN, Lia -- is a third implementation and nothing else changes: everything a seat
    /// needs to decide is on the request, and <see cref="Services.RobotTableSession"/> never
    /// learns which kind a seat holds.
    ///
    /// The requests deliberately carry only what a real client at the table would see (own hand,
    /// dummy once faced, the calls and cards so far). The one exception is documented on
    /// <see cref="SeatCardRequest.Game"/>.
    /// </summary>
    public interface ISeatRobot : IDisposable
    {
        /// <summary>Shown in the seat picker and against every decision in the log.</summary>
        string Name { get; }

        /// <summary>How this robot is reached ("in-process", a base URL). Logged so a mixed table reads clearly.</summary>
        string Transport { get; }

        /// <summary>
        /// True for a FOREIGN engine -- one whose calls Brill did not make under its own rules.
        /// Such a call is recorded <see cref="Abra.Pbn.BidOrigin.External"/>, which makes
        /// the meaning we inferred for it SOFT in the sampler (DealFinder relaxes its HCP min
        /// first when the 40-point budget over-commits). A Brill seat is Brill whether it is
        /// reached in-process or over HTTP, so both shipping robots leave this false.
        /// </summary>
        bool IsExternal => false;

        Task<SeatBidResult> GetBidAsync(SeatBidRequest request, CancellationToken cancellationToken);

        Task<SeatCardResult> GetCardAsync(SeatCardRequest request, CancellationToken cancellationToken);
    }

    /// <summary>What a seat is told when it is its turn to call.</summary>
    public sealed record SeatBidRequest
    {
        /// <summary>The seat to bid. Equals dealer + Auction.Count, mod 4.</summary>
        public required PbnPlayer Seat { get; init; }

        public required PbnPlayer Dealer { get; init; }

        public required PbnVulnerability Vulnerability { get; init; }

        /// <summary>This seat's OWN hand, PBN order "S.H.D.C". No other hand is supplied.</summary>
        public required string Hand { get; init; }

        /// <summary>Calls so far as PBN tokens ("1S", "Pass", "X", "XX"), dealer first.</summary>
        public required IReadOnlyList<string> Auction { get; init; }

        /// <summary>
        /// What each of those calls was ANNOUNCED to mean, parallel to <see cref="Auction"/> and null where the
        /// robot gave no text. This is the alert an opponent would hear at the table, and Brill reads an
        /// opposing call it has no rule for through it -- so dropping it makes a foreign engine's conventional
        /// 2C read as natural clubs. May be shorter than <see cref="Auction"/>; entries past its end are
        /// unknown, not empty.
        /// </summary>
        public IReadOnlyList<string?> AuctionExplanations { get; init; } = Array.Empty<string?>();

        /// <summary>
        /// True at the index of every call a FOREIGN engine made -- see
        /// <see cref="ISeatRobot.IsExternal"/>. Parallel to <see cref="Auction"/>.
        /// </summary>
        public IReadOnlyList<bool> AuctionIsExternal { get; init; } = Array.Empty<bool>();

        /// <summary>
        /// The table's setting for PARTNER's explanations. False (the default) sends a seat only
        /// its opponents' explanations: partner's are unauthorised information. True is for a
        /// table whose conditions of contest permit the exchange -- partner's explanations are
        /// then sent as well, with <c>partnerMeanings=true</c> so the receiving engine knows it is
        /// allowed to use them.
        /// </summary>
        public bool IncludePartnerMeanings { get; init; }

        /// <summary>
        /// Ask a Brill seat for its reading of every earlier call (<see cref="SeatBidResult.Readings"/>).
        /// Set by a table that records them beside a foreign seat's announcements; other seats ignore it.
        /// </summary>
        public bool IncludeReadings { get; init; }

        public string BoardNumber { get; init; } = "1";

        /// <summary>
        /// The deciding seat's clock as it stands before this request, or null when the table keeps
        /// no time. A Seat Robot API robot sends it as the spec's time parameters (section 3, "Time").
        /// </summary>
        public SeatClockReading? Clock { get; init; }

        /// <summary>The bidding system this robot's side plays.</summary>
        public required string SystemName { get; init; }

        /// <summary>
        /// What this robot assumes the opponents play. Brill reads the auction through both
        /// sides' systems, so it needs a name for theirs; a foreign robot may ignore it.
        /// </summary>
        public required string OpponentSystemName { get; init; }

        /// <inheritdoc cref="SeatCardRequest.PbnLabel"/>
        public string? PbnLabel { get; init; }

        /// <inheritdoc cref="SeatCardRequest.EventName"/>
        public string? EventName { get; init; }

        /// <summary>
        /// Who sits in each seat -- the engine or team name the match's PBN gives as
        /// [North]/[East]/[South]/[West] -- or null when the table does not say. A Seat Robot API robot sends it
        /// as <c>north</c>/<c>east</c>/<c>south</c>/<c>west</c>, with <see cref="EventName"/> as <c>event</c>,
        /// to a server whose <c>GET /</c> advertises <c>"players": true</c> (the Seat Robot API section 3,
        /// "Players").
        /// </summary>
        public IReadOnlyDictionary<PbnPlayer, string>? PlayerNames { get; init; }

        /// <summary>
        /// The room of a teams match this board is played in ("Open" or "Closed"), or null when the table is not
        /// one room of a match (a field table, the Robot Table page). Sent with the players as <c>room</c> (the
        /// Seat Robot API section 3, "Players").
        /// </summary>
        public string? Room { get; init; }

        public string AuctionDashed => string.Join("-", Auction);
    }

    /// <summary>
    /// One robot's answer to "your call?". <paramref name="Alert"/> is the alertable/artificial
    /// flag the seat itself raised; it is separate from <paramref name="Explanation"/> because a
    /// natural call may still carry text, and an artificial one may arrive with none.
    /// <paramref name="Readings"/> is how a Brill seat read each EARLIER call, index-aligned with
    /// the request's auction; null from a seat that does not say (every foreign engine).
    /// </summary>
    public sealed record SeatBidResult(
        string Bid,
        string? Explanation,
        IReadOnlyList<string> Log,
        TimeSpan Elapsed,
        bool Alert = false,
        IReadOnlyList<string?>? Readings = null);

    /// <summary>What a seat is told when a card is due from it.</summary>
    public sealed record SeatCardRequest
    {
        /// <summary>The seat the card comes FROM. This is the hand the card is taken out of.</summary>
        public required PbnPlayer Seat { get; init; }

        /// <summary>
        /// The seat that CHOOSES it. Equals <see cref="Seat"/> except for dummy's cards, which
        /// declarer chooses -- so a table of four different robots asks declarer's robot for
        /// them, as at a real table.
        /// </summary>
        public required PbnPlayer Decider { get; init; }

        public required PbnPlayer Dealer { get; init; }

        public required PbnVulnerability Vulnerability { get; init; }

        public required PbnContract Contract { get; init; }

        /// <summary>Calls as PBN tokens, dealer first -- the robot's only source of auction inference.</summary>
        public required IReadOnlyList<string> Auction { get; init; }

        /// <summary>
        /// The announced meaning of each call, parallel to <see cref="Auction"/>. Cardplay reads
        /// it too: the constraints every sampled deal is drawn from come from replaying this
        /// auction, so an opposing convention explained during the bidding must still be
        /// explained when the sampler replays it. See <see cref="SeatBidRequest.AuctionExplanations"/>.
        /// </summary>
        public IReadOnlyList<string?> AuctionExplanations { get; init; } = Array.Empty<string?>();

        /// <summary>True at the index of every call a FOREIGN engine made.</summary>
        public IReadOnlyList<bool> AuctionIsExternal { get; init; } = Array.Empty<bool>();

        /// <inheritdoc cref="SeatBidRequest.IncludePartnerMeanings"/>
        public bool IncludePartnerMeanings { get; init; }

        /// <summary>Every card played so far this deal, in play order.</summary>
        public required IReadOnlyList<PbnCard> CardsPlayed { get; init; }

        /// <summary>
        /// The seat each of <see cref="CardsPlayed"/> came from, parallel to it. The table already
        /// knows this; a robot that replays the play to an engine one card at a time
        /// (<see cref="TableManagerSeatRobot"/>) would otherwise have to re-derive every trick's
        /// winner to know whose card is whose. Empty from a table that does not supply it.
        /// </summary>
        public IReadOnlyList<PbnPlayer> CardSeats { get; init; } = Array.Empty<PbnPlayer>();

        /// <summary>Declarer-perspective score by tricks taken, index 0..13.</summary>
        public required IReadOnlyList<int> ScoreByTricksTaken { get; init; }

        /// <summary>
        /// The DECIDER's original 13 cards, PBN order. For dummy's turn this is declarer's hand,
        /// matching the /play convention (sending dummy's cards in both hand and dummy starves
        /// the deal finder of samples).
        /// </summary>
        public required string Hand { get; init; }

        /// <summary>Dummy's original 13 cards once faced, else null.</summary>
        public string? Dummy { get; init; }

        public string BoardNumber { get; init; } = "1";

        /// <inheritdoc cref="SeatBidRequest.Clock"/>
        public SeatClockReading? Clock { get; init; }

        public required string SystemName { get; init; }

        public required string OpponentSystemName { get; init; }

        /// <summary>
        /// The full game, all four hands. Supplied because Brill's
        /// <c>IPlayEngine.FindBestCardAsync</c> takes a <see cref="PbnGame"/> -- exactly how
        /// /autoplay drives it. The engine reasons from auction-derived constraints through
        /// BiddingEngineProxy rather than from the hands it cannot see, so this is not a peek;
        /// it is the shape of the local API. A robot that talks over a wire must ignore it and
        /// use <see cref="Hand"/> / <see cref="Dummy"/>.
        /// </summary>
        public required PbnGame Game { get; init; }

        /// <summary>
        /// The filename this board is archived under by a robot reached over HTTP
        /// ("RobotTable_20260909-1002_b5"), or null when the session is not being archived.
        ///
        /// Brill.Service files both the play-decision log and -- once the position reaches the
        /// last trick -- a PBN snapshot under it. Without one it falls back to the bare board
        /// number, which is not an identity: the snapshot lands in the archive as "5.pbn" with
        /// no [Event], shown as a nameless one-board challenge, and the next session's board 5
        /// overwrites it. With one, the session's boards group exactly as a challenge's do, and
        /// the end-of-board finalize (<see cref="Services.RobotTableArchiver"/>) rewrites the
        /// same filename with the complete deal.
        /// </summary>
        public string? PbnLabel { get; init; }

        /// <summary>
        /// The [Event] the archived board carries -- the heading its group is shown under. Null
        /// when the session is not being archived.
        /// </summary>
        public string? EventName { get; init; }

        /// <inheritdoc cref="SeatBidRequest.PlayerNames"/>
        public IReadOnlyDictionary<PbnPlayer, string>? PlayerNames { get; init; }

        /// <inheritdoc cref="SeatBidRequest.Room"/>
        public string? Room { get; init; }

        public bool IsOpeningLead => CardsPlayed.Count == 0;

        public string AuctionDashed => string.Join("-", Auction);
    }

    public sealed record SeatCardResult(
        PbnCard Card,
        double Score,
        IReadOnlyList<string> Log,
        TimeSpan Elapsed);

    /// <summary>
    /// One clock's state as a request is sent: the Seat Robot API's time parameters (spec section 3,
    /// "Time"). "Used" counts only requests already answered, never the one being asked.
    /// </summary>
    public sealed record SeatClockReading(
        TimeSpan BoardLimit, TimeSpan BoardUsed, TimeSpan SessionLimit, TimeSpan SessionUsed, int SessionBoardsLeft)
    {
        /// <summary>The five parameters as "name=value", whole milliseconds.</summary>
        public IEnumerable<string> QueryParams()
        {
            yield return $"boardTimeLimitMs={Ms(BoardLimit)}";
            yield return $"boardTimeUsedMs={Ms(BoardUsed)}";
            yield return $"sessionTimeLimitMs={Ms(SessionLimit)}";
            yield return $"sessionTimeUsedMs={Ms(SessionUsed)}";
            yield return $"sessionBoardsLeft={SessionBoardsLeft}";
        }

        private static long Ms(TimeSpan t) => (long)Math.Round(t.TotalMilliseconds);
    }

    /// <summary>
    /// A chess clock for one side: both seats of a team in one room, or on a field table the entrant
    /// and our robot beside it. Time is per partnership, never per seat -- declarer plays dummy's
    /// cards on it and the opening leader may need far more than its partner.
    /// <see cref="Services.RobotTableSession"/> charges it with each answer's <c>Elapsed</c> and
    /// reads it into every request; the table's owner commits a board once that board COUNTS.
    ///
    /// <para>A board that goes void is replayed or dropped, so what it cost is not carried: the
    /// next <see cref="BeginBoard"/> discards it. The same rule the daily's browser runner keeps.</para>
    ///
    /// <para>Advisory: nothing here stops an engine that runs over. Thread-safe, because the two
    /// rooms of a match may run at once -- although each room has its own clocks.</para>
    /// </summary>
    public sealed class SeatClock
    {
        private readonly object _lock = new();
        private TimeSpan _committed;
        private TimeSpan _board;
        private int _boardsDone;

        /// <param name="perBoard">This clock's time per board.</param>
        /// <param name="boards">Boards in the session.</param>
        public SeatClock(TimeSpan perBoard, int boards)
        {
            if (perBoard <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(perBoard));
            if (boards < 1) throw new ArgumentOutOfRangeException(nameof(boards));
            PerBoard = perBoard;
            Boards = boards;
        }

        public TimeSpan PerBoard { get; }
        public int Boards { get; }
        public TimeSpan SessionLimit => PerBoard * Boards;

        /// <summary>The time of the boards committed so far.</summary>
        public TimeSpan SessionUsed { get { lock (_lock) return _committed; } }

        /// <summary>Starts a board: whatever an unfinished attempt charged is dropped.</summary>
        public void BeginBoard() { lock (_lock) _board = TimeSpan.Zero; }

        public void Charge(TimeSpan elapsed) { lock (_lock) _board += elapsed; }

        /// <summary>The board counts: its time joins the session's.</summary>
        public void CommitBoard()
        {
            lock (_lock)
            {
                _committed += _board;
                _board = TimeSpan.Zero;
                _boardsDone++;
            }
        }

        public SeatClockReading Read()
        {
            lock (_lock)
                return new SeatClockReading(PerBoard, _board, SessionLimit, _committed + _board,
                    Math.Max(1, Boards - _boardsDone));
        }
    }

    /// <summary>
    /// Implemented by a robot that has to be told when a board is OVER. The table calls it once per
    /// robot -- not once per seat -- after the last card or the final pass, before the next board.
    ///
    /// <para>A stateless robot needs nothing of the kind: every request carries the whole position.
    /// A robot that replays the table to a STATEFUL engine does. Dummy's engine is never asked
    /// anything during the play (declarer chooses dummy's cards), and nobody is asked after the last
    /// card, so without this the engine would still be sitting inside the last trick when the next
    /// deal arrived. <see cref="TableManagerSeatRobot"/> walks each engine to the end of the board
    /// here.</para>
    ///
    /// <para>Not called for a board that failed half-way. A robot must cope with the next board
    /// arriving while it is still inside the old one.</para>
    /// </summary>
    public interface ISeatRobotBoardObserver
    {
        Task OnBoardCompletedAsync(SeatBoardCompletion completion, CancellationToken cancellationToken);

        /// <summary>
        /// Called once per robot after EVERY card, with the play so far, so a stateful engine that is
        /// not being asked anything (dummy's) can be kept in step as at a real table. Not a peek: the
        /// <see cref="SeatBoardCompletion.Game"/> carries all four hands, and a robot must use it only
        /// for what its seats can see (dummy's hand, after the opening lead).
        ///
        /// <para>BBA gives up on a board when no card reaches it for ~85 seconds (measured
        /// 2026-10-11: answered after 80 s idle, never after 90 s) and stays silent for the rest of
        /// it. Dummy's engine used to be walked only at the end of the board, two minutes or more
        /// after the opening lead, so every board BBA was dummy on in a slow match went void.</para>
        /// </summary>
        Task OnCardPlayedAsync(SeatBoardCompletion playSoFar, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    /// Everything that happened on a finished board, as the table recorded it -- or, for
    /// <see cref="ISeatRobotBoardObserver.OnCardPlayedAsync"/>, the board so far.
    /// </summary>
    public sealed record SeatBoardCompletion
    {
        /// <summary>The board with all four hands. The play is over, so nothing here is a peek.</summary>
        public required PbnGame Game { get; init; }

        public required string BoardNumber { get; init; }

        public required PbnPlayer Dealer { get; init; }

        public required PbnVulnerability Vulnerability { get; init; }

        /// <summary>Every call as a PBN token, dealer first.</summary>
        public required IReadOnlyList<string> Auction { get; init; }

        /// <summary>What each call was announced to mean, parallel to <see cref="Auction"/>.</summary>
        public required IReadOnlyList<string?> AuctionExplanations { get; init; }

        /// <summary>Null when the board was passed out.</summary>
        public required PbnContract? Contract { get; init; }

        /// <summary>Every card in play order; empty for a passed-out board.</summary>
        public required IReadOnlyList<PbnCard> CardsPlayed { get; init; }

        /// <summary>The seat each card came from, parallel to <see cref="CardsPlayed"/>.</summary>
        public required IReadOnlyList<PbnPlayer> CardSeats { get; init; }
    }
}
