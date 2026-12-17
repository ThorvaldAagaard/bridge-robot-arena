using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using Abra.Pbn;

namespace Abra.TmSeatApi
{
    /// <summary>
    /// A seat played by ANY engine that speaks the Blue Chip Table Manager protocol. No TMJob, no Bridge
    /// Moniteur: the engine connects here.
    ///
    /// <para><b>One engine per seat.</b> The protocol is one TCP connection per seat, so the robot
    /// opens a listening socket for each seat it is asked about and starts the engine from
    /// <see cref="TeamSpec"/>-style command text with <c>{port}</c> filled in. Because this robot is the
    /// host it ASSIGNS the seat: an engine that announces <c>ANYPL</c> (WBridge5's Autoconnect mode,
    /// which TMJob refuses with "Illegal hand 'anypl'") simply gets the seat its port belongs to.</para>
    ///
    /// <para><b>Catching up, not streaming.</b> <see cref="Services.RobotTableSession"/> asks a robot
    /// only for its OWN decisions, but a Table Manager engine must see every call and every card in
    /// order, each preceded by its own "ready for ..." line. So every request first walks that seat's
    /// connection forward through whatever it has not seen yet -- exactly the messages, and exactly the
    /// order, TMJob's host sends (<c>Bridge.Networking/AsyncTableHost.cs</c>):</para>
    /// <list type="bullet">
    /// <item>before a call every seat but the bidder says <c>ready for West's bid</c>; the bidder gets
    /// no prompt and simply bids;</item>
    /// <item>before a card every seat but its chooser says <c>ready for West's card to trick 3</c>
    /// (dummy's own client may say <c>dummy's</c>); the chooser is told <c>West to lead</c> /
    /// <c>Dummy to lead</c> at the start of a trick and otherwise just plays;</item>
    /// <item>a call or card is relayed to everyone EXCEPT whoever chose it -- so declarer is not told
    /// dummy's card, but dummy is;</item>
    /// <item>after the opening lead every seat but dummy says <c>ready for dummy</c> and receives
    /// <c>Dummy's cards : ...</c>.</item>
    /// </list>
    /// A connection that is out of step fails LOUDLY with the line it actually received and the last
    /// exchanges on it -- a silently desynchronised engine would keep playing, wrongly.
    ///
    /// <para><b>Dummy and the end of a board</b> are what no request can carry: dummy's engine is
    /// never asked anything during the play, and nobody is asked after the last card. The table
    /// therefore reports every card and every finished board (<see cref="ISeatRobotBoardObserver"/>):
    /// dummy's connection is walked after each card, as a real table would relay it -- BBA abandons
    /// a board after ~85 s without one -- and each connection is walked to the end of the board. A board that failed half-way is never reported; the engine it
    /// left behind is stopped and a fresh one started for the next board.</para>
    ///
    /// <para><b>Protocol versions 18 and 19 only.</b> Version 19 is 18 plus explanations, and only a v19 engine
    /// is sent an opponent's announced meaning (TMJob's <c>CanReceiveExplanations</c>) -- a v18 engine would
    /// read the text as part of the call. Anything else is refused rather than tolerated: Jack 6.11 announces 20
    /// and speaks a dialect of its own.</para>
    /// </summary>
    public sealed class TableManagerSeatRobot : ISeatRobot, ISeatRobotBoardObserver
    {
        /// <summary>Replaced with the port the engine for a seat must connect to.</summary>
        public const string PortPlaceholder = "{port}";

        /// <summary>Replaced with the seat's full name ("North"), for an engine that must be told it (TMGib -s).</summary>
        public const string SeatPlaceholder = "{seat}";

        /// <summary>
        /// Replaced with the seat's number, North 0 .. West 3, for an engine that takes its seat as an
        /// index (BBA --TM_MEMBER).
        /// </summary>
        public const string SeatIndexPlaceholder = "{seatindex}";

        /// <summary>Replaced with the address the engine connects to.</summary>
        public const string HostPlaceholder = "{host}";

        public static IReadOnlyList<int> SupportedProtocolVersions { get; } = new[] { 18, 19 };

        // Sent where TMJob reports thinking time. Engines expect the line between boards; the figures
        // are this process's to track, not theirs, and nothing reads them back.
        private const string TimingLine =
            "Timing - N/S : this board  00:00,  total  0:00:00.  E/W : this board  00:00,  total  0:00:00.";

        // The Timing line is sent this long after the hand's last message, so it arrives on its own.
        // TMGib (GIB's Table Manager client) trims its receive buffer after taking each line, which strips
        // the CRLF off a message already waiting behind it: the last card and the Timing line in one TCP
        // read left "Timing ... 0:00:00." unterminated, the next board's "Start of board" was appended to
        // it, and TMGib ignored the joined line as timing -- so GIB never said "ready for deal" and the
        // board went void after 5 minutes (2026-09-27, every GIB window's second board). WBridge5 and the
        // other engines are unaffected by the pause.
        private static readonly TimeSpan TimingLinePause = TimeSpan.FromMilliseconds(500);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex ProtocolVersionPattern = new(@"protocol version\s+(\d+)", RegexOptions.Compiled);

        private readonly string? _command;
        private readonly int? _firstPort;
        private readonly TimeSpan _requestTimeout;
        private readonly Dictionary<PbnPlayer, Connection> _connections = new();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private bool _disposed;

        /// <param name="name">Shown against every decision, and announced as this team's name.</param>
        /// <param name="command">
        /// Null when the engines are started by hand and connect to <paramref name="firstPort"/>. </param>
        /// <param name="firstPort">
        /// North's port, with East, South and West on the next three. Null picks a free port per seat,
        /// which is only possible when <paramref name="command"/> is there to tell the engine.
        /// </param>
        /// <param name="requestTimeout">How long one message from the engine may take.</param>
        public TableManagerSeatRobot(string name, string? command, int? firstPort, TimeSpan requestTimeout)
        {
            if (string.IsNullOrWhiteSpace(command) && firstPort == null)
                throw new ArgumentException("A Table Manager seat needs a command that starts the engine, or a port an engine started by hand connects to.");

            Name = string.IsNullOrWhiteSpace(name) ? "TM" : name;
            _command = string.IsNullOrWhiteSpace(command) ? null : command.Trim();
            _firstPort = firstPort;
            _requestTimeout = requestTimeout > TimeSpan.Zero ? requestTimeout : TimeSpan.FromMinutes(5);
            Transport = _command != null
                ? $"tm:{Path.GetFileName(SplitCommand(_command).Exe)}"
                : $"tm:127.0.0.1:{firstPort}";
        }

        public string Name { get; }

        public string Transport { get; }

        /// <summary>
        /// False: opponents' calls go to the engine WITHOUT their <c>Infos.</c> explanation, even at
        /// protocol 19. RoboBridge's TM client (<c>RoboBridge.TableManager.Client.UI.exe</c>) parses any
        /// explanation as its own rule formula and exits on ours ("Unknown factor N" on <c>No opening bid</c>).
        /// No alerts go either. For an engine that only stops on an ALERT, use <see cref="SendAlerts"/>.
        /// </summary>
        public bool SendExplanations { get; init; } = true;

        /// <summary>
        /// False: an opponent's ALERTED call goes to the engine without <c>Alert.</c> -- its text, if
        /// any, still goes as <c>Infos.</c>. For an engine that stops for a human on an alert (a dialog
        /// nobody answers in a container): TMJob's per-seat "don't send alerts". Abra.TmSeatApi
        /// advertises it as <c>"manualAlerts": true</c>. The alert is still recorded by the table.
        /// </summary>
        public bool SendAlerts { get; init; } = true;

        /// <summary>Replaced, in <see cref="AlertTextCommand"/>, with the engine's call ("2H", "X").</summary>
        public const string CallPlaceholder = "{call}";

        /// <summary>
        /// Run when the engine's OWN call arrives alerted with no text ("South bids 2H Alert."), to get the
        /// text from somewhere else: its first line of output becomes the call's explanation. Null = never.
        /// Takes <c>{port}</c>, <c>{seat}</c>, <c>{seatindex}</c> and <c>{call}</c>. For an engine that shows
        /// the meaning on its screen and cannot send it: Micro Bridge (<c>microbridge-alert-text.ps1</c>),
        /// whose author will not extend the protocol. Abra.TmSeatApi reads it from <c>TM_ALERT_TEXT_CMD</c>.
        /// A command that fails, times out or prints nothing leaves the alert bare, as it was.
        /// </summary>
        public string? AlertTextCommand { get; init; }

        /// <summary>
        /// Starts an engine that takes its OWN calls from the host instead of making them, for a board whose
        /// auction is GIVEN -- a declare-only / defend-only event, or Brill bidding with the engine playing.
        /// Same placeholders as the command. A Table Manager engine always bids for itself, so without one such
        /// a board fails with "belongs to this seat, but the engine never made it". Used when the first request
        /// the engine gets for a board is a CARD request whose auction already holds a call of its own seat; any
        /// other board gets the ordinary command, and an engine started in the other mode is replaced between
        /// boards. WBridge5's is <c>Wbridge5-given.exe</c>; Abra.TmSeatApi reads it from
        /// <c>TM_GIVEN_COMMAND</c>.
        /// </summary>
        public string? GivenAuctionCommand { get; init; }

        /// <summary>
        /// Waited before every <c>[Player] to lead</c>, the opening lead included. The Blue Chip protocol
        /// has the Table Manager "pause for one second at the end of each trick before sending the '.. to
        /// lead' message to enable the leader to the next trick to complete its end-of-trick housekeeping".
        /// Every other engine takes the message at once, so it is zero unless set; Blue Chip Bridge itself
        /// drops a "to lead" that arrives during that housekeeping and waits for ever (2026-11-30: "South
        /// to lead" sent right after "West plays 6D", idle at 0% CPU until the 5-minute timeout). The same
        /// happens at the end of the AUCTION, which the protocol does not mention: "South to lead" right
        /// after the final pass was lost too, so the opening lead waits as well.
        /// <see cref="NeedsLeadPause"/> says which commands need it.
        /// </summary>
        public TimeSpan LeadPause { get; init; }

        /// <summary>
        /// A line of the engine's console output that says it has crashed although its process lives on.
        /// TMGib prints "GIB exited 3221225477" when GIB's bridge.exe dies and then stays connected, silent, so
        /// every request waited out the whole request timeout (GIB v RaysBridgeGame, board 15, 2026-12-13). When
        /// set, the engine's output is read (and still echoed to this console). The engine process exiting fails the
        /// request waiting on it at once with <see cref="EngineCrashedException"/>; a matching line fails it only if
        /// the engine then says nothing for <see cref="CrashGrace"/>, because TMGib prints the same line every time
        /// bridge.exe ends a board -- after trick 13, and after the last pass of a passed-out board, a moment BEFORE
        /// it sends that pass (December round robin, board 16, 2026-12-13: seven "crashes" that were board ends).
        /// Null: the output is not read, as before.
        /// </summary>
        public System.Text.RegularExpressions.Regex? CrashPattern { get; init; }

        /// <summary>
        /// How long the engine may stay silent after a <see cref="CrashPattern"/> line before the request waiting on
        /// it fails. Any line from the engine within it clears the line.
        /// </summary>
        public TimeSpan CrashGrace { get; init; } = TimeSpan.FromSeconds(10);

        /// <summary>The protocol's own end-of-trick pause, for <see cref="LeadPause"/>.</summary>
        public static readonly TimeSpan ProtocolLeadPause = TimeSpan.FromSeconds(1);

        /// <summary>How long <see cref="AlertTextCommand"/> may take before the alert goes out bare.</summary>
        public TimeSpan AlertTextTimeout { get; init; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// How one opponent's call is announced to an engine. With <paramref name="sendAlerts"/> false an
        /// alerted call is sent as plain <c>Infos.</c>. Empty when there is nothing to say.
        /// </summary>
        public static string AnnouncementSuffix(string? explanation, bool sendAlerts)
        {
            string text = (explanation ?? "").Trim();
            bool alerted = text.StartsWith(PbnBid.ArtificialNoteMarker, StringComparison.Ordinal);
            if (alerted) text = text[PbnBid.ArtificialNoteMarker.Length..].Trim();
            // Rule `means` can still carry the board and sample hand they were authored from; that is a
            // debug handle, never something to tell an opponent.
            text = ExplanationProvenance.StripForSending(text).Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (alerted && sendAlerts) return text.Length == 0 ? " Alert." : " Alert. " + text;
            return text.Length == 0 ? "" : " Infos. " + text;
        }

        private static readonly System.Text.RegularExpressions.Regex OlympusInfosPattern = new(
            @"^\s*C=(\d+)-(\d+),D=(\d+)-(\d+),H=(\d+)-(\d+),S=(\d+)-(\d+)(?:,HCP=(\d+)-(\d+))?,Total=(\d+)-(\d+)\.?\s*$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// An engine's own description in the Olympus format -- <c>C=0-8,D=0-8,H=0-7,S=5-8,Total=2-25.</c>,
        /// what WBridge5 sends after <c>Infos.</c> on its own calls with <c>Olympus=1</c> in its INI -- as
        /// text a reader can take in: <c>2-25 total points, 5+♠</c>. It describes the bidder's WHOLE hand
        /// as the engine reads it after the call, not the call alone. A suit is left out when it says
        /// nothing (0 to the engine's cap); a maximum of 7 or more is shown as "+", since WBridge5 caps
        /// its ranges at 7-8. Null for any other text, which is passed on as it came.
        /// </summary>
        public static string? DescribeOlympusInfos(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var m = OlympusInfosPattern.Match(text);
            if (!m.Success) return null;
            int N(int g) => int.Parse(m.Groups[g].Value, System.Globalization.CultureInfo.InvariantCulture);

            var parts = new List<string>();
            if (m.Groups[9].Success) parts.Add($"{Range(N(9), N(10))} HCP");
            parts.Add($"{Range(N(11), N(12))} total points");
            // Spades first, as a hand is written; the groups are C, D, H, S.
            foreach (var (group, symbol) in new[] { (7, "♠"), (5, "♥"), (3, "♦"), (1, "♣") })
            {
                int min = N(group), max = N(group + 1);
                if (min == 0 && max >= 7) continue;
                parts.Add((max >= 7 ? $"{min}+" : min == max ? $"{min}" : $"{min}-{max}") + symbol);
            }
            return string.Join(", ", parts);

            static string Range(int a, int b) => a == b ? $"{a}" : $"{a}-{b}";
        }

        /// <summary>The announcement markers an engine's call may carry, and whether each one alerts.</summary>
        private static readonly (string Marker, bool Alerts)[] CallMarkers =
        {
            ("alert.", true), ("infos.", false),        // the protocol's, as TMJob reads them
            ("alert:", true), ("alertinfo:", false),    // Shark Bridge's (see ParseCall)
        };

        private static readonly System.Text.RegularExpressions.Regex SharkAlertPattern = new(
            @"^\s*Type:\s*'(?<type>.*?)'\s*ShortConv:\s*'(?<short>.*?)'\s*Conv:\s*'(?<conv>.*?)'\s*Explanation:\s*'(?<exp>.*)'\s*$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Singleline);

        // The same four fields without labels, as the 2026-12-01 build sends them:
        // "Game forcing, Natural, , 6+ clubs, 2- spades". The explanation is last and may hold commas.
        private static readonly System.Text.RegularExpressions.Regex SharkAlertCommaPattern = new(
            @"^\s*(?<type>[^,']*),\s*(?<short>[^,']*),\s*(?<conv>[^,']*),\s*(?<exp>.*?)\s*$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Singleline);

        /// <summary>
        /// Shark Bridge's own description of its call --
        /// <c>Type: 'One round force' ShortConv: 'Transfer' Conv: '' Explanation: '5+ hearts'</c> (the
        /// 2026-11-24 build), or the same fields comma-separated, <c>One round force, Transfer, , 5+ hearts</c>
        /// (since the 2026-12-01 build) -- as <c>Transfer: 5+ hearts (one round force)</c>; a non-empty
        /// <c>Conv</c> follows the explanation after " -- ". Null for any other text, which is passed on as it came.
        /// </summary>
        public static string? DescribeSharkAlert(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var m = SharkAlertPattern.Match(text);
            if (!m.Success) m = SharkAlertCommaPattern.Match(text);
            if (!m.Success) return null;
            string type = m.Groups["type"].Value.Trim(), shortConv = m.Groups["short"].Value.Trim();
            string conv = m.Groups["conv"].Value.Trim(), exp = m.Groups["exp"].Value.Trim();

            string body = string.Join(" -- ", new[] { exp, conv }.Where(s => s.Length > 0));
            string head = shortConv.Length == 0 ? body : body.Length == 0 ? shortConv : $"{shortConv}: {body}";
            if (type.Length > 0) head = head.Length == 0 ? type : $"{head} ({type.ToLowerInvariant()})";
            return head.Length == 0 ? null : head;
        }

        /// <summary>
        /// The protocol version the last engine to connect announced; null before any has. Only a
        /// version-19 engine is ever sent an explanation, so Brill.RobotProbe <c>--alerts</c> reads
        /// this to tell "the engine coped" from "the engine was never told".
        /// </summary>
        public int? LastProtocolVersion { get; private set; }

        /// <summary>
        /// The largest board number sent as it is; above it the engine is sent the board 1-16 with the same
        /// dealer and vulnerability. Only the number on the wire changes -- the board's key, which decides
        /// whether an engine is still inside a board, keeps the real one. PowerShark looks a deal up by its
        /// number in its set of boards (the connect dialog's #Boards) and stops on a modal "Cannot retrieve deal
        /// N-1" for anything above it -- no cards are taken and the seat hangs until the timeout. Measured
        /// 2026-10-22 in a RobotProbe scenario run: boards 11-83 played, 103, 123, 131 and 151 all hung, hence
        /// 100. WBridge5, GIB and BBA take any number; for them only the number on the wire changes.
        /// </summary>
        public int MaxWireBoardNumber { get; init; } = 100;

        /// <summary>True for an engine command known to die on an <c>Infos.</c> explanation.</summary>
        public static bool RejectsExplanations(string? command)
            => command != null && Path.GetFileName(SplitCommand(command).Exe)
                .StartsWith("RoboBridge.TableManager.Client", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// True for a command that starts Blue Chip Bridge (its program, or the
        /// <c>bluechip-tm-connect.ps1</c> launcher that drives it), which needs <see cref="LeadPause"/>.
        /// </summary>
        public static bool NeedsLeadPause(string? command)
            => command != null && (command.Contains("bluechip-tm-connect", StringComparison.OrdinalIgnoreCase)
                || command.Contains("Blue_Chip_Bridge", StringComparison.OrdinalIgnoreCase));

        /// <summary>A foreign engine: its calls are <see cref="BidOrigin.External"/>.</summary>
        public bool IsExternal => true;

        /// <summary>
        /// How long a started engine has to connect. Generous because an engine may load a model or
        /// an opening book first. An engine started by hand gets the request timeout instead.
        /// </summary>
        public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(90);

        public async Task<SeatBidResult> GetBidAsync(SeatBidRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfDisposed();
                // An engine started for a given auction can never be asked to bid, so a bid request under
                // the key of the board it is still inside is another deal: it is replaced, not consulted.
                if (_connections.TryGetValue(request.Seat, out var givenEngine) && givenEngine.GivenAuction)
                    givenEngine.Abandon();
                string deal = DealKey(request.Dealer, request.Vulnerability, request.Hand);
                var conn = await ConnectionForAsync(request.Seat, request.BoardNumber, deal, givenAuction: false, cancellationToken).ConfigureAwait(false);
                return await conn.GuardAsync(async () =>
                {
                    conn.BeginDecision();
                    await StartBoardIfNeededAsync(conn, request.BoardNumber, deal, request.Dealer, request.Vulnerability, request.Hand, cancellationToken).ConfigureAwait(false);
                    await RelayCallsAsync(conn, request.Dealer, request.Auction, request.AuctionExplanations, cancellationToken).ConfigureAwait(false);

                    // Timed from here: the relay above is transport, this is the engine thinking.
                    var sw = Stopwatch.StartNew();
                    string line = await conn.ReadAsync($"{Full(request.Seat)}'s call", cancellationToken).ConfigureAwait(false);
                    sw.Stop();

                    var (bid, explanation, alert) = conn.ParseCall(line);
                    conn.CallsKnown = request.Auction.Count + 1;
                    if (alert && explanation == null && AlertTextCommand != null)
                        explanation = await ReadAlertTextAsync(conn.Seat, conn.Port, bid, cancellationToken).ConfigureAwait(false);
                    return new SeatBidResult(bid, explanation, conn.EndDecision(), sw.Elapsed, alert);
                }).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<SeatCardResult> GetCardAsync(SeatCardRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfDisposed();
                // Dummy's cards are chosen by declarer, so the connection that answers is the DECIDER's.
                // A card request for a board the engine is not inside, whose auction already holds a call
                // of this seat, is a GIVEN auction: the engine never bid it, and must be told its own calls.
                string deal = DealKey(request.Dealer, request.Vulnerability, request.Hand);
                bool given = !IsInsideBoard(request.Decider, request.BoardNumber, deal)
                    && Enumerable.Range(0, request.Auction.Count).Any(i => SeatAt(request.Dealer, i) == request.Decider);
                var conn = await ConnectionForAsync(request.Decider, request.BoardNumber, deal, given, cancellationToken).ConfigureAwait(false);
                return await conn.GuardAsync(async () =>
                {
                    conn.BeginDecision();
                    await StartBoardIfNeededAsync(conn, request.BoardNumber, deal, request.Dealer, request.Vulnerability, request.Hand, cancellationToken).ConfigureAwait(false);
                    await RelayCallsAsync(conn, request.Dealer, request.Auction, request.AuctionExplanations, cancellationToken).ConfigureAwait(false);

                    var play = new PlayView(request.Contract.Declarer, request.CardsPlayed, request.CardSeats, request.Dummy);
                    await RelayCardsAsync(conn, play, cancellationToken).ConfigureAwait(false);
                    await ShowDummyIfDueAsync(conn, play, cancellationToken).ConfigureAwait(false);

                    int cardIndex = request.CardsPlayed.Count;
                    var player = request.Seat;
                    bool isDummy = player == play.Declarer.GetPartner();
                    if (cardIndex % 4 == 0 && LeadPause > TimeSpan.Zero)
                        await Task.Delay(LeadPause, cancellationToken).ConfigureAwait(false);
                    if (cardIndex % 4 == 0)
                        await conn.SendAsync($"{(isDummy ? "Dummy" : Full(player))} to lead", cancellationToken).ConfigureAwait(false);

                    var sw = Stopwatch.StartNew();
                    string line = await conn.ReadAsync($"{Full(player)}'s card to trick {cardIndex / 4 + 1}", cancellationToken).ConfigureAwait(false);
                    sw.Stop();

                    var card = conn.ParseCard(line, player, isDummy);
                    conn.CardsKnown = cardIndex + 1;
                    return new SeatCardResult(card, 0, conn.EndDecision(), sw.Elapsed);
                }).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Walks every engine this robot holds to the end of the board, ready for the next deal.</summary>
        public async Task OnBoardCompletedAsync(SeatBoardCompletion completion, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(completion);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_disposed) return;

                // Both seats are finished even when one fails, so a fault in one engine does not also
                // strand its partner inside the old board; the first failure is reported afterwards.
                Exception? first = null;
                foreach (var conn in _connections.Values.OrderBy(c => c.Seat))
                {
                    if (conn.Broken || conn.ActiveBoard != completion.BoardNumber) continue;
                    try
                    {
                        await conn.GuardAsync(async () =>
                        {
                            conn.BeginDecision();
                            await RelayCallsAsync(conn, completion.Dealer, completion.Auction, completion.AuctionExplanations, cancellationToken).ConfigureAwait(false);
                            if (completion.Contract != null)
                            {
                                var dummy = completion.Contract.Declarer.GetPartner();
                                var play = new PlayView(completion.Contract.Declarer, completion.CardsPlayed, completion.CardSeats, HandOf(completion.Game, dummy));
                                await RelayCardsAsync(conn, play, cancellationToken).ConfigureAwait(false);
                                await ShowDummyIfDueAsync(conn, play, cancellationToken).ConfigureAwait(false);
                            }
                            await Task.Delay(TimingLinePause, cancellationToken).ConfigureAwait(false);
                            await conn.SendAsync(TimingLine, cancellationToken).ConfigureAwait(false);
                            // ... and nothing follows it too closely either: a "Start of board" queued behind
                            // it would lose its own CRLF to the same trim and never be processed.
                            await Task.Delay(TimingLinePause, cancellationToken).ConfigureAwait(false);
                            conn.EndBoard();
                            conn.EndDecision();
                        }).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        first ??= ex;
                    }
                }

                if (first != null) ExceptionDispatchInfo.Capture(first).Throw();
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Walks DUMMY's engine through the card just played. It is never asked anything during the
        /// play, so until the end of the board nothing else would reach it -- and BBA gives up after
        /// ~85 seconds without a card (see <see cref="ISeatRobotBoardObserver.OnCardPlayedAsync"/>).
        /// The other seats are walked by their own requests, which come at least once a trick.
        /// </summary>
        public async Task OnCardPlayedAsync(SeatBoardCompletion playSoFar, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(playSoFar);
            if (playSoFar.Contract == null) return;
            var declarer = playSoFar.Contract.Declarer;
            var dummy = declarer.GetPartner();

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_disposed || !_connections.TryGetValue(dummy, out var conn)) return;
                if (conn.Broken || conn.ActiveBoard != playSoFar.BoardNumber) return;

                await conn.GuardAsync(async () =>
                {
                    conn.BeginDecision();
                    await RelayCallsAsync(conn, playSoFar.Dealer, playSoFar.Auction, playSoFar.AuctionExplanations, cancellationToken).ConfigureAwait(false);
                    var play = new PlayView(declarer, playSoFar.CardsPlayed, playSoFar.CardSeats, HandOf(playSoFar.Game, dummy));
                    await RelayCardsAsync(conn, play, cancellationToken).ConfigureAwait(false);
                    conn.EndDecision();
                }).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var conn in _connections.Values) conn.Dispose();
            _connections.Clear();
            _gate.Dispose();
        }

        // ------------------------------------------------------------------ Sequencing

        private bool IsInsideBoard(PbnPlayer seat, string boardKey, string deal) =>
            _connections.TryGetValue(seat, out var c) && !c.Broken && c.ActiveBoard == boardKey && c.ActiveDeal == deal;

        /// <summary>
        /// What makes a board the same board to one seat's engine: dealer, vulnerability and the seat's
        /// own cards. The board KEY alone is not enough -- callers number boards per event, so board 1
        /// of today's daily arrives under the key board 1 of an earlier session left its engine inside
        /// (a board nobody walked to its end), and that engine was then asked to bid a deal it was never
        /// dealt (PowerShark, daily 2026-11-22: "the engine has seen 12 calls but the auction has 2").
        /// </summary>
        private static string DealKey(PbnPlayer dealer, PbnVulnerability vulnerability, string hand)
            => $"{dealer}|{vulnerability}|{((hand ?? "").Split('.').Length == 4 ? CardsText(hand!) : hand)}";

        /// <param name="givenAuction">
        /// The board's auction is given (see <see cref="GivenAuctionCommand"/>). Read only when the engine
        /// is not already inside the board -- one that is keeps the mode it started it in.
        /// </param>
        private async Task<Connection> ConnectionForAsync(PbnPlayer seat, string boardKey, string deal, bool givenAuction, CancellationToken cancellationToken)
        {
            // Without a given-auction command there is only one kind of engine; a given auction then
            // fails in RelayCallsAsync, naming what is missing.
            bool wantGiven = givenAuction && GivenAuctionCommand != null && _command != null;

            if (_connections.TryGetValue(seat, out var existing))
            {
                // Inside a board: stale unless it is this board -- same key AND same deal (see DealKey).
                bool otherDeal = existing.ActiveBoard == boardKey && existing.ActiveDeal != deal;
                bool stale = existing.Broken || (existing.ActiveBoard != null && (existing.ActiveBoard != boardKey || otherDeal));
                // Between boards, an engine started in the other mode is replaced: the patched engine can
                // no longer bid for itself, and the ordinary one cannot be told its own calls.
                if (!stale && existing.ActiveBoard == null && existing.GivenAuction != wantGiven) stale = true;
                if (!stale) return existing;

                // A board that failed half-way (an illegal call elsewhere at the table, a timeout) is
                // never reported as finished, so its engines are still inside it. There is no message
                // that takes an engine out of a board it is playing; a fresh engine is the reliable way
                // back, and the failure that caused it has already been reported on that board.
                if (_command == null)
                {
                    string why = existing.Broken ? "its connection broke"
                        : otherDeal ? $"it is still inside a different deal played as board {existing.ActiveBoard}"
                        : $"it is still inside board {existing.ActiveBoard}";
                    throw new InvalidOperationException(
                        $"{Name} at {Full(seat)}: {why}, and it was started by hand, so it cannot be restarted from here. " +
                        $"Restart it pointed at 127.0.0.1:{existing.Port}.");
                }

                existing.Dispose();
                _connections.Remove(seat);
            }

            var conn = await Connection.OpenAsync(this, seat, wantGiven, cancellationToken).ConfigureAwait(false);
            _connections[seat] = conn;
            return conn;
        }

        private static async Task StartBoardIfNeededAsync(
            Connection conn, string boardKey, string deal, PbnPlayer dealer, PbnVulnerability vulnerability, string hand, CancellationToken ct)
        {
            // ConnectionForAsync has already replaced a connection left inside another board or deal.
            if (conn.ActiveBoard == boardKey && conn.ActiveDeal == deal) return;

            await conn.SendAsync("Start of board", ct).ConfigureAwait(false);
            await conn.ExpectAsync("ready for deal", null, ct).ConfigureAwait(false);
            await conn.SendAsync($"Board number {conn.BoardNumberFor(boardKey, dealer, vulnerability)}. Dealer {Full(dealer)}. {VulnerabilityText(vulnerability)} vulnerable.", ct).ConfigureAwait(false);
            await conn.ExpectAsync("ready for cards", null, ct).ConfigureAwait(false);
            await conn.SendAsync(Full(conn.Seat) + CardsText(hand), ct).ConfigureAwait(false);
            conn.BeginBoard(boardKey, deal);
        }

        private static async Task RelayCallsAsync(
            Connection conn, PbnPlayer dealer, IReadOnlyList<string> auction, IReadOnlyList<string?> explanations, CancellationToken ct)
        {
            if (conn.CallsKnown > auction.Count)
                throw conn.Inconsistent($"the engine has seen {conn.CallsKnown} calls but the auction has {auction.Count}");

            for (int i = conn.CallsKnown; i < auction.Count; i++)
            {
                var caller = SeatAt(dealer, i);
                // An engine started for a given auction asks for its own calls like anyone else's.
                if (caller == conn.Seat && !conn.GivenAuction)
                    throw conn.Inconsistent($"call {i + 1} ({auction[i]}) belongs to this seat, but the engine never made it" +
                        (conn.Robot.GivenAuctionCommand == null
                            ? " -- the auction was given, and this engine has no given-auction command (TM_GIVEN_COMMAND) to take its own calls from the host"
                            : ""));

                await conn.ExpectAsync($"ready for {Full(caller)}'s bid", null, ct).ConfigureAwait(false);
                string? explanation = i < explanations.Count ? explanations[i] : null;
                await conn.SendAsync($"{Full(caller)} {CallWords(auction[i])}{conn.ExplanationSuffix(caller, explanation)}", ct).ConfigureAwait(false);
                conn.CallsKnown = i + 1;
            }
        }

        private static async Task RelayCardsAsync(Connection conn, PlayView play, CancellationToken ct)
        {
            if (play.Seats.Count != play.Cards.Count)
                throw conn.Inconsistent($"the table sent {play.Cards.Count} cards but {play.Seats.Count} card seats");
            if (conn.CardsKnown > play.Cards.Count)
                throw conn.Inconsistent($"the engine has seen {conn.CardsKnown} cards but only {play.Cards.Count} were played");

            var dummy = play.Declarer.GetPartner();
            for (int k = conn.CardsKnown; k < play.Cards.Count; k++)
            {
                await ShowDummyIfDueAsync(conn, play, ct).ConfigureAwait(false);

                var player = play.Seats[k];
                var chooser = player == dummy ? play.Declarer : player;
                if (chooser == conn.Seat)
                    throw conn.Inconsistent($"card {k + 1} ({ToWire(play.Cards[k])}) was this seat's to choose, but the engine never chose it");

                int trick = k / 4 + 1;
                await conn.ExpectAsync(
                    $"ready for {Full(player)}'s card to trick {trick}",
                    player == dummy ? $"ready for dummy's card to trick {trick}" : null,
                    ct).ConfigureAwait(false);
                await conn.SendAsync($"{Full(player)} plays {ToWire(play.Cards[k])}", ct).ConfigureAwait(false);
                conn.CardsKnown = k + 1;
            }
        }

        /// <summary>Dummy is shown once, right after the opening lead, to every seat but dummy.</summary>
        private static async Task ShowDummyIfDueAsync(Connection conn, PlayView play, CancellationToken ct)
        {
            if (conn.DummyShown || conn.CardsKnown < 1) return;

            if (conn.Seat != play.Declarer.GetPartner())
            {
                await conn.ExpectAsync("ready for dummy", null, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(play.DummyHand))
                    throw conn.Inconsistent("dummy is due to be shown but the table sent no dummy hand");
                await conn.SendAsync("Dummy" + CardsText(play.DummyHand), ct).ConfigureAwait(false);
            }
            conn.DummyShown = true;
        }

        // ------------------------------------------------------------------ Wire text

        /// <summary>
        /// A PBN hand ("AKQ2.AJ4.KT9.76") as the protocol's card list, without the owner's name:
        /// <c>'s cards : S A K Q 2. H A J 4. D K T 9. C 7 6.</c> -- a void is <c>-</c>, which Q-Plus
        /// requires, and a space follows each suit's full stop, which Meadowlark requires.
        /// </summary>
        internal static string CardsText(string pbnHand)
        {
            string[] suits = (pbnHand ?? "").Split('.');
            if (suits.Length != 4)
                throw new ArgumentException($"Not a PBN hand (S.H.D.C): \"{pbnHand}\"", nameof(pbnHand));

            const string letters = "SHDC";
            var sb = new StringBuilder("'s cards :");
            for (int s = 0; s < 4; s++)
            {
                sb.Append(' ').Append(letters[s]);
                int count = 0;
                foreach (char c in suits[s].Replace("10", "T").ToUpperInvariant())
                {
                    if (c == '-' || char.IsWhiteSpace(c)) continue;
                    sb.Append(' ').Append(c);
                    count++;
                }
                if (count == 0) sb.Append(" -");
                sb.Append('.');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Splits command text into the executable and its arguments. A quoted executable is taken
        /// as quoted; an unquoted one ends at the first <c>.exe</c>, <c>.cmd</c> or <c>.bat</c>
        /// followed by a space, so a path containing spaces needs no quotes.
        /// </summary>
        /// <summary>
        /// Runs <see cref="AlertTextCommand"/> for the engine's alerted call and returns its first non-empty
        /// output line, or null. Never throws (but for cancellation): a bare alert is the fallback, not a failure.
        /// </summary>
        private async Task<string?> ReadAlertTextAsync(PbnPlayer seat, int port, string bid, CancellationToken ct)
        {
            string expanded = AlertTextCommand!
                .Replace(PortPlaceholder, port.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace(SeatPlaceholder, Full(seat), StringComparison.OrdinalIgnoreCase)
                .Replace(SeatIndexPlaceholder, ((int)seat).ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace(CallPlaceholder, bid, StringComparison.OrdinalIgnoreCase);
            var (exe, args) = SplitCommand(expanded);
            bool batch = Path.GetExtension(exe).ToLowerInvariant() is ".cmd" or ".bat";
            var startInfo = new ProcessStartInfo
            {
                FileName = batch ? "cmd.exe" : exe,
                Arguments = batch ? $"/c \"{exe}\"{(args.Length > 0 ? " " + args : "")}" : args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            Process? process = null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(AlertTextTimeout);
            try
            {
                process = Process.Start(startInfo);
                if (process == null) return null;
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                _ = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                string? text = (await stdout.ConfigureAwait(false))
                    .Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
                return string.IsNullOrEmpty(text) ? null : text;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"{Name} at {Full(seat)}: the alert-text command took over {AlertTextTimeout.TotalSeconds:0}s; {bid} goes out with a bare alert.");
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.Error.WriteLine($"{Name} at {Full(seat)}: the alert-text command failed ({ex.Message}); {bid} goes out with a bare alert.");
                return null;
            }
            finally
            {
                if (process != null)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                    process.Dispose();
                }
            }
        }

        internal static (string Exe, string Args) SplitCommand(string command)
        {
            string text = (command ?? "").Trim();
            if (text.StartsWith('"'))
            {
                int close = text.IndexOf('"', 1);
                if (close < 0) throw new ArgumentException($"Unbalanced quote in command: {command}", nameof(command));
                return (text.Substring(1, close - 1), text[(close + 1)..].Trim());
            }

            int end = -1;
            foreach (var extension in new[] { ".exe", ".cmd", ".bat" })
            {
                int at = 0;
                while ((at = text.IndexOf(extension, at, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    int candidate = at + extension.Length;
                    if (candidate == text.Length || text[candidate] == ' ')
                    {
                        if (end < 0 || candidate < end) end = candidate;
                        break;
                    }
                    at = candidate;
                }
            }
            if (end > 0) return (text[..end], text[end..].Trim());

            int space = text.IndexOf(' ');
            return space < 0 ? (text, "") : (text[..space], text[(space + 1)..].Trim());
        }

        private static string CallWords(string call)
        {
            string bid = SeatRobotEncoding.NormaliseBid(call);
            return bid switch
            {
                "Pass" => "passes",
                "X" => "doubles",
                "XX" => "redoubles",
                _ => $"bids {bid[0]}{(bid[1..] == "N" ? "NT" : bid[1..])}",
            };
        }

        private static string ToWire(PbnCard card) => $"{card.Rank.ToChar()}{card.Suit.ToChar()}";

        private static string VulnerabilityText(PbnVulnerability vulnerability) => vulnerability switch
        {
            PbnVulnerability.NS => "N/S",
            PbnVulnerability.EW => "E/W",
            PbnVulnerability.All => "Both",
            _ => "Neither",
        };

        private static string Full(PbnPlayer seat) => seat switch
        {
            PbnPlayer.N => "North",
            PbnPlayer.E => "East",
            PbnPlayer.S => "South",
            PbnPlayer.W => "West",
            _ => throw new ArgumentOutOfRangeException(nameof(seat), seat, "Not a seat."),
        };

        private static PbnPlayer? SeatNamed(string token) => token switch
        {
            "north" => PbnPlayer.N,
            "east" => PbnPlayer.E,
            "south" => PbnPlayer.S,
            "west" => PbnPlayer.W,
            _ => null,
        };

        private static PbnPlayer SeatAt(PbnPlayer dealer, int index) => (PbnPlayer)(((int)dealer + index) % 4);

        /// <summary>
        /// Case- and spacing-insensitive, as TMJob compares: WBridge5 writes its seat in capitals and
        /// pads it to five characters, so it says <c>NORTH ready for  EAST's bid</c>.
        /// </summary>
        private static string Normalise(string text) => Whitespace.Replace(text.Trim(), " ").ToLowerInvariant();

        private static string? HandOf(PbnGame game, PbnPlayer seat)
            => game.Deal != null && game.Deal.Hands.TryGetValue(seat, out var hand) ? hand.ToPbnHandString() : null;

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TableManagerSeatRobot));
        }

        private sealed record PlayView(PbnPlayer Declarer, IReadOnlyList<PbnCard> Cards, IReadOnlyList<PbnPlayer> Seats, string? DummyHand);

        // ------------------------------------------------------------------ One seat's engine

        private sealed class Connection : IDisposable
        {
            private const int TailLength = 40;

            private readonly TableManagerSeatRobot _robot;
            private readonly TcpClient _client;
            private readonly NetworkStream _stream;
            private readonly Process? _engine;
            private readonly byte[] _buffer = new byte[4096];
            private readonly StringBuilder _pending = new();
            private readonly Queue<string> _tail = new();
            private List<string> _decisionLog = new();
            private int _unnumberedBoards;
            private bool _disposed;

            private readonly CrashWatch? _watch;

            private Connection(TableManagerSeatRobot robot, PbnPlayer seat, int port, TcpClient client, Process? engine, bool givenAuction,
                CrashWatch? watch)
            {
                _robot = robot;
                _watch = watch;
                GivenAuction = givenAuction;
                Seat = seat;
                Port = port;
                _client = client;
                _stream = client.GetStream();
                _engine = engine;
            }

            public PbnPlayer Seat { get; }
            public int Port { get; }
            public TableManagerSeatRobot Robot => _robot;

            /// <summary>Started with <see cref="GivenAuctionCommand"/>: it takes its own calls from the host.</summary>
            public bool GivenAuction { get; }
            public int ProtocolVersion { get; private set; }

            /// <summary>Set by any failure: the engine's view of the board can no longer be trusted.</summary>
            public bool Broken { get; private set; }

            /// <summary>Marks the engine for replacement on its next use, as a failure would.</summary>
            public void Abandon() => Broken = true;

            /// <summary>The board this engine is inside, or null between boards.</summary>
            public string? ActiveBoard { get; private set; }

            /// <summary>The deal (<see cref="DealKey"/>) of <see cref="ActiveBoard"/>, or null between boards.</summary>
            public string? ActiveDeal { get; private set; }

            /// <summary>Calls the engine has seen, its own included.</summary>
            public int CallsKnown { get; set; }

            /// <summary>Cards the engine has seen, its own included.</summary>
            public int CardsKnown { get; set; }

            public bool DummyShown { get; set; }

            private string Who => $"{_robot.Name} at {Full(Seat)} (127.0.0.1:{Port})";

            public static async Task<Connection> OpenAsync(TableManagerSeatRobot robot, PbnPlayer seat, bool givenAuction, CancellationToken ct)
            {
                int requested = robot._firstPort.HasValue ? robot._firstPort.Value + (int)seat : 0;
                var listener = new TcpListener(IPAddress.Loopback, requested);
                Process? engine = null;
                try
                {
                    try
                    {
                        listener.Start(1);
                    }
                    catch (SocketException ex)
                    {
                        throw new InvalidOperationException($"{robot.Name} at {Full(seat)}: cannot listen on 127.0.0.1:{requested} -- {ex.Message}", ex);
                    }
                    int port = ((IPEndPoint)listener.LocalEndpoint).Port;

                    string? command = givenAuction ? robot.GivenAuctionCommand : robot._command;
                    var watch = command != null && robot.CrashPattern != null ? new CrashWatch() : null;
                    if (command != null) engine = StartEngine(robot, command, seat, port, watch);

                    var client = await AcceptAsync(robot, command, listener, engine, seat, port, ct).ConfigureAwait(false);
                    client.NoDelay = true;

                    var conn = new Connection(robot, seat, port, client, engine, givenAuction, watch);
                    engine = null; // the connection owns it from here, and stops it on Dispose
                    try
                    {
                        await conn.HandshakeAsync(ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        conn.Dispose();
                        throw;
                    }
                    return conn;
                }
                catch
                {
                    Stop(engine);
                    throw;
                }
                finally
                {
                    listener.Stop();
                }
            }

            private static Process StartEngine(TableManagerSeatRobot robot, string command, PbnPlayer seat, int port, CrashWatch? watch)
            {
                string expanded = command
                    .Replace(PortPlaceholder, port.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                    .Replace(SeatPlaceholder, Full(seat), StringComparison.OrdinalIgnoreCase)
                    .Replace(SeatIndexPlaceholder, ((int)seat).ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                    .Replace(HostPlaceholder, "127.0.0.1", StringComparison.OrdinalIgnoreCase);
                var (exe, args) = SplitCommand(expanded);
                bool batch = Path.GetExtension(exe).ToLowerInvariant() is ".cmd" or ".bat";

                var startInfo = new ProcessStartInfo
                {
                    FileName = batch ? "cmd.exe" : exe,
                    Arguments = batch ? $"/c \"{exe}\"{(args.Length > 0 ? " " + args : "")}" : args,
                    // WBridge5 reads WBRIDGE5.INI from its working directory, and engines generally
                    // look for their data files beside themselves.
                    WorkingDirectory = File.Exists(exe) ? Path.GetDirectoryName(Path.GetFullPath(exe))! : Environment.CurrentDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = false,
                    // Nobody types for it. With this window's own input, a second console robot hangs before it has begun:
                    // the first one waits on the same input (two TMGib, 2026-12-16).
                    RedirectStandardInput = true,
                };
                startInfo.EnvironmentVariables["OMP_NUM_THREADS"] = "2";
                startInfo.EnvironmentVariables["OPENBLAS_NUM_THREADS"] = "1";
                // CrashPattern: the output is read to see a crash the process outlives, and echoed as before.
                if (watch != null)
                {
                    startInfo.RedirectStandardOutput = true;
                    startInfo.RedirectStandardError = true;
                    startInfo.StandardOutputEncoding = Encoding.UTF8;
                    startInfo.StandardErrorEncoding = Encoding.UTF8;
                }

                try
                {
                    var process = Process.Start(startInfo) ?? throw new InvalidOperationException("no process was started");
                    try { process.StandardInput.Close(); } catch (IOException) { }   // gone already
                    if (watch != null)
                    {
                        var pattern = robot.CrashPattern!;
                        process.OutputDataReceived += (_, e) =>
                        {
                            if (e.Data == null) return;
                            Console.WriteLine(e.Data);
                            if (pattern.IsMatch(e.Data)) watch.Suspect(e.Data.Trim());
                        };
                        process.ErrorDataReceived += (_, e) =>
                        {
                            if (e.Data == null) return;
                            Console.Error.WriteLine(e.Data);
                            if (pattern.IsMatch(e.Data)) watch.Suspect(e.Data.Trim());
                        };
                        process.EnableRaisingEvents = true;
                        process.Exited += (_, _) => watch.Trip($"the engine process exited (code {ExitCode(process)})");
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                    }
                    return process;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"{robot.Name} at {Full(seat)}: could not start \"{exe}\": {ex.Message}", ex);
                }
            }

            private static async Task<TcpClient> AcceptAsync(
                TableManagerSeatRobot robot, string? command, TcpListener listener, Process? engine, PbnPlayer seat, int port, CancellationToken ct)
            {
                var wait = engine != null ? robot.ConnectTimeout : robot._requestTimeout;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(wait);

                var accept = listener.AcceptTcpClientAsync(timeout.Token).AsTask();
                while (!accept.IsCompleted)
                {
                    // An engine that dies on start-up (a bad argument, a missing licence) would otherwise
                    // cost the whole connect timeout before anyone learned why.
                    if (engine != null && HasExited(engine))
                    {
                        timeout.Cancel();
                        throw new InvalidOperationException(
                            $"{robot.Name} at {Full(seat)}: the engine exited (code {ExitCode(engine)}) before connecting to 127.0.0.1:{port}. Command: {command}");
                    }
                    await Task.WhenAny(accept, Task.Delay(250, ct)).ConfigureAwait(false);
                }

                try
                {
                    return await accept.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException(engine != null
                        ? $"{robot.Name} at {Full(seat)}: the engine was started but did not connect to 127.0.0.1:{port} within {wait.TotalSeconds:0}s. Command: {command}"
                        : $"{robot.Name} at {Full(seat)}: no Table Manager client connected to 127.0.0.1:{port} within {wait.TotalSeconds:0}s -- start one pointed there.");
                }
            }

            private async Task HandshakeAsync(CancellationToken ct)
            {
                string line = await ReadAsync("the \"Connecting ...\" message", ct).ConfigureAwait(false);
                string norm = Normalise(line);
                if (!norm.StartsWith("connecting ", StringComparison.Ordinal))
                    throw Protocol("expected Connecting \"<team>\" as <seat> using protocol version <n>", line);

                int open = line.IndexOf('"');
                int close = open >= 0 ? line.IndexOf('"', open + 1) : -1;
                string team = open >= 0 && close > open ? line.Substring(open + 1, close - open - 1) : "";

                int asAt = norm.IndexOf(" as ", StringComparison.Ordinal);
                string seatToken = "";
                if (asAt >= 0)
                {
                    string rest = norm[(asAt + 4)..];
                    int usingAt = rest.IndexOf(" using", StringComparison.Ordinal);
                    seatToken = (usingAt >= 0 ? rest[..usingAt] : rest).Trim();
                }

                // ANYPL -- or anything else that is not a seat -- asks the host to choose, and the port
                // already did. An engine that names a DIFFERENT seat was pointed at the wrong port.
                var named = SeatNamed(seatToken);
                if (named != null && named != Seat)
                    throw Protocol($"this port seats {Full(Seat)}, but the engine asked to sit {Full(named.Value)}", line);

                var version = ProtocolVersionPattern.Match(norm);
                if (!version.Success)
                    throw Protocol("the connect message names no protocol version", line);
                int number = int.Parse(version.Groups[1].Value, CultureInfo.InvariantCulture);
                if (!SupportedProtocolVersions.Contains(number))
                    throw new NotSupportedException(
                        $"{Who}: the engine speaks Table Manager protocol version {number}; only {string.Join(" and ", SupportedProtocolVersions)} are supported. " +
                        "(Jack 6.11 announces 20, a dialect of its own.)");
                ProtocolVersion = number;
                _robot.LastProtocolVersion = number;

                await SendAsync($"{Full(Seat)} (\"{team}\") seated", ct).ConfigureAwait(false);
                await ExpectAsync("ready for teams", null, ct).ConfigureAwait(false);
                var (ns, ew) = Seat.IsNorthSouth() ? (_robot.Name, "Opponents") : ("Opponents", _robot.Name);
                await SendAsync($"Teams : N/S : \"{ns}\" E/W : \"{ew}\"", ct).ConfigureAwait(false);
                await ExpectAsync("ready to start", null, ct).ConfigureAwait(false);
            }

            public void BeginBoard(string boardKey, string deal)
            {
                ActiveBoard = boardKey;
                ActiveDeal = deal;
                CallsKnown = 0;
                CardsKnown = 0;
                DummyShown = false;
            }

            public void EndBoard() { ActiveBoard = null; ActiveDeal = null; }

            /// <summary>
            /// The number the protocol carries -- an integer. A PBN board tag need not be one, so a tag with no
            /// digits is numbered by arrival instead.
            /// </summary>
            public int BoardNumberFor(string boardKey, PbnPlayer dealer, PbnVulnerability vulnerability)
            {
                string digits = new(boardKey.Where(char.IsDigit).ToArray());
                if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n <= 0)
                    return ++_unnumberedBoards;
                return n <= _robot.MaxWireBoardNumber ? n : StandardBoardFor(dealer, vulnerability, n);
            }

            /// <summary>
            /// The board 1-16 with this dealer and vulnerability in the standard cycle, so an engine that
            /// derives either from the number agrees with the line that states them. Only the number on
            /// the wire changes; the board's key, the PBN and the reports keep the real one.
            /// </summary>
            private static int StandardBoardFor(PbnPlayer dealer, PbnVulnerability vulnerability, int n)
            {
                PbnVulnerability[] cycle =
                {
                    PbnVulnerability.None, PbnVulnerability.NS, PbnVulnerability.EW, PbnVulnerability.All,
                    PbnVulnerability.NS, PbnVulnerability.EW, PbnVulnerability.All, PbnVulnerability.None,
                    PbnVulnerability.EW, PbnVulnerability.All, PbnVulnerability.None, PbnVulnerability.NS,
                    PbnVulnerability.All, PbnVulnerability.None, PbnVulnerability.NS, PbnVulnerability.EW,
                };
                PbnPlayer[] dealers = { PbnPlayer.N, PbnPlayer.E, PbnPlayer.S, PbnPlayer.W };
                for (int b = 1; b <= 16; b++)
                {
                    if (dealers[(b - 1) % 4] == dealer && cycle[b - 1] == vulnerability) return b;
                }
                return (n - 1) % 16 + 1;
            }

            /// <summary>
            /// Only a version-19 engine is told what a call meant, and only an OPPONENT's call: partner's
            /// meaning is agreed, and a version-18 engine would read the text as part of the call.
            /// </summary>
            public string ExplanationSuffix(PbnPlayer caller, string? explanation)
            {
                if (ProtocolVersion < 19 || !_robot.SendExplanations || caller.IsNorthSouth() == Seat.IsNorthSouth())
                    return "";
                return AnnouncementSuffix(explanation, _robot.SendAlerts);
            }

            public (string Bid, string? Explanation, bool Alert) ParseCall(string line)
            {
                string seat = Full(Seat).ToLowerInvariant();
                if (!Normalise(line).StartsWith(seat + " ", StringComparison.Ordinal))
                    throw Protocol($"expected {Full(Seat)}'s call", line);

                // "West bids 2C Alert. Strong and artificial" / "... Infos. text", as TMJob reads them. Either
                // marker may come first: WBridge5 with Olympus=1 and the alert patch sends "SOUTH bids 2NT
                // Infos.C=2-5,...,Total=11-16. Alert.". Shark Bridge (its 2026-11-24 build, alerts on) uses its
                // own markers, glued to the call: "South bids 2DAlert: Type: '...' ShortConv: '...' Conv: ''
                // Explanation: '...'" for an alerted call, "South bids 3C Alertinfo: ..." for one it explains
                // without alerting. ("alert:" is not found inside "alertinfo:", so the two cannot be confused.)
                // The call ends at the first marker; the explanation is the text after any of them.
                string text = line.Trim();
                var found = new List<(int At, int Length)>();
                bool alert = false, sharkMarker = false;
                foreach (var (marker, alerts) in CallMarkers)
                {
                    int at = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                    if (at < 0) continue;
                    found.Add((at, marker.Length));
                    alert |= alerts;
                    sharkMarker |= marker.EndsWith(':');
                }
                string? explanation = null;
                if (found.Count > 0)
                {
                    var marks = found.OrderBy(f => f.At).ToArray();
                    var segments = marks.Select((m, k) =>
                        text[(m.At + m.Length)..(k + 1 < marks.Length ? marks[k + 1].At : text.Length)].Trim());
                    explanation = string.Join(" ", segments.Where(s => s.Length > 0));
                    text = text[..marks[0].At];
                }
                // WBridge5 with Olympus=1 describes every call of its own this way.
                if (DescribeOlympusInfos(explanation) is { } described) explanation = described;
                // Only behind Shark's own markers: the comma form would also match another engine's free text.
                else if (sharkMarker && DescribeSharkAlert(explanation) is { } shark) explanation = shark;

                string call = Normalise(text).TrimEnd('.').Trim();
                string bid;
                if (call.EndsWith(" passes", StringComparison.Ordinal)) bid = "Pass";
                else if (call.EndsWith(" redoubles", StringComparison.Ordinal)) bid = "XX";
                else if (call.EndsWith(" doubles", StringComparison.Ordinal)) bid = "X";
                else
                {
                    int bids = call.IndexOf(" bids ", StringComparison.Ordinal);
                    if (bids < 0)
                        throw Protocol($"expected {Full(Seat)}'s call (bids, passes, doubles or redoubles)", line);
                    bid = SeatRobotEncoding.NormaliseBid(call[(bids + 6)..].Trim());
                }

                return (bid, string.IsNullOrWhiteSpace(explanation) ? null : explanation, alert);
            }

            public PbnCard ParseCard(string line, PbnPlayer player, bool isDummy)
            {
                string norm = Normalise(line);
                int at = norm.IndexOf(" plays ", StringComparison.Ordinal);
                if (at < 0)
                    throw Protocol($"expected \"{Full(player)} plays <card>\"", line);

                // Dummy's card names dummy's seat, which is how TMJob reads it; "Dummy" is the same card.
                string who = norm[..at];
                if (who != Full(player).ToLowerInvariant() && !(isDummy && who == "dummy"))
                    throw Protocol($"expected a card from {Full(player)}'s hand", line);

                string card = norm[(at + 7)..].Split('.')[0].Trim().ToUpperInvariant().Replace("10", "T");
                if (card.Length != 2)
                    throw Protocol("unreadable card", line);

                // The wire is rank then suit ("5C"); SeatRobotEncoding reads suit then rank.
                return SeatRobotEncoding.ParseCard($"{card[1]}{card[0]}", player);
            }

            // -------------------------------------------------------------- Transport

            public async Task<T> GuardAsync<T>(Func<Task<T>> body)
            {
                try
                {
                    return await body().ConfigureAwait(false);
                }
                catch
                {
                    Broken = true;
                    throw;
                }
            }

            public async Task GuardAsync(Func<Task> body)
            {
                try
                {
                    await body().ConfigureAwait(false);
                }
                catch
                {
                    Broken = true;
                    throw;
                }
            }

            public async Task ExpectAsync(string expected, string? alternative, CancellationToken ct)
            {
                string line = await ReadAsync($"\"{Full(Seat)} {expected}\"", ct).ConfigureAwait(false);
                string got = Normalise(line);
                if (got == Normalise($"{Full(Seat)} {expected}")) return;
                if (alternative != null && got == Normalise($"{Full(Seat)} {alternative}")) return;
                throw Protocol($"expected \"{Full(Seat)} {expected}\"", line);
            }

            public async Task<string> ReadAsync(string waitingFor, CancellationToken ct)
            {
                // The engine process exiting ends the wait at once; a CrashPattern line ends it after CrashGrace of
                // silence (seen before this wait or during it), as the same line also marks every board's end.
                using var timeout = _watch != null
                    ? CancellationTokenSource.CreateLinkedTokenSource(ct, _watch.Token)
                    : CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(_robot._requestTimeout);
                using var suspected = _watch?.OnSuspect(() =>
                {
                    try { timeout.CancelAfter(_robot.CrashGrace); } catch (ObjectDisposedException) { }
                });
                try
                {
                    while (true)
                    {
                        string line = await ReadRawLineAsync(timeout.Token).ConfigureAwait(false);
                        // The engine is still talking: a CrashPattern line so far was a board ending, not a crash.
                        if (_watch?.ClearSuspect() == true)
                        {
                            Record("   (the engine's exit line was a board end: it went on)");
                            timeout.CancelAfter(_robot._requestTimeout);
                        }
                        string norm = Normalise(line);
                        if (norm.Length == 0) continue;

                        // Discarded by TMJob too (AsyncTableHost.GetMessage), plus Jack's keep-alive.
                        if (norm.EndsWith(" received dummy", StringComparison.Ordinal) || norm.Contains("heartbeat", StringComparison.Ordinal))
                        {
                            Record($"<- {line}   (ignored)");
                            continue;
                        }

                        Record($"<- {line}");
                        return line;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && _watch?.Reason is { } crash)
                {
                    Broken = true;
                    throw new EngineCrashedException(
                        $"{Who}: the engine crashed while waiting for {waitingFor} -- \"{crash}\".{TailText()}");
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"{Who}: nothing within {_robot._requestTimeout.TotalMinutes:0.#} min while waiting for {waitingFor}.{EngineExitText()}{TailText()}");
                }
                catch (IOException ex)
                {
                    // Watched (CrashPattern): an engine that dies and takes the connection with it is a crash too --
                    // TMGib in GIB's Windows container exits (code 1) when GIB does, rather than staying silent.
                    if (CrashReason() is { } crash)
                    {
                        Broken = true;
                        throw new EngineCrashedException(
                            $"{Who}: the engine crashed while waiting for {waitingFor} -- {crash}.{TailText()}");
                    }
                    throw new IOException($"{Who}: the connection closed while waiting for {waitingFor}.{EngineExitText()}{TailText()}", ex);
                }
            }

            /// <summary>
            /// Why a watched engine is gone, once its connection has failed: the crash line it printed, or its exit
            /// (waited for briefly, as the socket can close a moment before the process is reaped). Null: not watched,
            /// or still running.
            /// </summary>
            private string? CrashReason()
            {
                if (_watch == null) return null;
                if (_watch.Reason is { } seen) return $"\"{seen}\"";
                try
                {
                    if (_engine != null && _engine.WaitForExit(2000)) return $"the engine exited with code {ExitCode(_engine)}";
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                return _watch.Reason is { } late ? $"\"{late}\"" : null;
            }

            public async Task SendAsync(string text, CancellationToken ct)
            {
                Record($"-> {text}");
                byte[] bytes = Encoding.Latin1.GetBytes(text + "\r\n");
                try
                {
                    await _stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                    await _stream.FlushAsync(ct).ConfigureAwait(false);
                }
                catch (IOException ex)
                {
                    if (CrashReason() is { } crash)
                    {
                        Broken = true;
                        throw new EngineCrashedException($"{Who}: the engine crashed before \"{text}\" could be sent -- {crash}.{TailText()}");
                    }
                    throw new IOException($"{Who}: could not send \"{text}\".{EngineExitText()}{TailText()}", ex);
                }
            }

            private async Task<string> ReadRawLineAsync(CancellationToken ct)
            {
                while (true)
                {
                    for (int i = 0; i < _pending.Length; i++)
                    {
                        if (_pending[i] != '\n') continue;
                        string line = _pending.ToString(0, i).TrimEnd('\r');
                        _pending.Remove(0, i + 1);
                        return line;
                    }

                    int read = await _stream.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                    if (read == 0) throw new IOException("closed by the engine");
                    _pending.Append(Encoding.Latin1.GetString(_buffer, 0, read));
                }
            }

            public void BeginDecision() => _decisionLog = new List<string>();

            /// <summary>Every line exchanged for this decision, oldest first -- the robot's decision log.</summary>
            public IReadOnlyList<string> EndDecision()
            {
                var log = _decisionLog;
                _decisionLog = new List<string>();
                return log;
            }

            public Exception Protocol(string expectation, string actual)
                => new InvalidOperationException($"{Who}, Table Manager protocol: {expectation}, got \"{actual}\".{TailText()}");

            public Exception Inconsistent(string what)
                => new InvalidOperationException($"{Who}: out of step with the table -- {what}.{TailText()}");

            private void Record(string entry)
            {
                _decisionLog.Add(entry);
                _tail.Enqueue(entry);
                while (_tail.Count > TailLength) _tail.Dequeue();
            }

            private string TailText()
                => _tail.Count == 0
                    ? ""
                    : Environment.NewLine + "  Last exchanges on this connection:" + Environment.NewLine
                      + string.Join(Environment.NewLine, _tail.Select(t => "    " + t));

            private string EngineExitText()
                => _engine != null && HasExited(_engine) ? $" The engine exited with code {ExitCode(_engine)}." : "";

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;

                // Engines that honour it (TMGib) leave on their own; the rest are stopped below.
                try
                {
                    if (!Broken && _client.Connected)
                    {
                        byte[] bye = Encoding.Latin1.GetBytes("End of session\r\n");
                        _stream.WriteTimeout = 1000;
                        _stream.Write(bye, 0, bye.Length);
                    }
                }
                catch
                {
                    // The engine is going away regardless.
                }

                // Stop the engine BEFORE closing our end. WBridge5 ignores "End of session", and an
                // engine that sees the socket drop under it puts up a modal Winsock 10054 box (with
                // the Windows error sound) in the second before it is killed -- once per replaced
                // engine, so once per probe in Brill.RobotProbe. Killed first, it never sees the drop.
                Stop(_engine);
                try { _client.Close(); } catch { /* already gone */ }
            }

            private static void Stop(Process? engine)
            {
                if (engine == null) return;
                try
                {
                    // entireProcessTree: an engine started through a .cmd, or one that spawns its own
                    // solver (TMGib starts GIB), would otherwise outlive the match.
                    if (!engine.WaitForExit(1000)) engine.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Already exited, or not ours to stop.
                }
                try { engine.Dispose(); } catch { /* nothing left to release */ }
            }

            private static bool HasExited(Process engine)
            {
                try { return engine.HasExited; } catch { return true; }
            }

            private static string ExitCode(Process engine)
            {
                try { return engine.ExitCode.ToString(CultureInfo.InvariantCulture); } catch { return "unknown"; }
            }
        }

        /// <summary>
        /// One engine's crash (<see cref="CrashPattern"/>). Its exit is certain (<see cref="Trip"/>, cancels
        /// <see cref="Token"/>); a crash line is only suspected (<see cref="Suspect"/>) until the engine goes on talking
        /// (<see cref="ClearSuspect"/>) -- the waiting read gives it <see cref="CrashGrace"/>.
        /// </summary>
        private sealed class CrashWatch
        {
            private readonly CancellationTokenSource _tripped = new();
            private readonly object _gate = new();
            private string? _reason;
            private string? _suspect;
            private Action? _onSuspect;

            public CancellationToken Token => _tripped.Token;

            /// <summary>Why the engine is taken to have crashed: its exit, else the crash line still unanswered.</summary>
            public string? Reason
            {
                get { lock (_gate) return _reason ?? _suspect; }
            }

            public void Trip(string reason)
            {
                lock (_gate)
                {
                    if (_reason != null) return;
                    _reason = reason;
                }
                try { _tripped.Cancel(); } catch (ObjectDisposedException) { }
            }

            public void Suspect(string line)
            {
                Action? notify;
                lock (_gate)
                {
                    _suspect ??= line;
                    notify = _onSuspect;
                }
                notify?.Invoke();
            }

            /// <summary>True when a suspected crash line was cleared.</summary>
            public bool ClearSuspect()
            {
                lock (_gate)
                {
                    if (_suspect == null) return false;
                    _suspect = null;
                    return true;
                }
            }

            /// <summary>
            /// Calls <paramref name="notify"/> on a crash line, at once if one is already unanswered, until disposed.
            /// One waiting read at a time (a connection's reads are sequential).
            /// </summary>
            public IDisposable OnSuspect(Action notify)
            {
                bool already;
                lock (_gate)
                {
                    _onSuspect = notify;
                    already = _suspect != null;
                }
                if (already) notify();
                return new Unsubscribe(this, notify);
            }

            private sealed class Unsubscribe(CrashWatch watch, Action notify) : IDisposable
            {
                public void Dispose()
                {
                    lock (watch._gate)
                        if (watch._onSuspect == notify) watch._onSuspect = null;
                }
            }
        }
    }

    /// <summary>
    /// A Table Manager engine crashed while a request waited on it (<see cref="TableManagerSeatRobot.CrashPattern"/>):
    /// its seat is no longer in the board, and the robot replaces its engines on the next request.
    /// </summary>
    public sealed class EngineCrashedException : InvalidOperationException
    {
        public EngineCrashedException(string message) : base(message) { }
    }
}
