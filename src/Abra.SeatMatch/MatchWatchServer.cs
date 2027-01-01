using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Abra.SeatMatch;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// A live view of a match, served over HTTP (<c>--watch &lt;port&gt;</c>): both tables, every call
    /// and card as it is made, and the running scoresheet. Made to be a browser source in OBS (for a
    /// Twitch/YouTube stream) or simply opened in a browser beside the console.
    ///
    /// <para><b>Endpoints.</b> <c>/</c> is the page (an embedded, self-contained HTML file -- no CDN,
    /// so a stream does not depend on the internet); <c>/events</c> is a Server-Sent Events stream
    /// that pushes the WHOLE state on every change; <c>/state</c> is the same state once, as JSON.
    /// Whole-state pushes rather than deltas: a viewer that joins mid-board, or drops and
    /// reconnects, is correct on its first message, and a state is a few KB.</para>
    ///
    /// <para><b>Published to a stream host</b> (<c>--publish &lt;url&gt;</c>): every state is also POSTed
    /// to <c>Abra.LiveHost</c>, which serves the public page and outlives the match -- see
    /// <see cref="LivePublisher"/>. Either half may be used alone: <c>--publish</c> without
    /// <c>--watch</c> opens no port here.</para>
    ///
    /// <para><b>Never slows the match on its own.</b> Every <see cref="IMatchWatcher"/> call
    /// updates the state under a lock and hands a serialised snapshot to each viewer's
    /// one-slot channel (newest wins), so a slow or stalled viewer skips states instead of
    /// holding up an engine. The only deliberate delay is the pace (<see cref="PaceMs"/>, <see cref="PaceFile"/>).</para>
    /// </summary>
    public sealed class MatchWatchServer : IMatchWatcher, IDisposable
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        private readonly object _gate = new();
        private readonly MatchView _state;
        private readonly Dictionary<string, RoomTracker> _rooms = new();
        private readonly Dictionary<(string Room, string Board), RoomResultView> _finished = new();
        // Each room's thinking time per side on a board it has finished, until the board is scored.
        private readonly Dictionary<(string Room, string Board), (long Home, long Away)> _boardTimes = new();
        // The clocks over the boards scored (both rooms done), carried in from a resumed run: what ClockFile holds.
        private readonly Dictionary<string, RoomClockView> _committed = new();

        /// <summary>
        /// Written after every scored board: each room's clocks over the scored boards
        /// (<c>&lt;out&gt;.clocks.json</c>), so a resumed run (<see cref="CarryClocks"/>) shows the
        /// whole match's thinking time and not only its own. Null: not written.
        /// </summary>
        public string? ClockFile { get; init; }
        private readonly List<Channel<string>> _viewers = new();
        private readonly HttpListener? _listener;
        private readonly LivePublisher? _publisher;
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[] _page;
        private string _snapshot = "{}";

        /// <summary>The URL the page is served at, for the console header; null when not serving (<c>--publish</c> only).</summary>
        public string? Url { get; }

        /// <summary>Where every state is posted (<c>--publish</c>); null when not publishing.</summary>
        public string? PublishUrl => _publisher?.Endpoint.ToString();

        /// <summary>
        /// True when the page is reachable from other machines too (<c>http://+:port/</c>), which
        /// needs an elevated process or a URL reservation:
        /// <c>netsh http add urlacl url=http://+:PORT/ user=Everyone</c>. False: this machine only.
        /// </summary>
        public bool ListensOnNetwork { get; }

        /// <summary>
        /// Minimum time between two decisions in one room, in milliseconds, so a fast engine's play
        /// can be followed on a stream. A true minimum: the engine's thinking counts towards it, so a
        /// decision that took longer than the pace is shown at once. 0 = no pacing. The board's result is held for ten times this
        /// before the next board starts. Wall-clock only: a seat's thinking time is what its engine
        /// reported, so pacing is never charged to a clock.
        /// </summary>
        public int PaceMs { get => _paceMs; init => _paceMs = value; }
        private volatile int _paceMs;

        /// <summary>
        /// <c>--pace-file</c>: a file holding the pace in milliseconds, re-read (at most once a second) while the
        /// match plays, so the pace can be changed without a restart (Match Control's pace box writes it). A missing,
        /// empty or unreadable file leaves the pace as it was; the value is clamped to 0-60000.
        /// </summary>
        public string? PaceFile { get; init; }

        /// <summary>
        /// <c>--on-air-file</c>: the match is posted to the stream host (<c>--publish</c>), and paced for viewers,
        /// only while this file exists -- Match Control creates it to put a match that is already playing on the
        /// live page when the streamed match ends first, and deletes it to take the match off again. Every post is
        /// the whole state, so the page catches up at the first post on air. Off air the match runs at full speed.
        /// Null = always on air. A local viewer (<c>--watch</c>) is served either way.
        /// </summary>
        public string? OnAirFile { get; }
        private long _onAirReadAt = long.MinValue / 2;   // see _paceReadAt
        private bool _onAir;

        /// <summary>Whether the match is on air now (<see cref="OnAirFile"/>, re-read at most once a second).</summary>
        private bool OnAir()
        {
            if (OnAirFile == null) return true;
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _onAirReadAt) < 1000) return _onAir;
            Interlocked.Exchange(ref _onAirReadAt, now);
            bool on = File.Exists(OnAirFile);
            if (on != _onAir) Console.WriteLine(on ? "  On air: the match is posted to the live page from now on" : "  Off air: no longer posted to the live page");
            _onAir = on;
            return on;
        }

        private long _paceReadAt = long.MinValue / 2;   // not MinValue: now - MinValue overflows to negative, and the file was never read
        private DateTime _paceStamp;

        /// <summary>The pace now: <see cref="PaceMs"/>, or <see cref="PaceFile"/>'s value once it has been written.</summary>
        private int CurrentPace()
        {
            if (!OnAir()) return 0;   // nobody is watching: full speed
            if (PaceFile == null) return _paceMs;
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _paceReadAt) < 1000) return _paceMs;
            Interlocked.Exchange(ref _paceReadAt, now);
            try
            {
                var stamp = File.GetLastWriteTimeUtc(PaceFile);   // 1601 for a missing file
                if (stamp != _paceStamp && File.Exists(PaceFile))
                {
                    _paceStamp = stamp;
                    if (int.TryParse(File.ReadAllText(PaceFile).Trim(), out int ms))
                    {
                        ms = Math.Clamp(ms, 0, 60000);
                        if (ms != _paceMs) Console.WriteLine($"  Pace: {ms} ms per decision (from {PaceFile})");
                        _paceMs = ms;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* being written: next second */ }
            return _paceMs;
        }

        /// <summary>
        /// Waits <paramref name="factor"/> times the pace, in short steps that re-read it, so a pace lowered during a
        /// long wait (the result held at the end of a board) takes effect at once rather than after the old wait.
        /// <paramref name="alreadyMs"/> has passed already and counts towards the wait.
        /// </summary>
        private void PaceWait(int factor, long alreadyMs = 0)
        {
            var since = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                long left = (long)CurrentPace() * factor - alreadyMs - since.ElapsedMilliseconds;
                if (left <= 0) return;
                Thread.Sleep((int)Math.Min(left, 250));
            }
        }

        /// <summary>IMPs each team brought into the match (<c>--carry-over</c>), shown with the score and counted in it.</summary>
        public decimal CarryHome { get => _state.CarryHome; init => _state.CarryHome = value; }
        public decimal CarryAway { get => _state.CarryAway; init => _state.CarryAway = value; }

        /// <summary>A line over the match on the page (<c>--watch-title</c>), e.g. "Robot Round Robin · Match 3 of 10".</summary>
        public string? Title { get => _state.Title; init => _state.Title = value; }

        /// <summary>
        /// A page about the match's event (<c>--watch-link</c>), e.g. a teams tournament's knockout on the site:
        /// the page links to it from the result card and the footer. Null = no link.
        /// </summary>
        public string? Link { get => _state.Link; init => _state.Link = value; }
        /// <summary>The text of <see cref="Link"/> (<c>--watch-link-text</c>).</summary>
        public string? LinkText { get => _state.LinkText; init => _state.LinkText = value; }

        /// <summary>
        /// Each side's thinking time per board (<c>--time-per-board</c>), the clock every seat is sent:
        /// the page shows each room's clocks against it. Null = no time control.
        /// </summary>
        public TimeSpan? TimePerBoard
        {
            get => _state.TimePerBoardMs is long ms ? TimeSpan.FromMilliseconds(ms) : null;
            init => _state.TimePerBoardMs = value is TimeSpan t && t > TimeSpan.Zero ? (long)t.TotalMilliseconds : null;
        }

        /// <summary>
        /// Board numbers as the page shows them (<c>--watch-board-from</c>): generated board 90100585 is
        /// "1" in a round robin. Null = the real numbers. Display only -- the PBN keeps the real ones.
        /// </summary>
        public IReadOnlyDictionary<string, string>? BoardLabels { get; init; }

        /// <summary>
        /// A field table scored against a field (SeatMatch --field-scoring): each row shows the board's figure and
        /// the page the table's standing. Scored by the caller before each board is reported here; read only.
        /// </summary>
        public FieldScoring.FieldTable? Field { get; init; }
        /// <summary>Each board's deal by its number, for <see cref="Field"/>.</summary>
        public IReadOnlyDictionary<string, string>? BoardDeals { get; init; }

        /// <summary>The figure <see cref="Field"/> gave a board; null without a field or a figure.</summary>
        private double? FieldPointsOf(string number) =>
            Field != null && BoardDeals != null && BoardDeals.TryGetValue(number, out var deal) ? Field.PointsOf(deal) : null;

        /// <summary>
        /// The field's tables on a board, for the page's board view: each one's result and what this table won or lost
        /// against it. Null without a field.
        /// </summary>
        private List<FieldTableView>? FieldTablesOf(string number, int nsScore)
        {
            if (Field == null || BoardDeals == null || !BoardDeals.TryGetValue(number, out var deal)) return null;
            var tables = Field.Tables(deal, nsScore);
            return tables.Count == 0 ? null : tables.Select(t => new FieldTableView
            {
                Entrant = t.Entrant,
                Result = new RoomResultView { Contract = ContractOf(t.Contract, t.Declarer), Tricks = t.Tricks ?? 0, NsScore = t.NsScore },
                Versus = t.Versus,
            }).ToList();
        }

        /// <summary>A PBN contract ("4S", "3NTX") and declarer as the page shows it; null when passed out or unreadable.</summary>
        private static ContractView? ContractOf(string? contract, string? declarer)
        {
            var m = contract == null ? null : System.Text.RegularExpressions.Regex.Match(contract.Trim(), @"^([1-7])(NT|N|S|H|D|C)(X{0,2})$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m is { Success: true }
                ? new ContractView { Level = m.Groups[1].Value[0] - '0', Strain = m.Groups[2].Value[..1].ToUpperInvariant(), Doubled = m.Groups[3].Value.ToUpperInvariant(), Declarer = declarer?.Trim() ?? "" }
                : null;
        }

        /// <summary>The table's standing against the field, into the state. Caller holds <c>_gate</c>.</summary>
        private void UpdateField()
        {
            if (Field == null) return;
            var f = Field.Field;
            var s = Field.Standing();
            _state.Field = new FieldView
            {
                Method = f.Method,
                Event = f.Event,
                Entrants = f.Complete.Count,
                Figure = s.Figure,
                Text = s.FigureText,
                Played = s.Played,
                Boards = s.Boards,
                Finished = s.Finished,
                Rank = s.Rank,
                Of = s.Of,
            };
        }

        private string Label(string number) => BoardLabels != null && BoardLabels.TryGetValue(number, out var label) ? label : number;

        /// <summary>A result file larger than this is offered by path only, not carried in the page's state.</summary>
        private const long MaxEmbeddedPbnBytes = 8 * 1024 * 1024;

        /// <param name="port">Serve the page on this port; null = no listener here.</param>
        /// <param name="publishUrl">A <c>Abra.LiveHost</c> to post every state to; null = none.</param>
        /// <param name="matchId">
        /// The match's id on the live host (<c>--match-id</c>: Match Control's job id, which also names it in the past
        /// matches); null = a random one. Set here, not later, so the host never sees the match under two ids.
        /// </param>
        /// <param name="onAirFile">See <see cref="OnAirFile"/>; a constructor argument, not an init, because the
        /// opening state is published here and must already be held back when the match is off air.</param>
        public MatchWatchServer(int? port, string? publishUrl, string homeName, string awayName, int boardCount, bool duplicate,
                                string? matchId = null, string? onAirFile = null)
        {
            OnAirFile = string.IsNullOrWhiteSpace(onAirFile) ? null : onAirFile;
            _state = new MatchView
            {
                MatchId = string.IsNullOrEmpty(matchId) ? Guid.NewGuid().ToString("N") : matchId,
                Version = BuildStamp(),
                Home = homeName,
                Away = awayName,
                BoardsTotal = boardCount,
                Duplicate = duplicate,
                Status = "Starting the engines...",
            };
            _page = LoadPage();
            if (publishUrl != null) _publisher = new LivePublisher(publishUrl, OnAirFile == null ? null : OnAir);
            if (port is not int listenPort)
            {
                Publish();
                return;
            }

            // Every interface first (another PC on the network, or OBS on a streaming machine), which
            // needs a URL reservation or an elevated process; loopback when that is refused.
            // A failed Start can leave the listener disposed, so each attempt gets a fresh one.
            HttpListener? listener = null;
            foreach (var prefix in new[] { $"http://+:{listenPort}/", $"http://localhost:{listenPort}/" })
            {
                var attempt = new HttpListener();
                try
                {
                    attempt.Prefixes.Add(prefix);
                    attempt.Start();
                    listener = attempt;
                    ListensOnNetwork = prefix.Contains('+');
                    break;
                }
                catch (HttpListenerException ex)
                {
                    try { attempt.Close(); } catch { }
                    if (!prefix.Contains('+'))
                        throw new InvalidOperationException($"--watch: could not listen on port {listenPort}: {ex.Message}", ex);
                    // Access denied without a URL reservation: fall back to loopback.
                }
            }
            _listener = listener!;
            Url = $"http://localhost:{listenPort}/";
            Publish();
            _ = Task.Run(AcceptLoopAsync);
        }

        /// <summary>The state as last serialised: what the page and the live host were last sent.</summary>
        internal string Snapshot { get { lock (_gate) return _snapshot; } }

        /// <summary>Replaces the random match id (<c>--past-state --match-id</c>: the same id every time it is filed).</summary>
        internal void SetMatchId(string id)
        {
            lock (_gate)
            {
                _state.MatchId = id;
                Publish();
            }
        }

        /// <summary>Boards already played by a resumed run, so the scoreboard starts where the match is.</summary>
        internal void CarriedOver(int boards, int homeImps, int awayImps, IReadOnlyList<CarriedBoard>? carried = null)
        {
            lock (_gate)
            {
                _state.CarriedBoards = boards;
                _state.HomeImps += homeImps;
                _state.AwayImps += awayImps;
                // Their rows too, so the scoresheet shows the whole match and not only this run's boards.
                // Marked carried: the page already counts them through CarriedBoards.
                if (carried != null)
                    _state.Rows.InsertRange(0, carried.Select(b => new ScoreRow
                    {
                        Board = Label(b.Number),
                        Open = b.Open == null ? null : CarriedResult(b.Open),
                        Closed = b.Closed == null ? null : CarriedResult(b.Closed),
                        HomeImps = b.HomeImps,
                        Field = FieldPointsOf(b.Number),
                        FieldTables = FieldTablesOf(b.Number, b.OpenNs),
                        Carried = true,
                    }));
                UpdateField();
                Publish();
            }
        }

        /// <summary>A carried room's result from its PBN tags ("4SX" by "N", 9 tricks).</summary>
        private static RoomResultView CarriedResult(CarriedRoom room)
        {
            var m = room.Contract == null ? null : System.Text.RegularExpressions.Regex.Match(room.Contract, @"^([1-7])(NT|N|S|H|D|C)(X{0,2})$");
            return new RoomResultView
            {
                Contract = m is { Success: true }
                    ? new ContractView
                    {
                        Level = m.Groups[1].Value[0] - '0',
                        Strain = m.Groups[2].Value[..1],
                        Doubled = m.Groups[3].Value,
                        Declarer = room.Declarer ?? "",
                    }
                    : null,
                Tricks = room.Tricks ?? 0,
                NsScore = room.NsScore,
                Handviewer = room.Handviewer,
            };
        }

        /// <summary>
        /// The match is held between boards (--pause-file) or carries on again. The page pops up a
        /// "match paused" notice, so a viewer does not take a quiet table for a stalled stream.
        /// </summary>
        /// <summary>
        /// Each team's build as its servers named it (GET /), shown under the team's name on the page.
        /// Null = not known (a Table Manager team, or a server that does not say).
        /// </summary>
        public void SetBuilds(string? home, string? away)
        {
            lock (_gate)
            {
                _state.HomeBuild = home;
                _state.AwayBuild = away;
                Publish();
            }
        }

        /// <summary>
        /// The card each team plays, shown under the team's name beside the build, and the card it reads its opponents
        /// with, shown when the match has finished. Null = not named.
        /// </summary>
        public void SetCards(string? home, string? away, string? homeReads = null, string? awayReads = null)
        {
            lock (_gate)
            {
                _state.HomeCard = home;
                _state.AwayCard = away;
                _state.HomeReads = homeReads;
                _state.AwayReads = awayReads;
                Publish();
            }
        }

        /// <summary>The match was played before and is shown from its file; without times there are no clocks to show.</summary>
        public void SetRecorded(bool timed)
        {
            lock (_gate)
            {
                _state.Recorded = true;
                _state.Untimed = timed ? null : true;
                Publish();
            }
        }

        /// <param name="technical">Null: paused by hand. Else paused for a technical problem with the robot of this name, "" when it is not known which.</param>
        public void SetPaused(bool paused, string? technical = null)
        {
            lock (_gate)
            {
                if (_state.Paused == paused) return;
                _state.Paused = paused;
                _state.PausedSince = paused ? Now() : null;
                _state.PausedTechnical = paused ? technical : null;
                Publish();
            }
        }

        /// <summary>
        /// The match is over (or stopped); <paramref name="status"/> is shown on the page, and the PBN
        /// at <paramref name="resultPath"/> is offered for download. The file travels INSIDE the final
        /// state, not as a URL: this process exits soon after, and a link to it would die with it while
        /// the page -- and the stream showing it -- stays up.
        /// </summary>
        public void MatchFinished(string status, string? resultPath = null)
        {
            ResultFile? file = null;
            try
            {
                if (resultPath != null && File.Exists(resultPath))
                {
                    var info = new FileInfo(resultPath);
                    file = new ResultFile
                    {
                        Name = info.Name,
                        Path = info.FullName,
                        Text = info.Length <= MaxEmbeddedPbnBytes ? File.ReadAllText(info.FullName) : null,
                    };
                }
            }
            catch (IOException) { /* the result is shown without the download */ }
            catch (UnauthorizedAccessException) { }

            lock (_gate)
            {
                _state.Status = status;
                _state.Finished = true;
                _state.ResultFile = file;
                foreach (var room in _state.Rooms.Values) room.ToAct = null;
                Publish();
            }
        }

        // ------------------------------------------------------------------ IMatchWatcher

        public void RoomStarting(string room, MatchBoard board, IReadOnlyDictionary<PbnPlayer, string> playerNames)
        {
            var game = board.NewGame();
            lock (_gate)
            {
                var view = new RoomView
                {
                    Room = room,
                    Board = Label(board.Number),
                    Dealer = board.Dealer.ToString(),
                    Vulnerable = board.Vulnerable.ToPbnString(),
                    Names = PbnPlayerExtensions.AllPlayers.ToDictionary(p => p.ToString(), p => playerNames.TryGetValue(p, out var n) ? n : ""),
                    HomeSeats = string.Equals(room, MatchRunner.OpenRoom, StringComparison.Ordinal) ? "NS" : "EW",
                    Phase = "bidding",
                    ToAct = board.Dealer.ToString(),
                    ToActSince = Now(),
                };
                foreach (var seat in PbnPlayerExtensions.AllPlayers)
                {
                    var hand = game.GetHandForPlayer(seat);
                    view.Hands[seat.ToString()] = hand == null
                        ? new List<string>()
                        : hand.AllCards().Select(c => c.ToString()).ToList();
                }
                _state.Rooms[room] = view;
                _state.RoomBoards++;
                if (!_state.Clocks.TryGetValue(room, out var clock)) _state.Clocks[room] = clock = new RoomClockView();
                clock.Boards++;
                _rooms[room] = new RoomTracker(board.Dealer);
                _state.CurrentBoard = Label(board.Number);
                _state.Status = "Playing";
                // A field table: how the field played this board, for the page's frequency table beside the table
                // (viewers only; the robots are asked nothing from it). What this table wins or loses is not known yet.
                if (Field != null)
                    _state.FieldBoard = FieldTablesOf(board.Number, 0) is { } tables
                        ? new FieldBoardView { Board = Label(board.Number), Tables = tables.Select(t => { t.Versus = null; return t; }).ToList() }
                        : null;
                Publish();
            }
        }

        public void Decision(MatchDecision decision)
        {
            var d = decision.Decision;
            RoomTracker? tracker;
            lock (_gate)
            {
                if (!_state.Rooms.TryGetValue(decision.Room, out var view) || !_rooms.TryGetValue(decision.Room, out tracker))
                    return;

                if (d.Phase == RobotDecisionPhase.Bid)
                {
                    try { tracker.Auction.AddBid(d.Value); } catch { /* the table has already validated it */ }
                    view.Calls.Add(new CallView
                    {
                        Seat = d.Seat.ToString(),
                        Call = d.Value,
                        // Authoring provenance ("Board: 400217, Hand: A62.KQ94.KQ8.Q76 [MS=...]") is a
                        // rule's debug handle naming a hand from an unrelated deal -- read on a public
                        // page as the bidder's cards. Stripped as for an opponent (ExplanationProvenance).
                        Explanation = ExplanationProvenance.StripForSending(d.Explanation) is { Length: > 0 } shown ? shown : null,
                        Ms = d.Untimed ? null : (int)d.Elapsed.TotalMilliseconds,
                    });
                    view.ToAct = d.Seat.GetNextPlayer().ToString();
                    // The final pass hands the turn to the OPENING LEADER, not to the seat after the
                    // passer -- that seat is usually the last bidder, often declarer, so the clock
                    // ran on declarer while the defender thought about the lead. Passed out: nobody.
                    if (tracker.Auction.IsAuctionOver)
                    {
                        PbnContract? final = null;
                        try { final = tracker.Auction.DetermineFinalContract(); } catch { }
                        view.ToAct = final == null || final.IsPassedOut ? null : final.Declarer.GetNextPlayer().ToString();
                    }
                }
                else
                {
                    if (view.Phase == "bidding")
                    {
                        view.Phase = "play";
                        try
                        {
                            var contract = tracker.Auction.DetermineFinalContract();
                            if (contract != null && !contract.IsPassedOut) view.Contract = ContractOf(contract);
                        }
                        catch { /* shown without a contract rather than not at all */ }
                    }
                    if (view.Trick.Count == 4)
                    {
                        view.LastTrick = view.Trick;
                        view.Trick = new List<PlayedCardView>();
                    }
                    if (view.Trick.Count == 0) view.TrickLeader = d.Seat.ToString();
                    string card = d.Card?.ToString() ?? d.Value;
                    // The card's thinking time goes with it, so the page can show it while the card is on the table.
                    int? cardMs = d.Untimed ? null : (int)d.Elapsed.TotalMilliseconds;
                    view.Trick.Add(new PlayedCardView { Seat = d.Seat.ToString(), Card = card, Ms = cardMs });
                    view.Played.Add(new PlayedCardView { Seat = d.Seat.ToString(), Card = card, Ms = cardMs });
                    if (view.Hands.TryGetValue(d.Seat.ToString(), out var hand)) hand.Remove(card);
                    view.CardsPlayed++;
                    view.ToAct = view.Trick.Count < 4 ? d.Seat.GetNextPlayer().ToString() : null;
                }
                view.LastMs = (int)d.Elapsed.TotalMilliseconds;
                _state.Clocks.TryGetValue(decision.Room, out var roomClock);
                if (view.HomeSeats.Contains(d.Seat.ToString()[0]))
                {
                    _state.HomeMs += view.LastMs;
                    view.HomeBoardMs += view.LastMs;
                    if (roomClock != null) roomClock.HomeMs += view.LastMs;
                }
                else
                {
                    _state.AwayMs += view.LastMs;
                    view.AwayBoardMs += view.LastMs;
                    if (roomClock != null) roomClock.AwayMs += view.LastMs;
                }
                view.LastBy = d.RobotName;
                view.ToActSince = Now();
                Publish();
            }
            // A minimum gap between two decisions in the room, not a wait on top of each: the time since the
            // previous one was shown (the engine's thinking, the round trip) already counts towards it.
            // A recorded time is shown as it was, also when it is shorter than the pace.
            if (_state.Recorded != true || d.Untimed) PaceWait(1, Environment.TickCount64 - tracker.ShownAt);
            tracker.ShownAt = Environment.TickCount64;
        }

        public void Trick(string room, RobotTrick trick)
        {
            lock (_gate)
            {
                if (!_state.Rooms.TryGetValue(room, out var view)) return;
                view.DeclarerTricks = trick.DeclarerTricksAfter;
                view.DefenceTricks = trick.Number - trick.DeclarerTricksAfter;
                view.TrickWinner = trick.Winner.ToString();
                view.ToAct = trick.Number < 13 ? trick.Winner.ToString() : null;
                view.ToActSince = Now();
                Publish();
            }
        }

        public void RoomFinished(RoomResult result)
        {
            lock (_gate)
            {
                if (!_state.Rooms.TryGetValue(result.Room, out var view)) return;
                view.Phase = "done";
                view.ToAct = null;
                view.Result = ResultOf(result);
                try { view.Result.Handviewer = HandviewerLink.Url(result, view.Names, view.Board); }
                catch { /* a result without a link is still a result */ }
                _finished[(result.Room, view.Board)] = view.Result;
                _boardTimes[(result.Room, view.Board)] = (view.HomeBoardMs, view.AwayBoardMs);
                // Shown in the OTHER room's corner when it reaches this board: with --independent-rooms
                // this room may be boards ahead, long before the scoresheet has the row.
                if (!_state.RoomResults.TryGetValue(result.Room, out var byBoard)) _state.RoomResults[result.Room] = byBoard = new();
                byBoard[view.Board] = view.Result;
                Publish();
            }
        }

        public void BoardFinished(BoardOutcome outcome)
        {
            lock (_gate)
            {
                var row = new ScoreRow
                {
                    Board = Label(outcome.Board.Number),
                    Open = outcome.Open == null ? null : Finished(outcome.Open, Label(outcome.Board.Number)),
                    Closed = outcome.Closed == null ? null : Finished(outcome.Closed, Label(outcome.Board.Number)),
                    HomeImps = outcome.HomeImps,
                    Void = outcome.IsVoid ? outcome.Error ?? "void" : null,
                    Field = outcome.IsVoid ? null : FieldPointsOf(outcome.Board.Number),
                    FieldTables = outcome.IsVoid || outcome.Open == null ? null : FieldTablesOf(outcome.Board.Number, outcome.Open.NsScore),
                };
                _state.Rows.Add(row);
                UpdateField();
                _state.BoardsDone++;
                CommitBoardTimes(row.Board);
                if (outcome.HomeImps is int imps)
                {
                    if (imps > 0) _state.HomeImps += imps; else _state.AwayImps -= imps;
                }
                else if (!outcome.IsVoid && outcome.Open != null)
                {
                    // One room only: there is nothing to compare against, so the score column is
                    // the home side's total score, not IMPs (the page says so).
                    _state.HomeScore += outcome.Open.NsScore;
                }
                Publish();
            }
            PaceWait(10);
        }

        /// <summary>
        /// A board is scored: its rooms' times join the committed clocks (written to
        /// <see cref="ClockFile"/>), and its results leave <c>roomResults</c> -- the row has them now.
        /// Caller holds <c>_gate</c>.
        /// </summary>
        private void CommitBoardTimes(string board)
        {
            foreach (var room in new[] { MatchRunner.OpenRoom, MatchRunner.ClosedRoom })
            {
                if (_state.RoomResults.TryGetValue(room, out var byBoard)) byBoard.Remove(board);
                if (!_boardTimes.Remove((room, board), out var t)) continue;
                if (!_committed.TryGetValue(room, out var c)) _committed[room] = c = new RoomClockView();
                c.HomeMs += t.Home;
                c.AwayMs += t.Away;
                c.Boards++;
            }
            if (ClockFile == null) return;
            try
            {
                var tmp = ClockFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(new { rooms = _committed }, Json));
                File.Move(tmp, ClockFile, overwrite: true);
            }
            catch (IOException) { /* the page's clocks still run; only a resume would start them over */ }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>
        /// A resumed run: the clocks of the boards the earlier run(s) scored, from their
        /// <see cref="ClockFile"/>, so the page shows the whole match's thinking time. No file (an
        /// older SeatMatch, or no board scored) leaves the clocks at this run's.
        /// </summary>
        internal void CarryClocks(string path)
        {
            if (!File.Exists(path)) return;
            Dictionary<string, RoomClockView>? rooms;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                rooms = doc.RootElement.TryGetProperty("rooms", out var r)
                    ? r.Deserialize<Dictionary<string, RoomClockView>>(Json)
                    : null;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return; }
            if (rooms == null) return;
            lock (_gate)
            {
                foreach (var (room, c) in rooms)
                {
                    if (!_committed.TryGetValue(room, out var mine)) _committed[room] = mine = new RoomClockView();
                    if (!_state.Clocks.TryGetValue(room, out var live)) _state.Clocks[room] = live = new RoomClockView();
                    foreach (var target in new[] { mine, live })
                    {
                        target.HomeMs += c.HomeMs;
                        target.AwayMs += c.AwayMs;
                        target.Boards += c.Boards;
                    }
                    _state.HomeMs += c.HomeMs;
                    _state.AwayMs += c.AwayMs;
                    _state.RoomBoards += c.Boards;
                }
                _state.ClocksCarried = true;
                Publish();
            }
        }

        // ------------------------------------------------------------------ State

        /// <summary>When this exe was built, for the page's footer ("v2026-11-13 19:40").</summary>
        private static string BuildStamp()
        {
            // Assembly.Location is empty inside a single-file app: fall back to the exe.
            try
            {
                var dll = Path.Combine(AppContext.BaseDirectory, typeof(MatchWatchServer).Assembly.GetName().Name + ".dll");
                var path = File.Exists(dll) ? dll : Environment.ProcessPath;
                if (string.IsNullOrEmpty(path)) return "";
                return File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { return ""; }
        }

        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private static string StrainOf(PbnSuit suit) => suit switch
        {
            PbnSuit.Spades => "S",
            PbnSuit.Hearts => "H",
            PbnSuit.Diamonds => "D",
            PbnSuit.Clubs => "C",
            _ => "N",
        };

        private static ContractView ContractOf(PbnContract c) => new()
        {
            Level = c.Level,
            Strain = StrainOf(c.Suit),
            Doubled = c.IsRedoubled ? "XX" : c.IsDoubled ? "X" : "",
            Declarer = c.Declarer.ToString(),
        };

        /// <summary>The room's result as <see cref="RoomFinished"/> recorded it, handviewer link included.</summary>
        private RoomResultView Finished(RoomResult r, string board)
            => _finished.Remove((r.Room, board), out var view) ? view : ResultOf(r);

        private static RoomResultView ResultOf(RoomResult r) => new()
        {
            Contract = r.Table.Contract == null || r.Table.IsPassedOut ? null : ContractOf(r.Table.Contract),
            Tricks = r.Table.Tricks,
            NsScore = r.Table.NsScore,
        };

        /// <summary>Serialises the state and offers it to every viewer. Called under <see cref="_gate"/>.</summary>
        private void Publish()
        {
            // A field table says so from the first state on, before any board is scored. Caller holds _gate.
            if (Field != null && _state.Field == null) UpdateField();
            _state.Now = Now();
            _snapshot = JsonSerializer.Serialize(_state, Json);
            foreach (var viewer in _viewers) viewer.Writer.TryWrite(_snapshot);
            if (_publisher != null && OnAir()) _publisher.Offer(_snapshot);
        }

        // ------------------------------------------------------------------ HTTP

        private static byte[] LoadPage()
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Abra.SeatMatch.watch.html")
                ?? throw new InvalidOperationException("The watch page is not embedded in Abra.SeatMatch.");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ms.ToArray()).Replace("{{CARD_PAGE_URL}}", "").Replace("{{ABRA_VERSION}}", Abra.Shared.AbraInfo.Version));
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener!.GetContextAsync().ConfigureAwait(false); }
                catch { return; } // listener stopped
                _ = Task.Run(() => HandleAsync(ctx));
            }
        }

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            var response = ctx.Response;
            try
            {
                response.Headers["Access-Control-Allow-Origin"] = "*";
                switch (ctx.Request.Url?.AbsolutePath.TrimEnd('/') ?? "")
                {
                    case "":
                    case "/index.html":
                        await WriteAsync(response, "text/html; charset=utf-8", _page).ConfigureAwait(false);
                        break;
                    case "/state":
                        string state;
                        lock (_gate) state = _snapshot;
                        await WriteAsync(response, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(state)).ConfigureAwait(false);
                        break;
                    case "/events":
                        await StreamAsync(response).ConfigureAwait(false);
                        break;
                    default:
                        response.StatusCode = 404;
                        response.Close();
                        break;
                }
            }
            catch
            {
                // A viewer that went away mid-response. Nothing to do.
                try { response.Abort(); } catch { }
            }
        }

        private static async Task WriteAsync(HttpListenerResponse response, string contentType, byte[] body)
        {
            response.ContentType = contentType;
            response.Headers["Cache-Control"] = "no-store";
            response.ContentLength64 = body.Length;
            await response.OutputStream.WriteAsync(body).ConfigureAwait(false);
            response.Close();
        }

        private async Task StreamAsync(HttpListenerResponse response)
        {
            response.ContentType = "text/event-stream";
            response.Headers["Cache-Control"] = "no-store";
            response.SendChunked = true;

            var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            });
            lock (_gate)
            {
                _viewers.Add(channel);
                channel.Writer.TryWrite(_snapshot);
            }
            try
            {
                var output = response.OutputStream;
                while (!_stop.IsCancellationRequested)
                {
                    // A comment every 15 s keeps proxies and OBS from timing out an idle stream.
                    using var tick = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    tick.CancelAfter(TimeSpan.FromSeconds(15));
                    string frame;
                    try
                    {
                        string state = await channel.Reader.ReadAsync(tick.Token).ConfigureAwait(false);
                        frame = $"data: {state}\n\n";
                    }
                    catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
                    {
                        frame = ": keep-alive\n\n";
                    }
                    var bytes = Encoding.UTF8.GetBytes(frame);
                    await output.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
                    await output.FlushAsync(_stop.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                lock (_gate) _viewers.Remove(channel);
                try { response.Abort(); } catch { }
            }
        }

        public void Dispose()
        {
            // Let the last state (the final score) reach the viewers before the streams close.
            bool anyViewer;
            lock (_gate) anyViewer = _viewers.Count > 0;
            if (anyViewer) Thread.Sleep(500);
            _stop.Cancel();
            _publisher?.Dispose();
            if (_listener != null)
                try { _listener.Stop(); _listener.Close(); } catch { }
        }

        // ------------------------------------------------------------------ Wire model

        private sealed class RoomTracker
        {
            public RoomTracker(PbnPlayer dealer) => Auction = new PbnAuction(dealer);
            public PbnAuction Auction { get; }
            /// <summary>When the room's previous decision (or the board) was last shown and its pace served
            /// (<see cref="Environment.TickCount64"/>): the next decision's pace counts from here.</summary>
            public long ShownAt { get; set; } = Environment.TickCount64;
        }

        private sealed class MatchView
        {
            /// <summary>One per run, so a stream host can tell a new match from the next state of this one.</summary>
            public string MatchId { get; set; } = "";
            public string? Title { get; set; }
            /// <summary>A page about the match's event, and its text (<c>--watch-link</c> / <c>--watch-link-text</c>).</summary>
            public string? Link { get; set; }
            public string? LinkText { get; set; }
            /// <summary>This exe's build stamp, shown in the page's footer.</summary>
            public string Version { get; set; } = "";
            public string Home { get; set; } = "";
            public string Away { get; set; } = "";
            /// <summary>Each team's build, as its servers named it at the start; null = not known.</summary>
            public string? HomeBuild { get; set; }
            public string? AwayBuild { get; set; }
            /// <summary>The card each team plays (SetCards).</summary>
            public string? HomeCard { get; set; }
            public string? AwayCard { get; set; }
            /// <summary>The card each team reads its opponents with (SetCards).</summary>
            public string? HomeReads { get; set; }
            public string? AwayReads { get; set; }
            public int BoardsTotal { get; set; }
            public int BoardsDone { get; set; }
            public int CarriedBoards { get; set; }
            public bool Duplicate { get; set; }
            /// <summary>Played before, and shown from its file (SetRecorded); Untimed: the file has no times.</summary>
            public bool? Recorded { get; set; }
            public bool? Untimed { get; set; }
            public int HomeImps { get; set; }
            public int AwayImps { get; set; }
            public int HomeScore { get; set; }
            /// <summary>Thinking time each team's engine reported, summed over both rooms (boards carried over not included).</summary>
            public long HomeMs { get; set; }
            public long AwayMs { get; set; }
            /// <summary>Rooms started in this run: each is one board played by each team, so ms / this = seconds a board per side.</summary>
            public int RoomBoards { get; set; }
            /// <summary>Each side's thinking time per board (<c>--time-per-board</c>); null = no time control.</summary>
            public long? TimePerBoardMs { get; set; }
            /// <summary>Each room's session clock per side: what the Seat Robot API's sessionTimeUsedMs counts.</summary>
            public Dictionary<string, RoomClockView> Clocks { get; } = new();
            /// <summary>The clocks include the boards an earlier run scored (a resume): the session is the whole match.</summary>
            public bool ClocksCarried { get; set; }
            /// <summary>Each room's results on boards not scored yet (room, then board label): the other room's corner box.</summary>
            public Dictionary<string, Dictionary<string, RoomResultView>> RoomResults { get; } = new();
            public string? CurrentBoard { get; set; }
            public string Status { get; set; } = "";
            public bool Finished { get; set; }
            /// <summary>Held between boards by the pause file; the page shows a "match paused" popup.</summary>
            public bool Paused { get; set; }
            public long? PausedSince { get; set; }
            /// <summary>Paused for a technical problem with the robot of this name; "" when it is not known which, null when paused by hand.</summary>
            public string? PausedTechnical { get; set; }
            public decimal CarryHome { get; set; }
            public decimal CarryAway { get; set; }
            public ResultFile? ResultFile { get; set; }
            public long Now { get; set; }
            public Dictionary<string, RoomView> Rooms { get; } = new();
            public List<ScoreRow> Rows { get; } = new();
            /// <summary>The table against the field (<see cref="MatchWatchServer.Field"/>); null for any other match.</summary>
            public FieldView? Field { get; set; }
            /// <summary>The field's results on the board being played (a field table only).</summary>
            public FieldBoardView? FieldBoard { get; set; }
        }

        /// <summary>One of the field's tables on a board: who sat South, its result, and what this table won or lost against it.</summary>
        private sealed class FieldTableView
        {
            public string Entrant { get; set; } = "";
            public RoomResultView Result { get; set; } = new();
            /// <summary>IMPs to this table against that one, or matchpoints (2 beaten, 1 tied, 0 lost); null before this table has played the board.</summary>
            public double? Versus { get; set; }
        }

        /// <summary>The field's results on the board being played: the page's frequency table beside the table.</summary>
        private sealed class FieldBoardView
        {
            public string Board { get; set; } = "";
            public List<FieldTableView> Tables { get; set; } = new();
        }

        /// <summary>A field table's standing: the page's score box and its "against the field" line.</summary>
        private sealed class FieldView
        {
            /// <summary>"imp" or "mp".</summary>
            public string Method { get; set; } = "";
            public string? Event { get; set; }
            /// <summary>The field's entrants that played every board: the ones the table is compared with.</summary>
            public int Entrants { get; set; }
            /// <summary>What the field ranks on: the cross-IMP total, or the mean percentage.</summary>
            public double Figure { get; set; }
            /// <summary>The figure for a person: "+12.40 IMPs", "56.3%".</summary>
            public string Text { get; set; } = "";
            public int Played { get; set; }
            public int Boards { get; set; }
            public bool Finished { get; set; }
            /// <summary>The table's place in the field once it has played every board; null before.</summary>
            public int? Rank { get; set; }
            public int Of { get; set; }
        }

        private sealed class RoomView
        {
            public string Room { get; set; } = "";
            public string Board { get; set; } = "";
            public string Dealer { get; set; } = "";
            public string Vulnerable { get; set; } = "";
            /// <summary>"NS" or "EW": where the home team sits in this room.</summary>
            public string HomeSeats { get; set; } = "";
            public Dictionary<string, string> Names { get; set; } = new();
            /// <summary>Each seat's cards still in hand, e.g. "SA", "HT".</summary>
            public Dictionary<string, List<string>> Hands { get; } = new();
            public List<CallView> Calls { get; } = new();
            public string Phase { get; set; } = "";
            public ContractView? Contract { get; set; }
            public string? TrickLeader { get; set; }
            public List<PlayedCardView> Trick { get; set; } = new();
            public List<PlayedCardView>? LastTrick { get; set; }
            /// <summary>Every card played on this board, in order: the page draws each hand as dealt with these greyed.</summary>
            public List<PlayedCardView> Played { get; } = new();
            public string? TrickWinner { get; set; }
            public int DeclarerTricks { get; set; }
            public int DefenceTricks { get; set; }
            public int CardsPlayed { get; set; }
            public string? ToAct { get; set; }
            public long ToActSince { get; set; }
            public int LastMs { get; set; }
            /// <summary>Each side's thinking time on this board so far: the Seat Robot API's boardTimeUsedMs.</summary>
            public long HomeBoardMs { get; set; }
            public long AwayBoardMs { get; set; }
            public string? LastBy { get; set; }
            public RoomResultView? Result { get; set; }
        }

        /// <summary>
        /// One room's clocks over the run: each side's thinking time and the boards started. Unlike the
        /// robots' own clock (SeatClock), a void board's time stays in: the page shows what was spent.
        /// </summary>
        private sealed class RoomClockView
        {
            public long HomeMs { get; set; }
            public long AwayMs { get; set; }
            public int Boards { get; set; }
        }

        private sealed class ResultFile
        {
            public string Name { get; set; } = "";
            public string Path { get; set; } = "";
            /// <summary>The whole PBN, for the page to save; null when too large to carry.</summary>
            public string? Text { get; set; }
        }

        private sealed class CallView
        {
            public string Seat { get; set; } = "";
            public string Call { get; set; } = "";
            public string? Explanation { get; set; }
            public int? Ms { get; set; }
        }

        private sealed class PlayedCardView
        {
            public string Seat { get; set; } = "";
            public string Card { get; set; } = "";
            /// <summary>The card's thinking time (dummy's: declarer's), shown on the card on the table (since 2026-12-01).</summary>
            public int? Ms { get; set; }
        }

        private sealed class ContractView
        {
            public int Level { get; set; }
            public string Strain { get; set; } = "";
            public string Doubled { get; set; } = "";
            public string Declarer { get; set; } = "";
        }

        private sealed class RoomResultView
        {
            /// <summary>Null when the board was passed out.</summary>
            public ContractView? Contract { get; set; }
            public int Tricks { get; set; }
            public int NsScore { get; set; }
            /// <summary>A BBO handviewer link for this room's play of the board (<see cref="HandviewerLink"/>).</summary>
            public string? Handviewer { get; set; }
        }

        private sealed class ScoreRow
        {
            public string Board { get; set; } = "";
            public RoomResultView? Open { get; set; }
            public RoomResultView? Closed { get; set; }
            public int? HomeImps { get; set; }
            /// <summary>A field table's figure for the board: IMPs, or a percentage (<see cref="FieldView.Method"/>).</summary>
            public double? Field { get; set; }
            /// <summary>The field's tables on this board, best result first: the board view lists them.</summary>
            public List<FieldTableView>? FieldTables { get; set; }
            public string? Void { get; set; }
            /// <summary>Played by an earlier run of a resumed match (already counted in CarriedBoards).</summary>
            public bool? Carried { get; set; }
        }
    }
}
