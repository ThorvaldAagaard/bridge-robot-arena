using System.Text;
using System.Text.Json;
using Abra.Pbn;

namespace SeatApi
{
    /// <summary>
    /// A seat played by any engine that serves the <b>Seat Robot API</b> over HTTP (<c>the Seat Robot API</c>):
    /// Lia (<c>lia.exe --seat-api</c>), BEN's <c>gameapi.exe</c> and RoboBridge's client all do. One <c>/bid</c>
    /// per call, one <c>/lead</c> or <c>/play</c> per card, nothing remembered between requests. Nothing here is
    /// specific to one engine; what differs between them -- name, default URL, extra query parameters, bearer
    /// token -- is passed in by whoever builds the robot.
    ///
    /// It is the same wire format <see cref="BrillServiceSeatRobot"/> speaks, with three
    /// differences that matter:
    /// <list type="bullet">
    /// <item><b>Dummy's card is asked of DECLARER.</b> The spec's convention is <c>seat</c> = declarer,
    /// <c>hand</c> = declarer's cards, <c>dummy</c> = dummy's -- so this robot sends <see
    /// cref="SeatCardRequest.Decider"/>, not <see cref="SeatCardRequest.Seat"/>. Brill.Service also accepts
    /// <c>seat</c> = dummy and works out the mapping itself; a conformant foreign server need not.</item>
    /// <item><b>The explanation is load-bearing</b> (spec section 5). A server answers <c>/bid</c> with
    /// <c>alert</c> and <c>explanation</c> (Lia on every call), and a Brill seat reads an opposing call it has
    /// no rule for through that text. <see cref="Services.RobotTableSession"/> carries both onto the recorded
    /// auction, so the next Brill seat bids against the announced meaning rather than re-inferring it.</item>
    /// <item><b>Its calls are external.</b> <see cref="IsExternal"/> marks them <see
    /// cref="BidOrigin.External"/>, so the sampler treats the meaning we inferred for them as soft (DealFinder's
    /// HCP-min relaxation) rather than as a rule provably followed.</item>
    /// </list>
    ///
    /// The spec asks a server to answer all four seats from one process, sharing nothing between
    /// requests, so one base URL can fill several seats. Concurrency-safety is not required (Lia
    /// handles requests one at a time), which is exactly how the table drives it.
    /// </summary>
    public sealed class SeatApiRobot : ISeatRobot, ISeatRobotBoardObserver
    {
        /// <summary>How long the board-over <c>/play</c> may take before it is given up (it is best effort).</summary>
        public static TimeSpan BoardOverTimeout { get; set; } = TimeSpan.FromSeconds(60);

        // The seat this robot was last asked for: the board-over /play is sent as that seat.
        private PbnPlayer? _lastSeat;

        private readonly HttpClient _http;
        private readonly bool _ownsHttpClient;
        private readonly string[] _baseUrlQueryParams = Array.Empty<string>();

        /// <param name="name">
        /// The engine behind the URL -- what the timing table, the decision log and the scoresheet
        /// call it ("Lia", "BEN", "RoboBridge").
        /// </param>
        /// <param name="baseUrl">
        /// The server. Must be <c>https://</c> unless it is on this machine or the local network
        /// (<see cref="SeatRobotTransport.RequireSecureTransport"/>).
        /// </param>
        public SeatApiRobot(string name, string baseUrl, HttpClient? httpClient = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("A Seat Robot API seat needs the name of the engine behind it.", nameof(name));
            if (string.IsNullOrWhiteSpace(baseUrl))
                throw new ArgumentException($"{name}: a Seat Robot API seat needs a base URL.", nameof(baseUrl));

            Name = name;
            ModelKey = SeatApi.SeatRobotModels.Key(baseUrl);
            // A query string on the base URL (`.../apis/brill/bid?model_id=BRL`, a server hosting
            // several models behind one path) is not part of the path the endpoints hang off:
            // appended as-is it produced `...?model_id=BRL/bid?hand=...`, and the server read
            // `hand` as missing. Its parameters go on every request instead, ahead of
            // ExtraQueryParams. A trailing `/bid` is the endpoint itself, pasted from a working
            // request, and is dropped so the other endpoints resolve beside it.
            string path = baseUrl.Trim();
            int q = path.IndexOf('?');
            if (q >= 0)
            {
                _baseUrlQueryParams = path.Substring(q + 1)
                    .Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .ToArray();
                path = path.Substring(0, q);
            }
            path = path.TrimEnd('/');
            if (path.EndsWith("/bid", StringComparison.OrdinalIgnoreCase))
                path = path.Substring(0, path.Length - "/bid".Length);
            BaseUrl = path;
            SeatRobotTransport.RequireSecureTransport(BaseUrl, Name);

            if (httpClient != null)
            {
                _http = httpClient;
            }
            else
            {
                // The spec allows five minutes per request, and the first one longer still for
                // cold start (a neural engine loads its models on the first request).
                _http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = SeatRobotTransport.ValidateCertificate })
                {
                    Timeout = TimeSpan.FromMinutes(5),
                };
                _ownsHttpClient = true;
            }
        }

        public string Name { get; }

        public string Transport => BaseUrl;

        public string BaseUrl { get; }

        /// <summary>
        /// The configured URL, query included, under which every answer's <c>model</c> is counted in
        /// <see cref="SeatApi.SeatRobotModels"/> -- the query stays because it may pick the model.
        /// </summary>
        public string ModelKey { get; }

        /// <summary>
        /// The server's account of itself: its root (the base URL with no endpoint) read once, which a
        /// multi-model server answers with its <c>default_model</c> and model list. Not part of the
        /// Seat Robot API, so a server that answers nothing there -- or fails -- yields nulls, never an error.
        /// </summary>
        public async Task<(string? DefaultModel, string? ServerInfo, string? Build)> DescribeServerAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var request = SeatRobotTransport.NewGet(BaseUrl, BearerToken);
                // JSON, not the landing page: Brill.Service answers a browser's Accept with HTML.
                request.Headers.Accept.ParseAdd("application/json");
                using var response = await _http.SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode) return (null, null, null);
                return SeatApi.SeatRobotModels.ParseServerRoot(await response.Content.ReadAsStringAsync(timeout.Token));
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
            {
                return (null, null, null);
            }
        }

        /// <summary>
        /// A different server for <c>/lead</c> and <c>/play</c>, when this engine's cards are to be
        /// played by another one -- e.g. Rusty bidding while our own BEN plays, because the BEN behind
        /// Rusty's server times out on some positions. Null: the cards go to <see cref="BaseUrl"/>.
        /// </summary>
        public string? PlayBaseUrl
        {
            get => _playBaseUrl;
            init
            {
                _playBaseUrl = string.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('/');
                if (_playBaseUrl != null) SeatRobotTransport.RequireSecureTransport(_playBaseUrl, Name);
            }
        }
        private readonly string? _playBaseUrl;

        /// <summary>A foreign engine: its calls are <see cref="BidOrigin.External"/>.</summary>
        public bool IsExternal => true;

        /// <summary>
        /// Extra query parameters appended to every request, as "name=value" -- the server's own
        /// extensions beyond the contract. Lia's documented ones are
        /// <c>system_ns</c> / <c>system_ew</c> (bidding system per pair),
        /// <c>scoring</c> (MP or IMP), <c>samples</c> and <c>use_simulation</c> (both /play and
        /// /lead cost knobs, for smoke runs only). Empty by default, so the server answers with
        /// whatever it was started with; an unknown system name is a 400, never a silent
        /// fallback, so nothing is sent on a guess.
        /// </summary>
        public IReadOnlyList<string> ExtraQueryParams { get; init; } = Array.Empty<string>();

        /// <summary>
        /// What this team plays and what its opponents play, in the spec's shared names (section 3:
        /// <c>21GF-GIB</c>, <c>SAYC</c>, <c>UDCA</c>, <c>SHARK:...</c>). Relative to the team, so one set
        /// is right in both rooms. Sent as <c>ourSystem</c> / <c>theirSystem</c> / <c>ourCarding</c> /
        /// <c>theirCarding</c> only where the server's <c>GET /</c> lists the name
        /// (<see cref="SeatApiCapabilities"/>); a name it did not list is never sent, so a server that
        /// advertises nothing is asked exactly what it was asked before. A parameter of the same name in
        /// <see cref="ExtraQueryParams"/> wins -- that is how the round robin's by-agreement exception
        /// (sending to servers that do not advertise yet) is spelled.
        /// </summary>
        public string? OurSystem { get; init; }
        public string? TheirSystem { get; init; }
        public string? OurCarding { get; init; }
        public string? TheirCarding { get; init; }

        /// <summary>
        /// Whether an opponent's ALERT reaches this server: the artificial marker <c>*</c> that opens an
        /// alerted call's <c>meanings</c> entry. The explanation itself is sent either way -- an alert says
        /// the call is artificial, an explanation says what it means, and a call may have both. Null (the
        /// default) follows the server's <c>GET /</c>: alerts sent unless it says <c>"manualAlerts": true</c>.
        /// False withholds them from a server that cannot say so itself (SeatMatch
        /// <c>--*-withhold-alerts</c>); true sends them regardless (Brill.RobotProbe <c>--alerts</c>, which
        /// tests exactly that). Only what this server is told changes: the alerts are still recorded.
        /// </summary>
        public bool? SendAlerts { get; init; }

        private Task<SeatApiCapabilities>? _capabilities;
        private readonly object _capabilitiesLock = new();

        /// <summary>
        /// The server's advertised system and carding names (its <c>GET /</c>, read once per robot), and
        /// from them the parameters every request carries. A server that cannot be read, or whose body
        /// has no <c>playsSystems</c>, supports none of them, and none are sent.
        /// </summary>
        public Task<SeatApiCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken)
            => GetCapabilitiesAsync(null, cancellationToken);

        /// <summary>
        /// The server's <c>GET /</c>, told the session it is asked about (the Seat Robot API section 4, "The
        /// session you are asked about"): the event, its kind, the partner and the opponents. A server may
        /// answer it with <c>preferred</c>, the cards it wants to play and to read the opponents with (<see
        /// cref="SeatApiCapabilities.Preferred"/>). A server that ignores the parameters answers as to a plain
        /// <c>GET /</c>.
        /// </summary>
        public async Task<SeatApiCapabilities> GetCapabilitiesAsync(SeatApiSession? session, CancellationToken cancellationToken)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var request = SeatRobotTransport.NewGet(session == null ? BaseUrl : session.AppendTo(BaseUrl), BearerToken);
                using var response = await _http.SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode) return SeatApiCapabilities.None;
                return SeatApiCapabilities.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
            {
                if (cancellationToken.IsCancellationRequested) throw;
                return SeatApiCapabilities.None;
            }
        }

        /// <summary>The server's <c>GET /</c>, read once per robot and only when something depends on it.</summary>
        private Task<SeatApiCapabilities> CapabilitiesAsync(CancellationToken cancellationToken)
        {
            lock (_capabilitiesLock)
            {
                // A probe that was cancelled is not an answer: ask again next time.
                if (_capabilities == null || _capabilities.IsCanceled || _capabilities.IsFaulted)
                    _capabilities = GetCapabilitiesAsync(cancellationToken);
                return _capabilities;
            }
        }

        /// <summary>
        /// The negotiated parameters for one request: the systems and cardings (section 3, "Systems
        /// and carding") and who sits where (section 3, "Players"), each only where the server's
        /// <c>GET /</c> asked for it. With nothing to send there is no probe at all, so a robot told
        /// nothing asks the server exactly what it asked before. A parameter of the same name in
        /// <see cref="ExtraQueryParams"/> or the base URL wins.
        /// </summary>
        private async Task<string[]> NegotiatedParamsAsync(
            IReadOnlyDictionary<PbnPlayer, string>? playerNames, string? eventName, string? room, CancellationToken cancellationToken)
        {
            bool systems = OurSystem != null || TheirSystem != null || OurCarding != null || TheirCarding != null;
            bool players = (playerNames != null && playerNames.Count > 0) || !string.IsNullOrWhiteSpace(eventName) || !string.IsNullOrWhiteSpace(room);
            if (!systems && !players) return Array.Empty<string>();
            var caps = await CapabilitiesAsync(cancellationToken);
            var negotiated = new List<string>();
            if (systems) negotiated.AddRange(caps.SystemParams(OurSystem, TheirSystem, OurCarding, TheirCarding));
            if (players) negotiated.AddRange(caps.PlayerParams(playerNames, eventName, room));
            return negotiated
                .Where(p => !ExtraQueryParams.Concat(_baseUrlQueryParams).Any(e => SameParameter(e, p)))
                .ToArray();
        }

        private static bool SameParameter(string a, string b)
        {
            int ia = a.IndexOf('='), ib = b.IndexOf('=');
            return ia > 0 && ib > 0 && string.Equals(a[..ia], b[..ib], StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The robot operator's bearer token, sent as <c>Authorization: Bearer</c> on every request
        /// (spec: "Authentication"). Null for a server that asks for none -- every local robot so
        /// far. Never logged: the decision log records the URL only.
        /// </summary>
        public string? BearerToken { get; init; }

        public async Task<SeatBidResult> GetBidAsync(SeatBidRequest request, CancellationToken cancellationToken)
        {
            _lastSeat = request.Seat;
            NoteSeat(request.BoardNumber, request.Seat);
            var builder = new StringBuilder("/bid?")
                .Append($"hand={Uri.EscapeDataString(request.Hand)}")
                .Append($"&seat={request.Seat}")
                .Append($"&dealer={request.Dealer}")
                .Append($"&ctx={Uri.EscapeDataString(SeatRobotEncoding.ToContext(request.Auction))}")
                .Append($"&vul={Uri.EscapeDataString(SeatRobotEncoding.ToVulnerability(request.Vulnerability))}")
                .Append($"&board={Uri.EscapeDataString(request.BoardNumber)}");
            string? withheld = await AppendMeaningsAsync(builder, request.Auction, request.AuctionExplanations, request.Dealer, request.Seat,
                request.IncludePartnerMeanings, cancellationToken);
            AppendClock(builder, request.Clock);
            // Only to a server whose GET / says "readings": true (spec, "How you read the auction"); the caller checks.
            if (request.IncludeReadings) builder.Append("&readings=true");
            string url = builder.ToString();
            url = AppendExtras(url, await NegotiatedParamsAsync(request.PlayerNames, request.EventName, request.Room, cancellationToken), request.Seat);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (answer, retried) = await GetJsonAsync(url, cancellationToken);
            using var doc = answer;
            sw.Stop();

            var root = doc.RootElement;
            if (!root.TryGetProperty("bid", out var bidEl) || bidEl.GetString() is not { } rawBid)
                throw new InvalidOperationException($"{Name} returned no call for {request.Seat}: {root.GetRawText()}");

            string bid = SeatRobotEncoding.NormaliseBid(rawBid);
            string? rawExplanation = root.TryGetProperty("explanation", out var expEl) ? expEl.GetString() : null;
            string? explanation = TidyExplanation(rawExplanation);
            bool alert = root.TryGetProperty("alert", out var alertEl)
                && (alertEl.ValueKind == JsonValueKind.True
                    || (alertEl.ValueKind == JsonValueKind.String && bool.TryParse(alertEl.GetString(), out var b) && b));

            var log = new List<string> { $"GET {BaseUrl}{url}" };
            if (!string.Equals(explanation, rawExplanation, StringComparison.Ordinal))
                log.Add($"explanation shortened from {rawExplanation!.Length} chars: {rawExplanation}");
            if (withheld != null) log.Add(withheld);
            if (retried != null) log.Add(retried);
            AppendCandidates(root, log);
            NoteModel(ModelKey, root, log);

            return new SeatBidResult(bid, explanation, log, sw.Elapsed, alert, ParseReadings(root));
        }

        /// <summary>
        /// The answer's <c>readings</c> (spec, "How you read the auction"): what the server's system takes each earlier
        /// call to mean, index-aligned with <c>ctx</c>. Each entry is an object with <c>explanation</c>; a bare string is
        /// taken as the explanation too. Null when the answer has no <c>readings</c> array.
        /// </summary>
        public static IReadOnlyList<string?>? ParseReadings(JsonElement root)
            => root.TryGetProperty("readings", out var readingsEl) && readingsEl.ValueKind == JsonValueKind.Array
                ? readingsEl.EnumerateArray()
                    .Select(r => r.ValueKind == JsonValueKind.String ? r.GetString()
                        : r.ValueKind == JsonValueKind.Object && r.TryGetProperty("explanation", out var e) && e.ValueKind == JsonValueKind.String
                            ? e.GetString() : null)
                    .ToList()
                : null;

        /// <summary>The longest explanation passed on, in characters.</summary>
        public const int MaxExplanationLength = SeatExplanationText.MaxLength;

        /// <inheritdoc cref="SeatExplanationText.Tidy"/>
        public static string? TidyExplanation(string? explanation) => SeatExplanationText.Tidy(explanation);

        public async Task<SeatCardResult> GetCardAsync(SeatCardRequest request, CancellationToken cancellationToken)
        {
            _lastSeat = request.Decider;
            NoteSeat(request.BoardNumber, request.Decider);
            string ctx = SeatRobotEncoding.ToContext(request.Auction);
            var url = new StringBuilder();

            if (request.IsOpeningLead)
            {
                // No dummy and no `played` on the opening lead -- dummy is not yet faced, and
                // the spec gives /lead its own endpoint rather than a /play with played empty.
                url.Append("/lead?")
                   .Append($"hand={Uri.EscapeDataString(request.Hand)}")
                   .Append($"&seat={request.Decider}");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(request.Dummy))
                    throw new InvalidOperationException($"/play needs dummy's cards once dummy is faced ({request.Seat}, {request.CardsPlayed.Count} cards played).");

                // seat/hand are the DECIDER's throughout: for dummy's card that is declarer,
                // which is the whole of the spec's dummy convention. Sending dummy's cards as
                // `hand` is the classic mistake and starves the sampler.
                url.Append("/play?")
                   .Append($"hand={Uri.EscapeDataString(request.Hand)}")
                   .Append($"&dummy={Uri.EscapeDataString(request.Dummy)}")
                   .Append($"&seat={request.Decider}")
                   .Append($"&played={Uri.EscapeDataString(SeatRobotEncoding.ToPlayed(request.CardsPlayed))}");
            }

            url.Append($"&dealer={request.Dealer}")
               .Append($"&ctx={Uri.EscapeDataString(ctx)}")
               .Append($"&vul={Uri.EscapeDataString(SeatRobotEncoding.ToVulnerability(request.Vulnerability))}")
               .Append($"&board={Uri.EscapeDataString(request.BoardNumber)}");
            string? withheld = await AppendMeaningsAsync(url, request.Auction, request.AuctionExplanations, request.Dealer, request.Decider,
                request.IncludePartnerMeanings, cancellationToken);
            AppendClock(url, request.Clock);
            if (_playBaseUrl != null)
                AppendOpponentsExternal(url, request.Dealer, request.AuctionIsExternal);

            string requestUrl = AppendExtras(url.ToString(), await NegotiatedParamsAsync(request.PlayerNames, request.EventName, request.Room, cancellationToken), request.Decider);

            string playBase = PlayBaseUrl ?? BaseUrl;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (answer, retried) = await GetJsonAsync(requestUrl, cancellationToken, playBase);
            using var doc = answer;
            sw.Stop();

            var root = doc.RootElement;
            if (!root.TryGetProperty("card", out var cardEl))
                throw new InvalidOperationException($"{Name} returned no card for {request.Seat}: {root.GetRawText()}");

            var card = SeatRobotEncoding.ParseCard(cardEl.GetString(), request.Seat);

            var log = new List<string> { $"GET {playBase}{requestUrl}" };
            if (withheld != null) log.Add(withheld);
            if (retried != null) log.Add(retried);
            AppendCandidates(root, log);
            NoteModel(PlayBaseUrl == null ? ModelKey : SeatApi.SeatRobotModels.Key(PlayBaseUrl), root, log);
            // `claim` is in the contract because BEN sends it; honouring it is register item . Log it so a board
            // that could have been claimed is visible meanwhile. Read as a double: BEN can send the count as
            // 10.0, and GetInt32 throws a bare FormatException on that -- which voided whole boards over a line
            // that only logs.
            if (root.TryGetProperty("claim", out var claimEl) && claimEl.ValueKind == JsonValueKind.Number
                && claimEl.TryGetDouble(out double claim) && claim >= 0)
                log.Add($"claim: {claim:0.##} tricks (not yet honoured)");

            return new SeatCardResult(card, 0, log, sw.Elapsed);
        }

        /// <summary>
        /// The board-over request (the Seat Robot API, "Board over"): one more <c>/play</c> with all 52 cards in
        /// <c>played</c> -- or, for a passed-out board, the four passes and nothing played. There is no card to
        /// choose; it tells a server that keeps state per board (a Table Manager engine behind Abra.TmSeatApi)
        /// to finish the board instead of being restarted for the next. A stateless server may ignore it. Sent
        /// as the seat this robot was last asked for, with that seat's hand and dummy's -- the board is over, so
        /// nothing in it is a peek.
        ///
        /// <para>Best effort: an engine that does not know the request may answer it with an error, and
        /// that must not void a board that is already played, so any failure is swallowed. Only
        /// cancellation of the match itself propagates.</para>
        /// </summary>
        public async Task OnBoardCompletedAsync(SeatBoardCompletion completion, CancellationToken cancellationToken)
        {
            // A dummy walk still running (OnCardPlayedAsync) goes first: the server takes the play in order.
            Task walker;
            lock (_walkLock) { _pendingWalk = null; walker = _walker; }
            try { await walker.WaitAsync(BoardOverTimeout, cancellationToken); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }

            var seat = _lastSeat ?? completion.Contract?.Declarer ?? completion.Dealer;
            string? requestUrl = PlayUrl(completion, seat);
            if (requestUrl != null) await SendBestEffortAsync(requestUrl, cancellationToken);
        }

        /// <summary>
        /// Dummy progress (the Seat Robot API, "Dummy progress"): when this robot's seat is DUMMY and the
        /// server's <c>GET /</c> asked for it (<see cref="SeatApiCapabilities.DummyProgress"/>), the play so far
        /// as a <c>/play</c> asked as dummy's own seat. Nothing asks dummy anything during the play, so
        /// otherwise a server that keeps a Table Manager engine per seat (Abra.TmSeatApi) learns the cards only
        /// at the board-over, all 52 at once (Blue Chip Bridge: ~80 s, 2026-12-01).
        ///
        /// <para>Sent in the background, one request at a time and always the latest position, so the
        /// table never waits for it: the board-over waits for it instead. Only when this robot holds dummy
        /// but not declarer -- a server seated as declarer walks its own dummy after each card it chooses.
        /// Best effort, like the board-over.</para>
        /// </summary>
        public Task OnCardPlayedAsync(SeatBoardCompletion playSoFar, CancellationToken cancellationToken)
        {
            if (playSoFar.Contract == null || playSoFar.CardsPlayed.Count == 0 || playSoFar.CardsPlayed.Count >= 52)
                return Task.CompletedTask;
            var declarer = playSoFar.Contract.Declarer;
            lock (_walkLock)
            {
                if (_boardKey != playSoFar.BoardNumber || !_boardSeats.Contains(declarer.GetPartner()) || _boardSeats.Contains(declarer))
                    return Task.CompletedTask;
                _pendingWalk = playSoFar;
                if (_walker.IsCompleted)
                    _walker = Task.Run(() => WalkDummyAsync(cancellationToken), CancellationToken.None);
            }
            return Task.CompletedTask;
        }

        private async Task WalkDummyAsync(CancellationToken cancellationToken)
        {
            if (!(await CapabilitiesAsync(cancellationToken)).DummyProgress)
            {
                lock (_walkLock) _pendingWalk = null;
                return;
            }
            while (!cancellationToken.IsCancellationRequested)
            {
                SeatBoardCompletion? next;
                lock (_walkLock) { next = _pendingWalk; _pendingWalk = null; }
                if (next == null) return;
                string? url = PlayUrl(next, next.Contract!.Declarer.GetPartner());
                if (url != null) await SendBestEffortAsync(url, cancellationToken);
            }
        }

        // The board this robot was last asked about, and every seat it was asked for in it.
        private string? _boardKey;
        private readonly HashSet<PbnPlayer> _boardSeats = new();
        private readonly object _walkLock = new();
        private SeatBoardCompletion? _pendingWalk;
        private Task _walker = Task.CompletedTask;

        private void NoteSeat(string board, PbnPlayer seat)
        {
            lock (_walkLock)
            {
                if (_boardKey != board) { _boardKey = board; _boardSeats.Clear(); }
                _boardSeats.Add(seat);
            }
        }

        /// <summary>A <c>/play</c> for a request that chooses no card (board-over, dummy progress), asked as <paramref name="seat"/>.</summary>
        private string? PlayUrl(SeatBoardCompletion completion, PbnPlayer seat)
        {
            string? hand = completion.Game.Deal != null && completion.Game.Deal.Hands.TryGetValue(seat, out var h) ? h.ToPbnHandString() : null;
            if (hand == null) return null;

            var url = new StringBuilder("/play?")
                .Append($"hand={Uri.EscapeDataString(hand)}")
                .Append($"&seat={seat}");
            if (completion.Contract != null && completion.Game.Deal!.Hands.TryGetValue(completion.Contract.Declarer.GetPartner(), out var dummy))
                url.Append($"&dummy={Uri.EscapeDataString(dummy.ToPbnHandString())}");
            url.Append($"&played={Uri.EscapeDataString(SeatRobotEncoding.ToPlayed(completion.CardsPlayed))}")
               .Append($"&dealer={completion.Dealer}")
               .Append($"&ctx={Uri.EscapeDataString(SeatRobotEncoding.ToContext(completion.Auction))}")
               .Append($"&vul={Uri.EscapeDataString(SeatRobotEncoding.ToVulnerability(completion.Vulnerability))}")
               .Append($"&board={Uri.EscapeDataString(completion.BoardNumber)}");
            return AppendExtras(url.ToString(), Array.Empty<string>(), seat);
        }

        private async Task SendBestEffortAsync(string requestUrl, CancellationToken cancellationToken)
        {
            foreach (var server in new[] { BaseUrl, PlayBaseUrl }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(BoardOverTimeout);
                try
                {
                    using var request = SeatRobotTransport.NewGet(server + requestUrl, BearerToken);
                    using var response = await _http.SendAsync(request, timeout.Token);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Best effort -- see OnBoardCompletedAsync.
                }
            }
        }

        /// <summary>
        /// What <paramref name="seat"/> may be told about the calls so far, as <c>meanings</c> -- a
        /// JSON array index-aligned with <c>ctx</c> (spec section 3). The OPPONENTS' explanations
        /// only, unless the table permits partner's (<paramref name="includePartner"/>, which is
        /// then also said as <c>partnerMeanings=true</c>). Omitted when nothing visible has text.
        ///
        /// It is the return leg of section 5: we ask every seat for an <c>explanation</c> so its
        /// opponents can read its conventions, and until this was sent a foreign engine was handed
        /// a bare auction and had to re-infer Brill's conventional calls as natural. Cardplay
        /// needs it too, so it goes on <c>/lead</c> and <c>/play</c> as well as <c>/bid</c>.
        /// </summary>
        /// <returns>A line for the decision log when alerts there were to send are withheld, or explanations were
        /// shortened to keep the URL within the server's limit (<see cref="SeatMeaningsBudget"/>); else null.</returns>
        private async Task<string?> AppendMeaningsAsync(StringBuilder url, IReadOnlyList<string> auction, IReadOnlyList<string?> explanations,
            PbnPlayer dealer, PbnPlayer seat, bool includePartner, CancellationToken cancellationToken)
        {
            string? meanings = SeatRobotEncoding.ToMeanings(auction, explanations, dealer, seat, includePartner);
            string? note = null;
            // GET / is only read when an alert is there to withhold, so a robot that is told no alert
            // asks the server exactly what it asked before.
            if (meanings != null && SeatRobotEncoding.HasAlert(meanings)
                && !(SendAlerts ?? !(await CapabilitiesAsync(cancellationToken)).ManualAlerts))
            {
                note = $"alerts withheld ({(SendAlerts == false ? "the match withholds them" : "the server handles alerts by hand")}), "
                    + $"explanations sent: {meanings}";
                meanings = SeatRobotEncoding.WithoutAlerts(meanings);
            }
            if (meanings != null)
            {
                // Within the server's URL limit, or the call is refused with 414 and the board voided (SeatMeaningsBudget).
                int budget = SeatMeaningsBudget.Budget(url.Length);
                var (fitted, cut) = SeatMeaningsBudget.Fit(meanings, budget);
                if (cut > 0)
                {
                    string shortened = $"meanings shortened to fit the URL: {cut} explanation(s) cut to keep {Uri.EscapeDataString(meanings).Length} "
                        + $"escaped chars within {budget}; full text: {meanings}";
                    note = note == null ? shortened : note + "; " + shortened;
                }
                meanings = fitted;
            }
            if (meanings != null)
                url.Append($"&meanings={Uri.EscapeDataString(meanings)}");
            // Said even when no partner entry happened to carry text: it is the table's permission,
            // not a description of this array.
            if (includePartner)
                url.Append("&partnerMeanings=true");
            return note;
        }

        /// <summary>
        /// The deciding seat's clock (spec section 3, "Time"): all five parameters, or none when the
        /// table keeps no time. Advisory -- the server is told, nothing is enforced.
        /// </summary>
        private static void AppendClock(StringBuilder url, SeatClockReading? clock)
        {
            if (clock == null) return;
            foreach (var param in clock.QueryParams())
                url.Append('&').Append(param);
        }

        /// <summary>
        /// When Brill plays this team's cards (<see cref="PlayBaseUrl"/>), the seats it must read as
        /// <c>external</c> are the ones whose calls did NOT come from a foreign engine: the Brill
        /// opponents. A Brill seat at the other table reads this team's calls as external
        /// (<see cref="BrillServiceSeatRobot"/>), so both sides see their opponents as external and
        /// the same auction gets the same lead and play at both tables -- which matters when this
        /// team is a net trained on Brill's own calls (BrilliaNN, BEN-Brill). Against another
        /// foreign team every call is external and nothing is sent.
        /// </summary>
        private static void AppendOpponentsExternal(StringBuilder url, PbnPlayer dealer, IReadOnlyList<bool> auctionIsExternal)
        {
            if (auctionIsExternal == null || auctionIsExternal.Count == 0) return;

            var native = new HashSet<PbnPlayer>();
            var seat = dealer;
            for (int i = 0; i < auctionIsExternal.Count; i++)
            {
                if (!auctionIsExternal[i]) native.Add(seat);
                seat = seat.GetNextPlayer();
            }
            if (native.Count == 0) return;

            var seats = new StringBuilder();
            foreach (var p in PbnPlayerExtensions.AllPlayers)
                if (native.Contains(p)) seats.Append(p.ToString());
            url.Append($"&external={seats}");
        }

        private string AppendExtras(string url, string[] systemParams, PbnPlayer seat)
        {
            if (ExtraQueryParams.Count == 0 && _baseUrlQueryParams.Length == 0 && systemParams.Length == 0) return url;
            var sb = new StringBuilder(url);
            foreach (var param in _baseUrlQueryParams.Concat(ExtraQueryParams.Select(p => ExpandPairPlaceholders(p, seat))).Concat(systemParams))
                sb.Append('&').Append(param);
            return sb.ToString();
        }

        /// <summary>
        /// <c>{our}</c> / <c>{their}</c> in an extra parameter become the pair of the seat being asked and the
        /// other one, as <c>ns</c> / <c>ew</c>. For an engine whose per-request names are ABSOLUTE by pair
        /// (Lia's <c>system_ns</c> / <c>system_ew</c>, <c>carding_ns</c> / <c>carding_ew</c>): the teams change
        /// sides between the rooms, so a fixed <c>system_ns=</c> would give the engine its opponents' card in
        /// one of them. <c>system_{our}=ADVANCED_TWO_OVER_ONE&amp;system_{their}=GIB/BRILL</c> is right in both,
        /// which is the "our client translates for it" of the Seat Robot API section 3.
        /// </summary>
        internal static string ExpandPairPlaceholders(string param, PbnPlayer seat)
        {
            if (param.IndexOf('{') < 0) return param;
            bool ns = seat is PbnPlayer.N or PbnPlayer.S;
            return param.Replace("{our}", ns ? "ns" : "ew", StringComparison.Ordinal)
                        .Replace("{their}", ns ? "ew" : "ns", StringComparison.Ordinal);
        }

        /// <summary>
        /// The optional `candidates` field, whatever shape it has -- the spec promises only that
        /// we display it, so it goes to the decision log verbatim.
        /// </summary>
        private static void AppendCandidates(JsonElement root, List<string> log)
        {
            if (root.TryGetProperty("candidates", out var candidates) && candidates.ValueKind != JsonValueKind.Null)
                log.Add($"candidates: {candidates.GetRawText()}");
        }

        /// <summary>
        /// The optional <c>model</c> field: counted for the match record (<see cref="SeatApi.SeatRobotModels"/>)
        /// and written to the decision log, so a single board says which engine made the decision.
        /// </summary>
        private static void NoteModel(string key, JsonElement root, List<string> log)
        {
            SeatApi.SeatRobotModels.Observe(key, root);
            if (root.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String)
                log.Add($"model: {model.GetString()}");
        }

        /// <summary>How long to wait before the one retry of a request the server refused.</summary>
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

        /// <summary>
        /// How long a server that answers 503 (busy) is waited for, and the longest pause between two
        /// tries. A server with a fixed number of workers (Meadowlark: one until 2026-11-10, four
        /// since) answers a request beyond them with 503 "Listener unavailable or busy" -- both rooms
        /// of a match, or a match beside the daily, can put more requests to it at once. That is the server saying "later", not a fault, so it does not
        /// spend the one retry a refusal gets.
        /// </summary>
        private static readonly TimeSpan BusyTimeout = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan BusyMaxDelay = TimeSpan.FromSeconds(5);

        /// <summary>
        /// How long a request that never reached the server -- the host name did not resolve, the connection was
        /// refused or reset -- keeps being tried, with the same growing pause as a 503. The requests are GETs,
        /// so trying one again is safe.
        /// </summary>
        private static readonly TimeSpan NetworkTimeout = TimeSpan.FromMinutes(2);

        /// <summary>
        /// GETs <paramref name="url"/> and parses the answer. A refused request is tried ONCE more:
        /// BEN answers every exception with HTTP 400, and one of them is transient -- its
        /// <c>/bid</c> and <c>/play</c> hold different locks, so the first time two of them reach
        /// the same TensorFlow model at once, tracing it fails with "Attempting to capture an
        /// EagerTensor without building a function" and a board goes VOID over a request that
        /// succeeds a second later. The retry is not silent: <c>Retried</c> carries the first
        /// failure for the decision log, and a second refusal throws with both. A 503 (busy) is
        /// retried apart from that, with a growing pause, for up to <see cref="BusyTimeout"/>. So is a 429 (rate
        /// limit): MortyAI's server allows 100 requests a minute, and an unpaced match with two rooms went over it
        /// on the last board of a tournament match and voided it (Lia v MortyAI, 2026-12-10). It waits the
        /// server's <c>Retry-After</c> when it gives one (at most a minute), else the same growing pause.
        /// </summary>
        private async Task<(JsonDocument Doc, string? Retried)> GetJsonAsync(string url, CancellationToken cancellationToken, string? baseUrl = null)
        {
            string server = baseUrl ?? BaseUrl;
            string? firstFailure = null;
            int busyCount = 0, limitedCount = 0;
            var busyDelay = RetryDelay;
            var busyWatch = System.Diagnostics.Stopwatch.StartNew();
            int networkCount = 0;
            string? networkFailure = null;
            var networkDelay = RetryDelay;
            while (true)
            {
                using var httpRequest = SeatRobotTransport.NewGet(server + url, BearerToken);
                HttpResponseMessage sent;
                try
                {
                    sent = await _http.SendAsync(httpRequest, cancellationToken);
                }
                // No status code: no answer at all (DNS, refused, reset). A timeout is not caught here --
                // a slow card is the server thinking, and asking again would only queue it twice.
                catch (HttpRequestException ex) when (ex.StatusCode == null && busyWatch.Elapsed < NetworkTimeout
                                                      && !cancellationToken.IsCancellationRequested)
                {
                    networkCount++;
                    networkFailure = ex.Message;
                    await Task.Delay(networkDelay, cancellationToken);
                    networkDelay = TimeSpan.FromTicks(Math.Min(networkDelay.Ticks * 2, BusyMaxDelay.Ticks));
                    continue;
                }
                // The client's own timeout: named, with the server, so it reads as the server not answering --
                // not as a cancellation, which is what HttpClient throws and what a caller takes for "stopped".
                catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"no answer from {server}{url} within {_http.Timeout.TotalSeconds:0} s", ex);
                }
                using var response = sent;
                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    // The body is where the server names the parameter it rejected, and it is the
                    // only diagnostic when a seat is misconfigured -- the spec asks us to surface it
                    // verbatim, so it must not be dropped by EnsureSuccessStatusCode.
                    if (body.Length > 400) body = body.Substring(0, 400) + "...";
                    string failure = $"HTTP {(int)response.StatusCode} from {server}{url} -- {body}";

                    if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests && busyWatch.Elapsed < BusyTimeout)
                    {
                        limitedCount++;
                        var after = response.Headers.RetryAfter;
                        var wait = after?.Delta ?? (after?.Date is { } at ? at - DateTimeOffset.UtcNow : (TimeSpan?)null) ?? busyDelay;
                        if (wait < RetryDelay) wait = RetryDelay;
                        if (wait > TimeSpan.FromMinutes(1)) wait = TimeSpan.FromMinutes(1);
                        await Task.Delay(wait, cancellationToken);
                        busyDelay = TimeSpan.FromTicks(Math.Min(busyDelay.Ticks * 2, BusyMaxDelay.Ticks));
                        continue;
                    }

                    if (response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable && busyWatch.Elapsed < BusyTimeout)
                    {
                        busyCount++;
                        await Task.Delay(busyDelay, cancellationToken);
                        busyDelay = TimeSpan.FromTicks(Math.Min(busyDelay.Ticks * 2, BusyMaxDelay.Ticks));
                        continue;
                    }

                    // A refused token is not transient: retrying only doubles the refusal.
                    if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                        throw new HttpRequestException(
                            $"{failure} ({Name} refused the request: " +
                            (string.IsNullOrWhiteSpace(BearerToken) ? "it wants a bearer token and none is set)" : "the bearer token was not accepted)"),
                            null, response.StatusCode);

                    if (firstFailure != null)
                        throw new HttpRequestException($"{failure} (retried once; the first attempt got: {firstFailure})");
                    firstFailure = failure;
                    await Task.Delay(RetryDelay, cancellationToken);
                    continue;
                }

                try
                {
                    string? retried = firstFailure == null ? null : $"retried once after: {firstFailure}";
                    if (busyCount > 0)
                        retried = (retried == null ? "" : retried + "; ")
                            + $"server busy (503) {busyCount} time(s), answered after {busyWatch.Elapsed.TotalSeconds:0.0}s";
                    if (limitedCount > 0)
                        retried = (retried == null ? "" : retried + "; ")
                            + $"rate limited (429) {limitedCount} time(s), answered after {busyWatch.Elapsed.TotalSeconds:0.0}s";
                    if (networkCount > 0)
                        retried = (retried == null ? "" : retried + "; ")
                            + $"not reached {networkCount} time(s) ({networkFailure}), answered after {busyWatch.Elapsed.TotalSeconds:0.0}s";
                    return (JsonDocument.Parse(body), retried);
                }
                catch (JsonException ex)
                {
                    if (body.Length > 400) body = body.Substring(0, 400) + "...";
                    throw new InvalidOperationException($"Unreadable answer from {server}{url} -- {body}", ex);
                }
            }
        }

        public void Dispose()
        {
            if (_ownsHttpClient) _http.Dispose();
        }
    }

    /// <summary>
    /// What a Seat Robot API server says it understands, read from its <c>GET /</c> body (spec, "GET /"):
    /// <c>playsSystems</c>, <c>readsSystems</c>, <c>cardings</c> and the <c>defaults</c> it plays when a
    /// parameter is absent. A body without <c>playsSystems</c> -- a landing page, <c>{"status":"ok"}</c>,
    /// no JSON at all -- supports none of the parameters (<see cref="SupportsSystems"/> false), and
    /// <see cref="SystemParams"/> then sends nothing. <c>"players": true</c> asks, independently of
    /// the systems, for who sits where (<see cref="PlayerParams"/>).
    /// </summary>
    public sealed record SeatApiCapabilities(
        IReadOnlyList<string> PlaysSystems,
        IReadOnlyList<string> ReadsSystems,
        IReadOnlyList<string> Cardings,
        IReadOnlyDictionary<string, string> Defaults)
    {
        public static readonly SeatApiCapabilities None = new(
            Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), new Dictionary<string, string>());

        public bool SupportsSystems => PlaysSystems.Count > 0;

        /// <summary>The server's <c>GET /</c> says <c>"players": true</c>: send it who sits where.</summary>
        public bool SupportsPlayers { get; init; }

        /// <summary>
        /// The server's <c>GET /</c> says <c>"match": true</c>: tell it when a match starts and ends
        /// (<c>GET /?match=start</c>, <c>GET /?match=end</c>, spec section 4), so it can set up and
        /// check before the first board -- Brill.Service loads the opponents' system then -- and free
        /// what the match used afterwards.
        /// </summary>
        public bool SupportsMatch { get; init; }

        /// <summary>
        /// The server's <c>GET /</c> says <c>"manualAlerts": true</c>: its engine stops for a human when
        /// an opponent's call is ALERTED (a Table Manager engine that opens a dialog on an alert), so the
        /// alert marker is taken off its <c>meanings</c> entries; the explanations still go. The alerts
        /// are still recorded -- they come from the CALLER's answer, not from what this server is told.
        /// </summary>
        public bool ManualAlerts { get; init; }

        /// <summary>
        /// False when the server's <c>GET /</c> says <c>"givenAuctions": false</c>: Abra.TmSeatApi in front
        /// of a Table Manager engine with no <c>TM_GIVEN_COMMAND</c>, which must make its OWN earlier calls
        /// and cards itself and refuses a request whose auction or play already holds one. True when the
        /// field is absent -- an ordinary Seat Robot API server is stateless and is simply told everything.
        /// </summary>
        public bool GivenAuctions { get; init; } = true;

        /// <summary>
        /// False when the server's <c>GET /</c> says <c>"stateless": false</c> (Abra.TmSeatApi): a <c>/bid</c>
        /// must continue the board its seat is in, so the seat's OWN earlier calls have to be asked of it, never
        /// told. <see cref="GivenAuctions"/> does not lift that for bidding: its given-auction engine is used
        /// only when a board's first request is a <c>/lead</c> or <c>/play</c>. True when the field is absent.
        /// </summary>
        public bool Stateless { get; init; } = true;

        /// <summary>
        /// The server's <c>GET /</c> says <c>"dummyProgress": true</c>: when its seat is DUMMY it wants the
        /// play as it goes -- a <c>/play</c> asked as dummy's own seat after each card, answered with
        /// <c>{"progress": true}</c> (spec, "Dummy progress"). Abra.TmSeatApi asks for it: a Table Manager
        /// engine that sits as dummy hears nothing until the board-over otherwise, and then has 52 cards to
        /// take in at once (Blue Chip Bridge: ~80 s).
        /// </summary>
        public bool DummyProgress { get; init; }

        /// <summary>
        /// The server's <c>GET /</c> says <c>"readings": true</c>: a <c>/bid</c> sent <c>readings=true</c> answers how its
        /// system reads every earlier call (spec, "How you read the auction"). The robot probe asks it what a call MEANS,
        /// which a hand that makes the call cannot always show.
        /// </summary>
        public bool Readings { get; init; }

        /// <summary>
        /// The server's <c>preferred</c> object, answered to a <c>GET /</c> that named the session
        /// (<see cref="SeatApiSession"/>): any of <c>ourSystem</c>, <c>ourCarding</c> (what its side
        /// plays) and <c>theirSystem</c>, <c>theirCarding</c> (what it reads the opponents with), each a
        /// name it lists. Empty when it stated none: we then send what we always sent.
        /// </summary>
        public IReadOnlyDictionary<string, string> Preferred { get; init; } = new Dictionary<string, string>();

        private static readonly (PbnPlayer Seat, string Parameter)[] PlayerParameters =
        {
            (PbnPlayer.N, "north"), (PbnPlayer.E, "east"), (PbnPlayer.S, "south"), (PbnPlayer.W, "west"),
        };

        public static SeatApiCapabilities Parse(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return None;
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return None;
                return new SeatApiCapabilities(Names(root, "playsSystems"), Names(root, "readsSystems"), Names(root, "cardings"), NameMap(root, "defaults"))
                {
                    Preferred = NameMap(root, "preferred", SeatApiSession.SystemParameters),
                    SupportsPlayers = root.TryGetProperty("players", out var players) && players.ValueKind == JsonValueKind.True,
                    SupportsMatch = root.TryGetProperty("match", out var match) && match.ValueKind == JsonValueKind.True,
                    ManualAlerts = root.TryGetProperty("manualAlerts", out var manual) && manual.ValueKind == JsonValueKind.True,
                    GivenAuctions = !(root.TryGetProperty("givenAuctions", out var given) && given.ValueKind == JsonValueKind.False),
                    Stateless = !(root.TryGetProperty("stateless", out var stateless) && stateless.ValueKind == JsonValueKind.False),
                    DummyProgress = root.TryGetProperty("dummyProgress", out var progress) && progress.ValueKind == JsonValueKind.True,
                    Readings = root.TryGetProperty("readings", out var readings) && readings.ValueKind == JsonValueKind.True,
                };
            }
            catch (JsonException)
            {
                return None;
            }
        }

        /// <summary>An object of non-empty string values; with <paramref name="only"/>, only those keys, spelled as there.</summary>
        private static Dictionary<string, string> NameMap(JsonElement root, string property, IReadOnlyList<string>? only = null)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty(property, out var o) && o.ValueKind == JsonValueKind.Object)
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.String || p.Value.GetString()?.Trim() is not { Length: > 0 } v) continue;
                    if (only == null) map[p.Name] = v;
                    else if (only.FirstOrDefault(k => k.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) is { } key) map[key] = v;
                }
            return map;
        }

        private static string[] Names(JsonElement root, string property)
            => root.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                      .Select(e => e.GetString()!).Where(s => s.Length > 0).ToArray()
                : Array.Empty<string>();

        /// <summary>
        /// The parameters to send, as "name=value": <c>ourSystem</c> only if the server PLAYS that name,
        /// <c>theirSystem</c> only if it READS it, each carding only if it is in <c>cardings</c> -- and
        /// none at all without <c>playsSystems</c>. Spelled as the server advertised it.
        /// </summary>
        /// <summary>
        /// <paramref name="negotiated"/> (from <see cref="SystemParams"/>) with the team's own system and carding
        /// parameters winning: a name in <paramref name="handSet"/> (SeatMatch <c>--*-param</c>, Match Control's
        /// per-robot tables) replaces the negotiated one, as it does on every request (NegotiatedParamsAsync). For
        /// the match hook, which otherwise told RoboBridge theirSystem=BBA-ZBridge while each /bid said Ben21
        /// (2026-12-11).
        /// </summary>
        public static List<string> WithHandSet(IEnumerable<string> negotiated, IEnumerable<string> handSet)
        {
            static string Name(string p) { int eq = p.IndexOf('='); return eq > 0 ? Uri.UnescapeDataString(p[..eq]) : p; }
            var systems = new[] { "ourSystem", "theirSystem", "ourCarding", "theirCarding" };
            var hand = handSet.Where(p => systems.Contains(Name(p), StringComparer.OrdinalIgnoreCase)).ToList();
            return negotiated.Where(n => !hand.Any(h => Name(h).Equals(Name(n), StringComparison.OrdinalIgnoreCase)))
                             .Concat(hand).ToList();
        }

        public IReadOnlyList<string> SystemParams(string? ourSystem, string? theirSystem, string? ourCarding, string? theirCarding)
        {
            var result = new List<string>();
            if (!SupportsSystems) return result;
            Add(result, "ourSystem", ourSystem, PlaysSystems);
            Add(result, "theirSystem", theirSystem, ReadsSystems);
            Add(result, "ourCarding", ourCarding, Cardings);
            Add(result, "theirCarding", theirCarding, Cardings);
            return result;
        }

        /// <summary>
        /// Who sits where, as "name=value": <c>north</c>/<c>east</c>/<c>south</c>/<c>west</c> with each
        /// seat's player name, <c>event</c>, and in a teams match <c>room</c> (<c>Open</c>/<c>Closed</c>) --
        /// only to a server that advertised <c>"players": true</c>. A seat with no name is left out.
        /// </summary>
        public IReadOnlyList<string> PlayerParams(IReadOnlyDictionary<PbnPlayer, string>? playerNames, string? eventName, string? room = null)
        {
            var result = new List<string>();
            if (!SupportsPlayers) return result;
            if (playerNames != null)
                foreach (var (seat, parameter) in PlayerParameters)
                    if (playerNames.TryGetValue(seat, out var name) && !string.IsNullOrWhiteSpace(name))
                        result.Add($"{parameter}={Uri.EscapeDataString(name)}");
            if (!string.IsNullOrWhiteSpace(eventName))
                result.Add($"event={Uri.EscapeDataString(eventName)}");
            if (!string.IsNullOrWhiteSpace(room))
                result.Add($"room={Uri.EscapeDataString(room)}");
            return result;
        }

        private static void Add(List<string> result, string parameter, string? name, IReadOnlyList<string> advertised)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            // A card name and its old alias (GIB-BBO / 21GF-GIB) are one system: sent in the spelling the
            // server lists, so a server that lists only the old names keeps working (SeatApiCardNames). A card
            // the server does not list goes as its generic system when it lists that (LIA-21GF -> 21GF).
            string? match = SeatApi.SeatApiCardNames.AdvertisedOrFamily(name, advertised);
            if (match != null) result.Add($"{parameter}={Uri.EscapeDataString(match)}");
        }

        /// <summary>One line for a match header: what the server advertised, or that it advertised nothing.</summary>
        public string Describe()
        {
            string players = (SupportsPlayers ? "; asks for players (north/east/south/west, event and room are sent)" : "")
                + (ManualAlerts ? "; handles alerts by hand (explanations are sent, alerts are not)" : "");
            if (!SupportsSystems)
                return (Defaults.Count == 0
                    ? "advertises no system names (none are sent)"
                    : $"advertises no system names (none are sent); defaults {string.Join(" ", Defaults.Select(kv => $"{kv.Key}={kv.Value}"))}") + players;
            string line = $"plays [{string.Join(", ", PlaysSystems)}]  reads [{string.Join(", ", ReadsSystems)}]  cardings [{string.Join(", ", Cardings)}]";
            if (Defaults.Count > 0) line += $"  defaults {string.Join(" ", Defaults.Select(kv => $"{kv.Key}={kv.Value}"))}";
            if (Preferred.Count > 0) line += $"  prefers {string.Join(" ", Preferred.Select(kv => $"{kv.Key}={kv.Value}"))}";
            return line + players;
        }

        /// <summary>
        /// Whether <paramref name="name"/>, a <see cref="Preferred"/> value for <paramref name="parameter"/>, is one
        /// this server lists for that parameter (<c>ourSystem</c> in <c>playsSystems</c>, <c>theirSystem</c> in
        /// <c>readsSystems</c>, a carding in <c>cardings</c>); null when it is not, else the spelling it lists.
        /// </summary>
        public string? Listed(string parameter, string name) => SeatApi.SeatApiCardNames.Advertised(name, parameter switch
        {
            "ourSystem" => PlaysSystems,
            "theirSystem" => ReadsSystems,
            _ => Cardings,
        });
    }

    /// <summary>
    /// The session a <c>GET /</c> is asked about (the Seat Robot API section 4, "The session you are asked
    /// about"), so the server can answer with the cards it prefers for it: <c>eventType</c> (<c>daily</c> or
    /// <c>match</c>), <c>event</c>, <c>partner</c> and <c>opponents</c> (names as section 3's Players gives
    /// them). Sent to every server: one that does not read them answers as to a plain <c>GET /</c>.
    /// </summary>
    public sealed record SeatApiSession(string EventType, string? Event, string? Partner, string? Opponents)
    {
        public const string Daily = "daily";
        public const string Match = "match";

        /// <summary>The four names <c>preferred</c> may carry, in the spec's spelling.</summary>
        public static readonly IReadOnlyList<string> SystemParameters = new[] { "ourSystem", "ourCarding", "theirSystem", "theirCarding" };

        /// <summary>
        /// <paramref name="baseUrl"/> with the session's parameters added to its query, the path left exactly as
        /// the plain <c>GET /</c> asks it (a slash added there makes some servers redirect).
        /// </summary>
        public string AppendTo(string baseUrl)
        {
            var query = new List<string> { $"eventType={Uri.EscapeDataString(EventType)}" };
            if (!string.IsNullOrWhiteSpace(Event)) query.Add($"event={Uri.EscapeDataString(Event)}");
            if (!string.IsNullOrWhiteSpace(Partner)) query.Add($"partner={Uri.EscapeDataString(Partner)}");
            if (!string.IsNullOrWhiteSpace(Opponents)) query.Add($"opponents={Uri.EscapeDataString(Opponents)}");
            return baseUrl + (baseUrl.Contains('?') ? "&" : "?") + string.Join("&", query);
        }
    }
}
