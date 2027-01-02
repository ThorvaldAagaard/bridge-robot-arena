using System.Text.Json;
using SeatApi;
using Abra.Pbn;

// A Seat Robot API server (the Seat Robot API) in front of one Table Manager engine.
//
// Every request is turned back into the SeatBidRequest / SeatCardRequest that Abra.SeatMatch
// would have handed TableManagerSeatRobot in-process, and that robot does the rest: it starts
// one engine per seat, deals it the board and relays the calls and cards it has not yet seen.
//
// NOT stateless, unlike the spec asks (section 6): a Table Manager engine cannot be told to re-make its own
// earlier decisions, so a request must continue the board its seat is in. A request for another board restarts
// that seat's engine. One server therefore serves ONE room of ONE match at a time -- which is how the Docker
// round robin uses it (one container per team per room).
//
// Settings (environment):
//   TM_COMMAND   starts one engine; {port} {seat} {seatindex} {host} are filled in.
//                e.g. "/opt/wbridge5/wb5.sh {port}"            (required)
//   TM_NAME      shown in GET / and announced as the team name    (default "TM engine")
//   TM_SYSTEM    the system name the engine plays                 (default = TM_NAME)
//   TM_TIMEOUT_S how long one engine message may take, seconds    (default 300)
//   TM_EXPLANATIONS 0 sends the engine no opponents' explanations and no alerts (default: sent,
//                unless the command is one known to die on them)
//   TM_ALERTS    0 sends an opponent's alerted call as "Infos. text", without "Alert." -- for an
//                engine that stops for a human on an alert (Brill.RobotProbe --alerts finds out).
//                Either switch makes GET / say manualAlerts
//   TM_ALERT_TEXT_CMD  run when the engine's own call arrives alerted with no text; its first output line
//                becomes the explanation ({port} {seat} {seatindex} {call}). For Micro Bridge, which shows the
//                meaning only on its screen: "powershell ... C:\mb\microbridge-alert-text.ps1 -Port {port}
//                -Seat {seat} -Call {call}". TM_ALERT_TEXT_TIMEOUT_S: default 15
//   TM_GIVEN_COMMAND  starts one engine that takes its OWN calls from the host, for a board whose auction
//                is given (declare-only / defend-only, Brill bidding with the engine playing); same
//                placeholders. Unset: such a board fails. WBridge5: Wbridge5-given.exe, made by
//   TM_LEAD_PAUSE_MS  waited before every "[Player] to lead", the protocol's end-of-trick pause.
//                Default: 1000 for Blue Chip Bridge (recognised by its command), else 0
//   TM_VERSION   the engine's version, reported as GET / "version" (the Seat Robot API, "Please say which
//                build is answering"). Unset: read from TM_VERSION_FILE, the engine's program (BBA.exe),
//                which follows an update of the robot; else from TM_COMMAND's program when that is an .exe
//   TM_VERSION_FILE  the program whose version stamp is reported (a file without one: its date)
//   TM_PLAYS     the cards the engine can be entered with, comma-separated, for GET / playsSystems
//                (the Seat Robot API section 3, "Several cards"; default TM_SYSTEM); the first is the default.
//                An entry "Card=value" plays that card by setting TM_CARD_ENV to value when a request's
//                ourSystem names it, e.g. TM_CARD_ENV=SHARK_CARD, TM_PLAYS=Shark-Sayc=Shark,Brill-21GF=Brill.
//                A request naming another card restarts the engines, as another opponent does
//   TM_CARD_ENV  the launcher's own-card setting the TM_PLAYS values go to (BBA_CARD, SHARK_CARD, ...)
//   TM_THEIRS    the card GET / "defaults" names for theirSystem / theirCarding: what the engines read the
//                opponents as when no request names them (default Brill-21GF, the seat scripts' default)
//   TM_CC_DIR, TM_SYSTEMS_DIR  where GET /cc and GET /carding find <name>.bbsa and */carding.json
//                (default: cc/ and Systems/ beside this program, published with it)
//   TM_LOG_DIR   also write every log line to <dir>/Trace-<UTC date>.txt, each line opening with its
//                ISO-8601 UTC time -- the format Match Control reads for a match's logs (engines.json
//                "logDirs", Brill.MatchControl/TraceLogs.cs). Unset: the console only
//   TM_PLAY_URL  a Seat Robot API server that plays the CARDS instead of the engine, e.g. a Brill.Service
//                (http://127.0.0.1:5480). For an engine that bids over Table Manager but has no fair card play
//                of its own.
//                /lead and /play go there with the caller's query unchanged; the engines bid and are left at
//                the end of the auction, so the next board's /bid restarts them. Unset: the engine plays
//   TM_PLAY_QUERY  added to every forwarded card request, e.g. "engine=cardbot"
//   TM_CRASH_PATTERN  a regex for a line of the engine's console output that says it crashed while its process lives
//                on -- TMGib's "GIB exited <code>" -- so the request fails after 10 s of silence instead of after
//                TM_TIMEOUT_S (TableManagerSeatRobot.CrashPattern / CrashGrace: TMGib prints the same line at every
//                board end, so a line from the engine after it clears it). The engine process exiting fails at once.
//                Unset: not watched
//   TM_FALLBACK_COMMAND  with TM_CRASH_PATTERN: after a crash, the engines are started again with this command, the
//                board's calls and cards so far are replayed into them (each must come out as before), and the request
//                is asked again. That board is finished on it; the next board goes back to TM_COMMAND. GIB 6.20 crashes
//                at some positions with 100 declarer simulations and not with 50 (board 15 of the December round
//                robin): its fallback is the same command with --simdecl 50. A second crash on the board fails at once
//   ASPNETCORE_URLS  where to listen                               (default http://0.0.0.0:8080)
//
// opponentCard (2026-12-10, Match Control's own parameter): a card name from readsSystems that wins over the
// players' names -- sent when the opponents were entered with a card other than their robot's default.
//
// THE OPPONENT AND THE SCORING, PER REQUEST (2026-11-16). A Table Manager engine takes its cards and
// scoring when it starts, so they are fixed per engine, not per request. GET / advertises the shared
// system names (readsSystems, cardings) and "players": true; each request then says who the opponents
// are -- their player name when it is a known robot (a team suffix like "-A" dropped), else a robot
// that plays their theirSystem (SharedNames) -- and matchtype says the scoring. They reach the engine's
// launcher as ABRA_OPPONENT (a robot name, as the round robin's card tables use) and ABRA_SCORING (IMP or
// MP) in its environment, and as BRILL_... for launchers from before ABRA; a request that changes them restarts the engines. A request that
// says nothing leaves the engines as they are, which at first is the container's own settings.

string command = Environment.GetEnvironmentVariable("TM_COMMAND") ?? "";
if (string.IsNullOrWhiteSpace(command))
{
    Console.Error.WriteLine("TM_COMMAND is not set: it is the command that starts one engine, e.g. \"/opt/wbridge5/wb5.sh {port}\".");
    return 2;
}
string name = Environment.GetEnvironmentVariable("TM_NAME") is { Length: > 0 } n ? n : "TM engine";
string system = Environment.GetEnvironmentVariable("TM_SYSTEM") is { Length: > 0 } s ? s : name;
string? engineVersion = Environment.GetEnvironmentVariable("TM_VERSION") is { Length: > 0 } ver ? ver.Trim()
    : Environment.GetEnvironmentVariable("TM_VERSION_FILE") is { Length: > 0 } versionFile ? FileVersion(versionFile.Trim())
    : ExeVersion(command);
Log($"{name}: version {engineVersion ?? "not known (set TM_VERSION or TM_VERSION_FILE)"}");
// The model every answer names (the Seat Robot API, optional "model"): the engine and its version, so a match
// record says what answered behind this URL ("QPlus 17.3") rather than "no answer named its model".
string model = engineVersion is { Length: > 0 } ? $"{name} {engineVersion}" : name;
int timeoutSeconds = int.TryParse(Environment.GetEnvironmentVariable("TM_TIMEOUT_S"), out var t) && t > 0 ? t : 300;
// Opponents' explanations (protocol 19): sent unless TM_EXPLANATIONS=0, or the command is one SeatMatch
// knows dies on them. RoboBridge's GUI client closes the connection on one, and behind a launcher
// script its command is not recognised, so its image sets TM_EXPLANATIONS=0.
bool sendExplanations = Environment.GetEnvironmentVariable("TM_EXPLANATIONS") is { Length: > 0 } x
    ? x is not ("0" or "false" or "False" or "no")
    : !TableManagerSeatRobot.RejectsExplanations(command);
// Alerts (protocol 19 "Alert."), apart from the explanations ("Infos."): an alert says the call is
// artificial, an explanation what it means, and a call may have both.
bool sendAlerts = sendExplanations && (Environment.GetEnvironmentVariable("TM_ALERTS") is not { Length: > 0 } al
    || al is not ("0" or "false" or "False" or "no"));
string? alertTextCommand = Environment.GetEnvironmentVariable("TM_ALERT_TEXT_CMD") is { Length: > 0 } atc ? atc : null;
string? givenAuctionCommand = Environment.GetEnvironmentVariable("TM_GIVEN_COMMAND") is { Length: > 0 } gac ? gac : null;
// The protocol's one-second pause before "[Player] to lead" (TableManagerSeatRobot.LeadPause): on for
// Blue Chip Bridge by its command, else TM_LEAD_PAUSE_MS (0 = none).
var leadPause = int.TryParse(Environment.GetEnvironmentVariable("TM_LEAD_PAUSE_MS"), out var lpm) && lpm >= 0
    ? TimeSpan.FromMilliseconds(lpm)
    : TableManagerSeatRobot.NeedsLeadPause(command) ? TableManagerSeatRobot.ProtocolLeadPause : TimeSpan.Zero;
var alertTextTimeout = TimeSpan.FromSeconds(
    int.TryParse(Environment.GetEnvironmentVariable("TM_ALERT_TEXT_TIMEOUT_S"), out var ats) && ats > 0 ? ats : 15);
// The cards from another server (TM_PLAY_URL): the engine only bids.
string? playUrl = Environment.GetEnvironmentVariable("TM_PLAY_URL") is { Length: > 0 } pu ? pu.Trim().TrimEnd('/') : null;
string playQuery = Environment.GetEnvironmentVariable("TM_PLAY_QUERY") is { Length: > 0 } pq ? pq.Trim().TrimStart('&', '?') : "";
var playClient = playUrl == null ? null : new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
if (playUrl != null) Log($"{name}: the cards are played by {playUrl}{(playQuery.Length > 0 ? " with " + playQuery : "")}, not the engine");

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
    builder.WebHost.UseUrls("http://0.0.0.0:8080");
builder.Logging.SetMinimumLevel(LogLevel.Warning);

var app = builder.Build();
// TM_PLAYS entries are "Card" or "Card=value": the value is what the launcher's own-card setting (TM_CARD_ENV)
// is set to for that card. A card with no value plays the container's own setting.
var playEntries = PlayedCards.Parse(Environment.GetEnvironmentVariable("TM_PLAYS") is { Length: > 0 } pl ? pl : system);
string[] plays = playEntries.Select(e => e.Card).ToArray();
string? cardEnv = Environment.GetEnvironmentVariable("TM_CARD_ENV") is { Length: > 0 } ce ? ce.Trim() : null;
string? containerCard = cardEnv == null ? null : Environment.GetEnvironmentVariable(cardEnv);
if (playEntries.Any(e => e.Value != null) && cardEnv == null)
{
    Console.Error.WriteLine("TM_PLAYS gives a launcher value for a card (Card=value) but TM_CARD_ENV, the setting it goes to, is not set.");
    return 2;
}
// GET / "defaults" theirSystem / theirCarding: the card the engines read the opponents with when no request names
// them. The launchers' own default opponent is Brill (BBA, Micro Bridge, Q-Plus, Ray's, Shark seat scripts).
string theirsDefault = Environment.GetEnvironmentVariable("TM_THEIRS") is { Length: > 0 } th ? th.Trim() : "Brill-21GF";
SeatQuery.Plays = plays;

// A crash the engine's process outlives, and the command a crashed board is finished with (TM_CRASH_PATTERN,
// TM_FALLBACK_COMMAND).
var crashPattern = Environment.GetEnvironmentVariable("TM_CRASH_PATTERN") is { Length: > 0 } cp
    ? new System.Text.RegularExpressions.Regex(cp, System.Text.RegularExpressions.RegexOptions.CultureInvariant)
    : null;
string? fallbackCommand = crashPattern != null && Environment.GetEnvironmentVariable("TM_FALLBACK_COMMAND") is { Length: > 0 } fc ? fc : null;
if (crashPattern != null)
    Log($"{name}: a crash is \"{crashPattern}\" in the engine's output"
        + (fallbackCommand != null ? $"; the board is then finished with: {fallbackCommand}" : "; the request then fails at once"));

// The engines, and the opponent and scoring they were started with ("" = the container's own settings).
// Replaced, under the lock, when a request asks for others.
TableManagerSeatRobot NewRobot(string? withCommand = null) => new(name, withCommand ?? command, firstPort: null, TimeSpan.FromSeconds(timeoutSeconds))
{
    SendExplanations = sendExplanations,
    SendAlerts = sendAlerts,
    AlertTextCommand = alertTextCommand,
    GivenAuctionCommand = givenAuctionCommand,
    AlertTextTimeout = alertTextTimeout,
    LeadPause = leadPause,
    CrashPattern = crashPattern,
};
var robot = NewRobot();
// What the engines have decided on the board in play, in order, to replay into new engines after a crash; and the
// board being finished on the fallback command (null: none).
var history = new BoardHistory();
string? fallbackBoard = null;
string currentOpponent = "", currentScoring = "";
// The card its own side plays ("" = the container's own setting, which is plays[0] unless the container says
// otherwise), and the value TM_CARD_ENV has for it.
string currentCard = "";
string? currentCardValue = containerCard;
var settingsLock = new SemaphoreSlim(1, 1);
app.Lifetime.ApplicationStopping.Register(() => robot.Dispose());

// The launcher value for the card a request names: its TM_PLAYS value, else the container's own setting.
string? CardValueFor(string card)
    => card.Length == 0 ? currentCardValue : playEntries.First(e => e.Card == card).Value ?? containerCard;

// The engines for this request: restarted first if it names another opponent, scoring or card of its own.
async Task<TableManagerSeatRobot> RobotFor(SeatQuery q)
{
    string opponent = q.Opponent ?? currentOpponent, scoring = q.Scoring ?? currentScoring;
    string card = q.OurCard ?? currentCard;
    string? cardValue = CardValueFor(card);
    if (opponent == currentOpponent && scoring == currentScoring && cardValue == currentCardValue
        && (fallbackBoard == null || fallbackBoard == q.Board)) return robot;
    await settingsLock.WaitAsync();
    try
    {
        cardValue = CardValueFor(card);
        if (fallbackBoard != null && fallbackBoard != q.Board)
        {
            Log($"board {q.Board}: back to the usual command after board {fallbackBoard} was finished on the fallback");
            robot.Dispose();
            robot = NewRobot();
            fallbackBoard = null;
            history.Clear();
        }
        if (opponent != currentOpponent || scoring != currentScoring || cardValue != currentCardValue)
        {
            Log($"opponent {Show(currentOpponent)} -> {Show(opponent)}, scoring {Show(currentScoring)} -> {Show(scoring)}"
                + (cardValue != currentCardValue ? $", card {Show(currentCard)} -> {Show(card)} ({cardEnv}={cardValue})" : "")
                + ": restarting the engines");
            robot.Dispose();
            // Engines inherit this process's environment when they are started, so these reach the launcher.
            Environment.SetEnvironmentVariable("ABRA_OPPONENT", opponent.Length > 0 ? opponent : null);
            // Launchers from before ABRA know the card GIB-BBO only as the robot GIB.
            Environment.SetEnvironmentVariable("BRILL_OPPONENT", opponent.Length == 0 ? null : opponent == SharedNames.GibCard ? "GIB" : opponent);
            foreach (string owner in new[] { "ABRA", "BRILL" }) Environment.SetEnvironmentVariable(owner + "_SCORING", scoring.Length > 0 ? scoring : null);
            if (cardEnv != null) Environment.SetEnvironmentVariable(cardEnv, cardValue);
            robot = NewRobot();
            history.Clear();
            currentOpponent = opponent; currentScoring = scoring; currentCard = card; currentCardValue = cardValue;
        }
        return robot;
    }
    finally { settingsLock.Release(); }

    static string Show(string s) => s.Length > 0 ? s : "(container default)";
}

// CORS: the daily's engine boards are played by a BROWSER, which refuses to hand a reply to the page unless it
// carries this header. Sent here so no nginx shim is needed in front. The requests are simple GETs, but a
// preflight is answered too, in case a caller adds a header.
app.Use(async (http, next) =>
{
    http.Response.Headers["Access-Control-Allow-Origin"] = "*";
    if (HttpMethods.IsOptions(http.Request.Method))
    {
        http.Response.Headers["Access-Control-Allow-Methods"] = "GET, OPTIONS";
        http.Response.Headers["Access-Control-Allow-Headers"] = "*";
        http.Response.StatusCode = StatusCodes.Status204NoContent;
        return;
    }
    await next(http);
});

app.MapGet("/", () => Results.Json(new
{
    name,
    // The robot's own name and version (TM_VERSION / TM_VERSION_FILE), so a match header and the live page
    // name what played: "QPlus 17.1". `via` says it is a Table Manager robot seated by this server.
    engine = name,
    version = engineVersion,
    default_model = model,
    via = "Abra.TmSeatApi (Table Manager)",
    playsSystems = plays,
    // Every shared name it can be told the opponents with (SharedNames), and the players' names, which
    // say which robot they are when one name covers several (SAYC: RoboBridge, Ray's, Bridge Baron).
    readsSystems = SharedNames.Robots.Keys,
    cardings = SharedNames.Robots.Keys.Concat(plays).Distinct(StringComparer.OrdinalIgnoreCase),
    // The old names (BRILL:OWN, 21GF-GIB, ...) still accepted, each with the card name it stands for:
    // the names it reads and the one it plays (TM_PLAYS).
    aliases = SeatApi.SeatApiCardNames.AliasMap(SharedNames.Robots.Keys.Concat(plays)),
    players = true,
    // Its engine is sent no alerts (TM_ALERTS=0 or TM_EXPLANATIONS=0), so callers take the alert marker off
    // `meanings` too and say so in their logs (the Seat Robot API, GET /).
    manualAlerts = !sendAlerts,
    // What it plays when a request names nothing: its own card, and the container's opponent (TM_THEIRS).
    defaults = new { ourSystem = plays[0], theirSystem = theirsDefault, ourCarding = plays[0], theirCarding = theirsDefault },
    // It can play a board whose auction it did not bid (TM_GIVEN_COMMAND).
    givenAuctions = givenAuctionCommand != null,
    // Seated as dummy, its engine wants the play as it goes (a /play asked as dummy's seat after each card), not
    // 52 cards at the board-over (the Seat Robot API, "Dummy progress"). ... unless another server plays the
    // cards (TM_PLAY_URL): then no engine follows the play.
    dummyProgress = playUrl == null,
    // Who plays the cards when it is not the engine (TM_PLAY_URL).
    cardsBy = playUrl,
    opponent = currentOpponent.Length > 0 ? currentOpponent : null,
    // The card its engines were last started on, when a request named one (ourSystem); null = the container's own.
    card = currentCard.Length > 0 ? currentCard : null,
    scoring = currentScoring.Length > 0 ? currentScoring : null,
    stateless = false,
    // Answers GET /cc and GET /carding for what it plays (below).
    cc = true,
    carding = true,
    // Every flag stated (the Seat Robot API, GET /): a Table Manager engine has nothing to prepare per match,
    // deals no samples it can hand out, and says nothing of how it reads the auction.
    match = false,
    samples = false,
    readings = false,
}));

// Seat Robot API, optional (the Seat Robot API, "GET /cc" and "GET /carding"): the card and the carding of what
// the engine PLAYS (TM_PLAYS), from the files published beside this program (cc/*.bbsa, Systems/*/carding.json),
// or TM_CC_DIR / TM_SYSTEMS_DIR when the image keeps its own copies. A Table Manager engine takes its card when
// it starts, so these say what this server starts it with. Absent name = the first it plays; a name it does not
// play is a 404.
string ccDir = Environment.GetEnvironmentVariable("TM_CC_DIR") is { Length: > 0 } cd ? cd : Path.Combine(AppContext.BaseDirectory, "cc");
string systemsDir = Environment.GetEnvironmentVariable("TM_SYSTEMS_DIR") is { Length: > 0 } sd ? sd : Path.Combine(AppContext.BaseDirectory, "Systems");
// A name asked by its card name or its old alias is the same system (BlueChip-Sayc = BLUECHIP:OWN): the spelling
// this server lists is returned, so the plays check below accepts either (the Seat Robot API, "Old names, still
// accepted").
string PlayedName(string? asked) =>
    asked is { Length: > 0 } a ? plays.FirstOrDefault(p => SeatApi.SeatApiCardNames.Same(p, a.Trim())) ?? a.Trim() : plays.FirstOrDefault() ?? system;
app.MapGet("/cc", (HttpRequest http) =>
{
    string asked = PlayedName(http.Query["system"].FirstOrDefault());
    if (!plays.Contains(asked, StringComparer.OrdinalIgnoreCase))
        return Results.NotFound(new { error = $"system '{asked}' is not one this server plays (GET / playsSystems: {string.Join(", ", plays)})." });
    // An old name (SHARK:SHARK, MICROBRIDGE:OWN) is not a file name: look the card up by its card name (Shark-Sayc).
    return (SeatApi.SeatApiCardFiles.CardPath(ccDir, asked)
            ?? SeatApi.SeatApiCardFiles.CardPath(ccDir, SeatApi.SeatApiCardNames.CardOrSelf(asked))) is { } card
        ? Results.Text(File.ReadAllText(card), "text/plain; charset=utf-8")
        : Results.NotFound(new { error = $"no convention card for '{asked}' here." });
});
app.MapGet("/carding", (HttpRequest http) =>
{
    string asked = PlayedName(http.Query["carding"].FirstOrDefault());
    if (!plays.Contains(asked, StringComparer.OrdinalIgnoreCase))
        return Results.NotFound(new { error = $"carding '{asked}' is not one this server plays (GET / playsSystems: {string.Join(", ", plays)})." });
    // By the card name it plays, else by the robot's own name (TM_NAME).
    return (SeatApi.SeatApiCardFiles.CardingPath(systemsDir, asked) ?? SeatApi.SeatApiCardFiles.CardingPath(systemsDir, name)) is { } file
        ? Results.Text(File.ReadAllText(file), "application/json; charset=utf-8")
        : Results.NotFound(new { error = $"no carding file for '{asked}' here." });
});

app.MapGet("/bid", async (HttpRequest http, CancellationToken ct) =>
{
    try
    {
        var q = SeatQuery.Read(http.Query);
        var request = new SeatBidRequest
        {
            Seat = q.Seat,
            Dealer = q.Dealer,
            Vulnerability = q.Vulnerability,
            Hand = q.Hand,
            Auction = q.Auction,
            AuctionExplanations = q.Meanings,
            BoardNumber = q.Board,
            SystemName = system,
            OpponentSystemName = "Unknown",
        };
        if (q.Dealer.Advance(q.Auction.Count) != q.Seat)
            return Error($"It is not {q.Seat}'s turn to call: dealer {q.Dealer}, {q.Auction.Count} calls so far.");

        SeatBidResult? answered = null;
        await DecideAsync(q, new BoardStep($"{q.Seat}'s call after {string.Join(" ", q.Auction)}", async (engines, token) =>
        {
            answered = await engines.GetBidAsync(request, token);
            return answered.Bid;
        }), ct);
        var result = answered!;
        Log($"board {q.Board} {q.Seat} bid  {string.Join(" ", q.Auction)} -> {result.Bid} ({result.Elapsed.TotalMilliseconds:0} ms)");
        return Results.Json(new { bid = result.Bid, explanation = result.Explanation, alert = result.Alert, model });
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        return Failed("/bid", ex);
    }
});

app.MapGet("/lead", (HttpRequest http, CancellationToken ct) => CardAsync(http, lead: true, ct));
app.MapGet("/play", (HttpRequest http, CancellationToken ct) => CardAsync(http, lead: false, ct));

app.Run();
return 0;

async Task<IResult> CardAsync(HttpRequest http, bool lead, CancellationToken ct)
{
    string endpoint = lead ? "/lead" : "/play";
    try
    {
        var q = SeatQuery.Read(http.Query);
        var played = Play.ParsePlayed(lead ? "" : http.Query["played"].ToString());
        if (playUrl != null)
            return await ForwardCardAsync(http, q, played, endpoint, lead, ct);

        // Board over (the Seat Robot API): a /play with all 52 cards, or with a passed-out auction. Walk the
        // engines to the end of the board, so the next board needs no restart. The walk is NOT cancelled with
        // the request: a caller gives a board-over only so long (SeatMatch 60 s), and a walk stopped halfway
        // leaves the engine inside the old board, so the next board restarts it. Walking a DUMMY engine that was
        // never asked a card relays all 52 at once, which took Blue Chip Bridge longer than that (2026-12-01).
        // The next board's request waits for it.
        var walkToken = app.Lifetime.ApplicationStopping;
        if (!lead && Play.IsPassedOut(q.Auction))
            return await BoardOverAsync(q, null, played, Array.Empty<PbnPlayer>(), null, walkToken);

        var contract = Play.ContractOf(q.Auction, q.Vulnerability, q.Dealer)
            ?? throw new ArgumentException("The auction in 'ctx' has no contract (passed out, or not finished).");
        var seats = Play.SeatsOf(played, contract);
        if (!lead && played.Count == 52)
            return await BoardOverAsync(q, contract, played, seats, http.Query["dummy"].ToString(), walkToken);
        var next = Play.NextToPlay(played, seats, contract);
        var dummy = contract.Declarer.GetPartner();

        // Dummy progress (the Seat Robot API): a /play asked as DUMMY's own seat chooses nothing -- dummy never
        // chooses a card -- it walks dummy's engine through the cards so far, so the board-over does not have to
        // relay all 52 at once. Not cancelled with the request, like the board-over.
        if (!lead && q.Seat == dummy)
        {
            var walk = System.Diagnostics.Stopwatch.StartNew();
            var walked = new SeatBoardCompletion
            {
                Game = new PbnGame(),
                BoardNumber = q.Board,
                Dealer = q.Dealer,
                Vulnerability = q.Vulnerability,
                Auction = q.Auction,
                AuctionExplanations = q.Meanings,
                Contract = contract,
                CardsPlayed = played,
                CardSeats = seats,
            };
            await DecideAsync(q, new BoardStep($"dummy walked to card {played.Count}", async (engines, token) =>
            {
                await engines.OnCardPlayedAsync(walked, token);
                return null;
            }), walkToken);
            Log($"board {q.Board} {q.Seat} dummy walked to card {played.Count,2} ({walk.ElapsedMilliseconds} ms)");
            return Results.Json(new { progress = true, cards = played.Count });
        }

        // The spec's dummy convention: dummy's card is asked of declarer, with declarer's hand.
        var decider = next == dummy ? contract.Declarer : next;
        if (q.Seat != decider)
            return Error($"It is {next}'s card{(next == dummy ? " (declarer chooses it)" : "")}, not one for {q.Seat} to choose.");
        if (lead && played.Count != 0)
            return Error("/lead is only for the opening lead.");
        string? dummyHand = lead ? null : http.Query["dummy"].ToString();
        if (!lead && string.IsNullOrWhiteSpace(dummyHand))
            return Error("Missing 'dummy' parameter.");

        var request = new SeatCardRequest
        {
            Seat = next,
            Decider = decider,
            Dealer = q.Dealer,
            Vulnerability = q.Vulnerability,
            Contract = contract,
            Auction = q.Auction,
            AuctionExplanations = q.Meanings,
            CardsPlayed = played,
            CardSeats = seats,
            ScoreByTricksTaken = new int[14],
            Hand = q.Hand,
            Dummy = dummyHand,
            BoardNumber = q.Board,
            SystemName = system,
            OpponentSystemName = "Unknown",
            // TableManagerSeatRobot reads only Hand and Dummy; the full game is for in-process robots.
            Game = new PbnGame(),
        };

        // The only legal card, when there is one: played without the engine if it crashes there (DecideAsync).
        var holding = new PbnHand(next == dummy ? dummyHand! : q.Hand).AllCards().Where(c => !played.Contains(c)).ToList();
        var ledCard = played.Count % 4 == 0 ? null : played[played.Count - played.Count % 4];
        var legal = ledCard != null && holding.Any(c => c.Suit == ledCard.Suit) ? holding.Where(c => c.Suit == ledCard.Suit).ToList() : holding;
        string? forced = legal.Count == 1 ? legal[0].ToString() : null;

        SeatCardResult? answered = null;
        string? chosen = await DecideAsync(q, new BoardStep($"{next}'s card {played.Count + 1}", async (engines, token) =>
        {
            answered = await engines.GetCardAsync(request, token);
            // Keep dummy's engine in step, as the table does in-process: it is never asked anything
            // during the play, so nothing else would walk it through the cards.
            await engines.OnCardPlayedAsync(new SeatBoardCompletion
            {
                Game = new PbnGame(),
                BoardNumber = q.Board,
                Dealer = q.Dealer,
                Vulnerability = q.Vulnerability,
                Auction = q.Auction,
                AuctionExplanations = q.Meanings,
                Contract = contract,
                CardsPlayed = played.Append(answered.Card).ToList(),
                CardSeats = seats.Append(next).ToList(),
            }, token);
            return answered.Card.ToString();
        }, Forced: forced), ct);
        // answered is null when the engine crashed on a forced card and this server played it.
        string card = chosen ?? throw new InvalidOperationException("no card was chosen");
        Log($"board {q.Board} {next} card {played.Count + 1,2} -> {card}"
            + (answered != null && answered.Card.ToString() == card ? $" ({answered.Elapsed.TotalMilliseconds:0} ms)" : " (forced, played without the engine)"));

        return Results.Json(new { card, model });
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        return Failed(endpoint, ex);
    }
}

// TM_PLAY_URL: the card comes from another Seat Robot API server. The engines took no part in the play, so a
// board-over and dummy's progress need nothing walked: the next board's /bid restarts the engines, which still
// sit at the end of this board's auction.
async Task<IResult> ForwardCardAsync(HttpRequest http, SeatQuery q, List<PbnCard> played, string endpoint, bool lead, CancellationToken ct)
{
    if (!lead && Play.IsPassedOut(q.Auction))
        return Results.Json(new { boardOver = true });
    if (!lead && played.Count == 52)
    {
        Log($"board {q.Board} over: the cards were played by {playUrl}");
        return Results.Json(new { boardOver = true });
    }
    var contract = Play.ContractOf(q.Auction, q.Vulnerability, q.Dealer)
        ?? throw new ArgumentException("The auction in 'ctx' has no contract (passed out, or not finished).");
    if (!lead && q.Seat == contract.Declarer.GetPartner())
        return Results.Json(new { progress = true, cards = played.Count });

    string query = http.QueryString.HasValue ? http.QueryString.Value! : "?";
    if (playQuery.Length > 0) query += (query.Length > 1 ? "&" : "") + playQuery;
    var sw = System.Diagnostics.Stopwatch.StartNew();
    using var response = await playClient!.GetAsync(playUrl + endpoint + query, ct);
    string body = await response.Content.ReadAsStringAsync(ct);
    string card = "";
    try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("card", out var c)) card = c.ToString(); }
    catch (JsonException) { }
    Log($"board {q.Board} {q.Seat} card {played.Count + 1,2} -> {(card.Length > 0 ? card : "(no card)")} from {playUrl} "
        + $"({(int)response.StatusCode}, {sw.ElapsedMilliseconds} ms)");
    return Results.Content(body, response.Content.Headers.ContentType?.ToString() ?? "application/json", null, (int)response.StatusCode);
}

async Task<IResult> BoardOverAsync(SeatQuery q, PbnContract? contract, List<PbnCard> played,
    IReadOnlyList<PbnPlayer> seats, string? dummyHand, CancellationToken ct)
{
    var game = new PbnGame();
    if (contract != null && !string.IsNullOrWhiteSpace(dummyHand))
        game.Deal = new PbnDeal { Hands = new() { [contract.Declarer.GetPartner()] = new PbnHand(dummyHand) } };

    var sw = System.Diagnostics.Stopwatch.StartNew();
    // The engines that played the board, not new ones: a board-over never changes the settings.
    await robot.OnBoardCompletedAsync(new SeatBoardCompletion
    {
        Game = game,
        BoardNumber = q.Board,
        Dealer = q.Dealer,
        Vulnerability = q.Vulnerability,
        Auction = q.Auction,
        AuctionExplanations = q.Meanings,
        Contract = contract,
        CardsPlayed = played,
        CardSeats = seats,
    }, ct);
    Log($"board {q.Board} over ({(contract == null ? "passed out" : contract.ToString())}): engines finished in {sw.ElapsedMilliseconds} ms");
    history.Clear();
    return Results.Json(new { boardOver = true });
}

// One decision (or dummy walk) of the board in play, kept for a replay after a crash (TM_FALLBACK_COMMAND). A crash
// fails at once (TM_CRASH_PATTERN); with a fallback command the engines are started again on it, the board's steps
// so far are replayed -- each must give the answer it gave before, or the new engines are not where the table is --
// and the step is asked again. A board is finished on the fallback once; a second crash on it fails. A crash on a
// FORCED card (the only legal one) is not worth a restart: that card is played (GIB also died on the last trick of
// board 15 at every setting tried). The engines are then broken for the rest of the board -- only forced cards
// can follow -- and the next board starts new ones.
async Task<string?> DecideAsync(SeatQuery q, BoardStep step, CancellationToken ct)
{
    var engines = await RobotFor(q);
    history.Begin(q.Board);
    try
    {
        string? answer = await step.Run(engines, ct);
        history.Add(step with { Answer = answer });
        return answer;
    }
    catch (EngineCrashedException crash) when (step.Forced != null)
    {
        Log($"board {q.Board}: the engine crashed at {step.What}, which is forced: {step.Forced} played without it -- "
            + crash.Message.Split('\n')[0].Trim());
        history.Add(step with { Answer = step.Forced });
        return step.Forced;
    }
    catch (EngineCrashedException crash) when (fallbackCommand != null && fallbackBoard != q.Board)
    {
        Log($"board {q.Board}: the engine crashed at {step.What} -- starting it again with the fallback command, "
            + $"replaying {history.Steps.Count} step(s): {crash.Message.Split('\n')[0].Trim()}");
        await settingsLock.WaitAsync(ct);
        try
        {
            robot.Dispose();
            robot = NewRobot(fallbackCommand);
            fallbackBoard = q.Board;
            foreach (var done in history.Steps)
            {
                string? again = await done.Run(robot, ct);
                if (again != done.Answer)
                    throw new InvalidOperationException(
                        $"After the engine crashed at {step.What}, the fallback command answered {done.What} with {again ?? "nothing"} "
                        + $"where the table has {done.Answer ?? "nothing"}: it cannot take the board over. The crash: {crash.Message}");
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string? answer = await step.Run(robot, ct);
            history.Add(step with { Answer = answer });
            Log($"board {q.Board}: {step.What} answered on the fallback command ({sw.ElapsedMilliseconds} ms)");
            return answer;
        }
        finally { settingsLock.Release(); }
    }
}

static IResult Error(string message)
    => Results.Json(new { error = message }, statusCode: StatusCodes.Status400BadRequest);

static IResult Failed(string endpoint, Exception ex)
{
    // A request for ANOTHER opponent or scoring replaces the engines (RobotFor) -- while a request from
    // the table already being played may still be inside them. That one then met the disposed robot and
    // answered "Cannot access a disposed object" (2026-12-01: a dev daily and seat_robot_check.py on the
    // same container). Said for what it is: this server plays one table at a time.
    if (ex is ObjectDisposedException)
    {
        const string busy = "Another table took over this server mid-request: a request for another opponent or scoring "
            + "restarted the engines. A Table Manager engine behind Abra.TmSeatApi plays one table at a time -- "
            + "give each table its own container.";
        Log($"{endpoint} failed: {busy}");
        return Results.Json(new { error = busy }, statusCode: StatusCodes.Status409Conflict);
    }
    Log($"{endpoint} failed: {ex.Message}");
    int status = ex is ArgumentException or FormatException ? StatusCodes.Status400BadRequest : StatusCodes.Status500InternalServerError;
    return Results.Json(new { error = ex.Message }, statusCode: status);
}

static void Log(string line)
{
    var now = DateTime.UtcNow;
    Console.WriteLine($"{now.ToLocalTime():HH:mm:ss} {line}");
    TraceFile.Write(now, line);
}

// The version of the program TM_COMMAND starts, when that is an .exe (TMGib.exe). A launcher script names
// nothing to read, so null: set TM_VERSION_FILE.
static string? ExeVersion(string command)
{
    try
    {
        var exe = TableManagerSeatRobot.SplitCommand(command).Exe;
        return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? FileVersion(exe) : null;
    }
    catch (ArgumentException)
    {
        return null;
    }
}

// A program's version stamp: the product version, else the file version ("2, 1, 0, 0" written 2.1.0.0),
// followed by the file's date: "2.1.0.0 (2026-11-30)". Authors do not always raise the stamp (Shark Bridge's
// 2026-11-24 and 2026-12-01 builds are both 2.1.0.0), and the date still tells two builds apart. A program
// with no stamp (Wbridge5.exe) is named by its date alone. Null when the file is not there.
static string? FileVersion(string path)
{
    try
    {
        if (!File.Exists(path)) return null;
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
        string? v = new[] { info.ProductVersion, info.FileVersion }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        string date = File.GetLastWriteTimeUtc(path).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (v != null) return $"{System.Text.RegularExpressions.Regex.Replace(v.Trim(), @"\s*,\s*", ".")} ({date})";
        return $"{Path.GetFileName(path)} of {date}";
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
    {
        return null;
    }
}

/// <summary>A decision (or dummy walk) the engines made on the board in play, and its answer (a call or card; null for a walk).</summary>
/// <summary>
/// A decision (or dummy walk) the engines made on the board in play, and its answer (a call or card; null for a walk).
/// <paramref name="Forced"/>: the only legal card, which this server can play itself when the engine crashes there.
/// </summary>
internal sealed record BoardStep(string What, Func<TableManagerSeatRobot, CancellationToken, Task<string?>> Run, string? Answer = null,
    string? Forced = null);

/// <summary>The board in play's steps, in order (TM_FALLBACK_COMMAND replays them into new engines). A new board starts afresh.</summary>
internal sealed class BoardHistory
{
    private readonly List<BoardStep> _steps = new();
    private string? _board;

    public IReadOnlyList<BoardStep> Steps => _steps;

    public void Begin(string board)
    {
        if (_board == board) return;
        _steps.Clear();
        _board = board;
    }

    public void Add(BoardStep step) => _steps.Add(step);

    public void Clear()
    {
        _steps.Clear();
        _board = null;
    }
}

/// <summary>The parameters every endpoint shares (spec section 3).</summary>
internal sealed record SeatQuery(
    PbnPlayer Seat, PbnPlayer Dealer, PbnVulnerability Vulnerability, string Hand,
    IReadOnlyList<string> Auction, IReadOnlyList<string?> Meanings, string Board,
    string? Opponent, string? Scoring, string? OurCard = null)
{
    /// <summary>
    /// The robot the opponents are, in the round robin's names: the robot of <c>opponentCard</c> when the request
    /// names one, else the name of the opponents' seat (to the left) when it is a known robot, else a robot that
    /// plays <c>theirSystem</c>; null when the request says none of these, which leaves the engines as they are.
    /// </summary>
    private static string? OpponentOf(IQueryCollection query, PbnPlayer seat)
    {
        // opponentCard (ours, Match Control's, 2026-12-10): the opponents play a card other than their robot's
        // default, so the card, not the players' names, says whom the launcher reads them as.
        if (query["opponentCard"].ToString().Trim() is { Length: > 0 } card)
            return SharedNames.RobotForName(card)
                ?? throw new ArgumentException($"opponentCard '{card}' is not one this server reads (GET / readsSystems).");
        var lho = seat.GetNextPlayer();
        foreach (var s in new[] { lho, lho.GetPartner() })
        {
            string key = s switch { PbnPlayer.N => "north", PbnPlayer.E => "east", PbnPlayer.S => "south", _ => "west" };
            if (SharedNames.RobotOf(query[key].ToString()) is { } robot) return robot;
        }
        string theirs = query["theirSystem"].ToString();
        if (theirs.Length == 0) return null;
        return SharedNames.RobotForName(theirs) is { } r ? r
            : throw new ArgumentException($"theirSystem '{theirs}' is not one this server reads (GET / readsSystems).");
    }

    /// <summary>IMP or MP from <c>matchtype</c> (or BEN's <c>tournament</c>, Lia's <c>scoring</c>); null when absent.</summary>
    private static string? ScoringOf(IQueryCollection query)
    {
        string value = new[] { "matchtype", "tournament", "scoring" }.Select(k => query[k].ToString()).FirstOrDefault(v => v.Length > 0) ?? "";
        if (value.Length == 0) return null;   // absent: the container's own setting (the spec's default is IMP)
        return value.ToLowerInvariant() is "mp" or "matchpoint" or "matchpoints" or "pairs" ? "MP" : "IMP";
    }

    /// <summary>GET / playsSystems (TM_PLAYS): the only names ourSystem / ourCarding may carry.</summary>
    public static IReadOnlyList<string> Plays { get; set; } = Array.Empty<string>();

    /// <summary>
    /// A name this server does not list is a 400 naming it, never a silent fallback (the Seat Robot API section
    /// 3): ourSystem must be what the engine plays (playsSystems), ourCarding / theirCarding a name in cardings
    /// (theirSystem: OpponentOf). An old name of a listed card is accepted. The cardings are not narrowed to
    /// playsSystems: SeatMatch sends any carding the list carries (Micro Bridge on Brill's card), and that must
    /// keep working.
    /// </summary>
    private static void CheckNames(IQueryCollection query)
    {
        if (query["ourSystem"].ToString().Trim() is { Length: > 0 } ours && SeatApi.SeatApiCardNames.Advertised(ours, Plays) == null)
            throw new ArgumentException($"ourSystem '{ours}' is not one this server plays (GET / playsSystems: {string.Join(", ", Plays)}).");
        foreach (var key in new[] { "ourCarding", "theirCarding" })
            if (query[key].ToString().Trim() is { Length: > 0 } carding
                && SeatApi.SeatApiCardNames.Advertised(carding, Plays) == null && SharedNames.RobotForName(carding) == null)
                throw new ArgumentException($"{key} '{carding}' is not one this server lists (GET / cardings).");
    }

    public static SeatQuery Read(IQueryCollection query)
    {
        string Required(string key)
            => query[key].ToString() is { Length: > 0 } value ? value : throw new ArgumentException($"Missing '{key}' parameter");

        if (!PbnPlayerExtensions.TryParse(Required("seat"), out var seat)) throw new ArgumentException("Unreadable 'seat'");
        if (!PbnPlayerExtensions.TryParse(Required("dealer"), out var dealer)) throw new ArgumentException("Unreadable 'dealer'");
        var vul = PbnVulnerabilityExtensions.FromString(query["vul"].ToString() is { Length: > 0 } v ? v : "None");
        if (vul == PbnVulnerability.Unknown) throw new ArgumentException("Unreadable 'vul'");

        string hand = Required("hand");
        if (hand.Split('.').Length != 4) throw new ArgumentException("'hand' is not a PBN hand (S.H.D.C)");

        var auction = Play.ParseContext(query["ctx"].ToString());
        var meanings = new List<string?>();
        if (query["meanings"].ToString() is { Length: > 0 } json)
        {
            foreach (var entry in JsonSerializer.Deserialize<string?[]>(json) ?? Array.Empty<string?>())
                meanings.Add(string.IsNullOrEmpty(entry) ? null : entry);
        }

        string board = query["board"].ToString() is { Length: > 0 } b ? b : "1";
        CheckNames(query);
        // ourSystem, in the spelling playsSystems lists (CheckNames refused any other); null = as before.
        string? ourCard = query["ourSystem"].ToString().Trim() is { Length: > 0 } ours ? SeatApi.SeatApiCardNames.Advertised(ours, Plays) : null;
        return new SeatQuery(seat, dealer, vul, hand, auction, meanings, board, OpponentOf(query, seat), ScoringOf(query), ourCard);
    }
}

/// <summary>
/// The Seat Robot API's shared system names -- the robots' BBA card names, old names accepted as aliases (the
/// Seat Robot API section 3, "Robot names") -- and the robot each one is told to the engine as. The launchers'
/// card tables are keyed by robot name; where one shared name covers several robots, the players' names on the
/// request pick the exact one, and this is the stand-in when they are absent.
/// </summary>
internal static class SharedNames
{
    /// <summary>Card name -> robot: the shared table (Shared/SeatApiCardNames.cs, RobotOfCard; here until 2026-12-10).</summary>
    public static IReadOnlyDictionary<string, string> Robots => SeatApi.SeatApiCardNames.RobotOfCard;

    /// <summary>The robot a shared name stands for: a card name above or its old alias (21GF-GIB, MICROBRIDGE:OWN, ...).</summary>
    /// <remarks>A robot read as another (BBA-ZBridge: BBAZBridge, read as BBA unless TM_UNALIASED) goes through
    /// <see cref="RobotOf"/>, as its player name would.</remarks>
    public static string? RobotForName(string name)
        => !Robots.TryGetValue(SeatApi.SeatApiCardNames.CardOrSelf(name), out var r) ? null
            : SeatApi.SeatApiCardNames.CardOrSelf(name).Equals(GibCard, StringComparison.OrdinalIgnoreCase) ? GibCard : RobotOf(r) ?? r;

    /// <summary>
    /// Many robots bid by this card, and they signal in different ways. So it is not the robot GIB, whose carding (GIB 6.2's) is
    /// count only. The launchers have no file of this name: they read the bidding as GIB's and take no signals for granted.
    /// </summary>
    public const string GibCard = "GIB-BBO";

    /// <summary>Every robot the round robin knows, in its spelling.</summary>
    private static readonly string[] Known =
    {
        "Brill", "BEN", "BBOBen", "BridgeBaron", "WBridge5", "GIB", "BBA", "Lia", "Pidgin", "BRL", "Creole", "Rusty",
        "PowerShark", "MicroBridge", "QPlus", "RoboBridge", "RaysBridgeGame", "Meadowlark", "DownTwo",
        // BRL's strong-pass model (Match Control's BRL-StrongPass, 2026-12-02). No launcher has a card for it, so a
        // pair plays its own card against it -- known here so the pair is told whom it meets instead of keeping
        // the card the previous match left (a name nobody recognises names no opponent at all).
        "BRL-StrongPass",
        // Blue Chip Bridge in Match Control (2026-12-07). No launcher has a card for it yet (it plays Acol there), so a
        // pair reads it as an unknown opponent -- but it is told whom it meets, not left on the previous match's card.
        "BlueChip",
        // It plays a system of its own, which no launcher has a card for (2026-12-30): read as an unknown opponent too.
        "BridgeDuo",
    };

    /// <summary>
    /// Robots that play another robot's system, read as that robot (Match Control's engines.json "readAs"):
    /// BBA ZBridge is BBA's bidding, so a pair with no card of its own for it reads it as BBA.
    /// </summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BBAZBridge"] = "BBA",
        ["BBA ZBridge"] = "BBA",
        // BRL's natural RL model, close to WBridge5 (Match Control's BRL-WBridge, "BRL" until 2026-12-02).
        ["BRL-WBridge"] = "BRL",
        // It bids with BRL's PFSP model, natural (2027-01-01; BRL's strong pass before).
        ["Stark-AlphaBridge"] = "BRL",
        // BEN with BRL's strong-pass bidding.
        ["Muppet"] = "BRL-StrongPass",
    };

    /// <summary>
    /// TM_UNALIASED: robots (comma-separated, alias spelling) this pair has a card of its own for, so they
    /// reach its launcher under their own name instead of the alias. The BBA pair sets BBAZBridge: it reads
    /// BBA ZBridge with the author's BBA-ZBridge.bbsa, not as BBA on BBA-21GF.
    /// </summary>
    private static readonly HashSet<string> Unaliased = new(
        (Environment.GetEnvironmentVariable("TM_UNALIASED") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>A player name as the robot it is: "MicroBridge-A" and "microbridge" are MicroBridge; null if none.</summary>
    public static string? RobotOf(string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName)) return null;
        if (Aliases.TryGetValue(playerName.Trim(), out var alias))
            return Unaliased.Contains(playerName.Trim().Replace(" ", "")) ? playerName.Trim().Replace(" ", "") : alias;
        string n = System.Text.RegularExpressions.Regex.Replace(playerName.Trim(), @"[-_ ]?[A-Z0-9]$", "", System.Text.RegularExpressions.RegexOptions.None);
        foreach (var candidate in new[] { playerName.Trim(), n })
        {
            var hit = Known.FirstOrDefault(k => string.Equals(k, candidate, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }
        return null;
    }
}

/// <summary>What the table knows and the request does not say outright: the contract, and whose each card was.</summary>
internal static class Play
{
    public static PbnPlayer Advance(this PbnPlayer seat, int steps)
    {
        for (int i = 0; i < steps % 4; i++) seat = seat.GetNextPlayer();
        return seat;
    }

    /// <summary>"1S--2HDb--" into PBN tokens: "1S", "Pass", "2H", "X", "Pass".</summary>
    public static List<string> ParseContext(string ctx)
    {
        if (ctx.Length % 2 != 0) throw new ArgumentException($"'ctx' has an odd length: \"{ctx}\"");
        var calls = new List<string>();
        for (int i = 0; i < ctx.Length; i += 2)
        {
            string token = ctx.Substring(i, 2);
            calls.Add(token switch
            {
                "--" => "Pass",
                "Db" or "DB" or "db" => "X",
                "Rd" or "RD" or "rd" => "XX",
                _ when token[0] is >= '1' and <= '7' && "CDHSN".Contains(char.ToUpperInvariant(token[1]))
                    => token.ToUpperInvariant(),
                _ => throw new ArgumentException($"Unreadable call \"{token}\" in 'ctx'"),
            });
        }
        return calls;
    }

    /// <summary>Four passes and nothing else.</summary>
    public static bool IsPassedOut(IReadOnlyList<string> auction)
        => auction.Count == 4 && auction.All(c => c == "Pass");

    /// <summary>The final contract, or null when nobody bid or the auction is still open.</summary>
    public static PbnContract? ContractOf(IReadOnlyList<string> auction, PbnVulnerability vulnerability, PbnPlayer dealer)
    {
        int last = -1;
        for (int i = 0; i < auction.Count; i++)
            if (auction[i] is not ("Pass" or "X" or "XX")) last = i;
        if (last < 0 || auction.Count < last + 4) return null;

        char strain = auction[last][1];
        bool doubled = false, redoubled = false;
        for (int i = last + 1; i < auction.Count; i++)
        {
            if (auction[i] == "X") doubled = true;
            if (auction[i] == "XX") redoubled = true;
        }

        // Declarer: the first of the declaring side to name the strain.
        var winner = dealer.Advance(last);
        var declarer = winner;
        for (int i = 0; i <= last; i++)
        {
            var bidder = dealer.Advance(i);
            if ((bidder == winner || bidder == winner.GetPartner()) && auction[i].Length == 2 && auction[i][1] == strain)
            {
                declarer = bidder;
                break;
            }
        }

        var suit = strain switch
        {
            'S' => PbnSuit.Spades, 'H' => PbnSuit.Hearts, 'D' => PbnSuit.Diamonds, 'C' => PbnSuit.Clubs, _ => PbnSuit.NoTrump,
        };
        return new PbnContract(auction[last][0] - '0', suit, vulnerability, declarer, doubled && !redoubled, redoubled);
    }

    public static List<PbnCard> ParsePlayed(string played)
    {
        if (played.Length % 2 != 0) throw new ArgumentException($"'played' has an odd length: \"{played}\"");
        var cards = new List<PbnCard>();
        for (int i = 0; i < played.Length; i += 2)
            cards.Add(SeatRobotEncoding.ParseCard(played.Substring(i, 2), PbnPlayer.Unknown));
        return cards;
    }

    /// <summary>The seat each card came from: the opening leader, then clockwise, each trick led by the last one's winner.</summary>
    public static List<PbnPlayer> SeatsOf(IReadOnlyList<PbnCard> played, PbnContract contract)
    {
        var seats = new List<PbnPlayer>();
        var leader = contract.Declarer.GetNextPlayer();
        for (int k = 0; k < played.Count; k++)
        {
            int inTrick = k % 4;
            if (inTrick == 0 && k > 0) leader = Winner(played, seats, k - 4, contract.Suit);
            seats.Add(leader.Advance(inTrick));
        }
        return seats;
    }

    public static PbnPlayer NextToPlay(IReadOnlyList<PbnCard> played, IReadOnlyList<PbnPlayer> seats, PbnContract contract)
    {
        if (played.Count == 0) return contract.Declarer.GetNextPlayer();
        if (played.Count >= 52) throw new ArgumentException("All 52 cards have been played.");
        return played.Count % 4 == 0
            ? Winner(played, seats, played.Count - 4, contract.Suit)
            : seats[^1].GetNextPlayer();
    }

    private static PbnPlayer Winner(IReadOnlyList<PbnCard> played, IReadOnlyList<PbnPlayer> seats, int first, PbnSuit trumps)
    {
        int best = first;
        for (int k = first + 1; k < first + 4; k++)
        {
            var card = played[k];
            var top = played[best];
            bool beats = card.Suit == top.Suit
                ? card.Rank > top.Rank
                : trumps != PbnSuit.NoTrump && card.Suit == trumps;
            if (beats) best = k;
        }
        return seats[best];
    }
}

/// <summary>
/// TM_LOG_DIR: every log line also appended to <c>Trace-&lt;UTC date&gt;.txt</c> there, opening with its UTC time
/// (<c>2026-12-05T02:26:09.0238128Z board 1 N bid ...</c>), so Match Control can cut a match's span out of it
/// (TraceLogs.cs). The file is opened per line with sharing, so a reader never blocks it and a new day starts a
/// new file. A failed write is dropped: logging never stops a match.
/// </summary>
static class TraceFile
{
    private static readonly string? Dir = Environment.GetEnvironmentVariable("TM_LOG_DIR") is { Length: > 0 } d ? d : null;
    private static readonly object Gate = new();

    public static void Write(DateTime utc, string line)
    {
        if (Dir == null) return;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                using var fs = new FileStream(Path.Combine(Dir, $"Trace-{utc:yyyy-MM-dd}.txt"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var w = new StreamWriter(fs);
                w.Write(utc.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
                w.Write(' ');
                w.WriteLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// TM_PLAYS: the cards the engine can be entered with, each "Card" or "Card=value" (the value TM_CARD_ENV is set
/// to for it). The first is the default; a card named twice is an error.
/// </summary>
internal static class PlayedCards
{
    public sealed record Entry(string Card, string? Value);

    public static IReadOnlyList<Entry> Parse(string setting)
    {
        var entries = new List<Entry>();
        foreach (var item in setting.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = item.IndexOf('=');
            var entry = eq < 0 ? new Entry(item, null) : new Entry(item[..eq].Trim(), item[(eq + 1)..].Trim() is { Length: > 0 } v ? v : null);
            if (entry.Card.Length == 0) throw new ArgumentException($"TM_PLAYS entry '{item}' names no card.");
            if (entries.Any(e => SeatApi.SeatApiCardNames.Same(e.Card, entry.Card)))
                throw new ArgumentException($"TM_PLAYS names '{entry.Card}' twice.");
            entries.Add(entry);
        }
        if (entries.Count == 0) throw new ArgumentException("TM_PLAYS names no card.");
        return entries;
    }
}
