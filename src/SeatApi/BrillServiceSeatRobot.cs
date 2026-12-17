using System.Text;
using System.Text.Json;
using Abra.Pbn;

namespace SeatApi
{
    /// <summary>
    /// A seat played by a Brill.Service instance over HTTP -- one <c>/bid</c> per call, one
    /// <c>/lead</c> or <c>/play</c> per card. This is the request shape
    /// <c>Brill.PlayDriver</c> already drives a whole board with, and the shape a foreign
    /// engine's client will take: give each seat its own base URL and the four seats can sit on
    /// four different machines.
    ///
    /// Its per-seat knowledge is genuinely limited to what is sent -- own hand, dummy once
    /// faced, auction, cards played -- so a service seat and a direct seat are not quite the
    /// same experiment; see <see cref="SeatCardRequest.Game"/>.
    /// </summary>
    public sealed class BrillServiceSeatRobot : ISeatRobot
    {
        private readonly HttpClient _http;
        private readonly bool _ownsHttpClient;

        public BrillServiceSeatRobot(string baseUrl, string systemName, string engineName, HttpClient? httpClient = null)
        {
            BaseUrl = (baseUrl ?? "").TrimEnd('/');
            EngineName = engineName;
            Name = $"Brill/{systemName} ({engineName}, service)";

            if (httpClient != null)
            {
                _http = httpClient;
            }
            else
            {
                // Accept the ASP.NET Core dev certificate, as Brill.PlayDriver does -- a seat
                // pointed at https://localhost otherwise fails validation on every request.
                var handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, _, _, _) => true
                };
                _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
                _ownsHttpClient = true;
            }
        }

        public string Name { get; }

        public string Transport => BaseUrl;

        public string BaseUrl { get; }

        public string EngineName { get; }

        /// <summary>
        /// Extra query parameters appended to every /lead and /play request -- the Engine
        /// Settings dials, so a service seat honours the same configuration a direct seat gets
        /// through <c>PlayConfigBuilder</c>.
        /// </summary>
        public IReadOnlyList<string> PlayQueryParams { get; init; } = Array.Empty<string>();

        public async Task<SeatBidResult> GetBidAsync(SeatBidRequest request, CancellationToken cancellationToken)
        {
            // The bidder's side plays SystemName and the other side OpponentSystemName, exactly as
            // for a card: without them /bid read the opponents' calls through the instance's own
            // system, so a match against WBridge5 on a host that HAS WBridge5.system.bin still
            // modelled every WBridge5 call as a Brill call.
            var builder = new StringBuilder("/bid?")
                .Append($"hand={Uri.EscapeDataString(request.Hand)}")
                .Append($"&seat={request.Seat}")
                .Append($"&dealer={request.Dealer}")
                .Append($"&ctx={Uri.EscapeDataString(SeatRobotEncoding.ToContext(request.Auction))}")
                .Append($"&vul={Uri.EscapeDataString(request.Vulnerability.ToPbnString())}")
                .Append($"&board={Uri.EscapeDataString(request.BoardNumber)}")
                .Append("&user=robottable");
            if (request.IncludeReadings) builder.Append("&readings=true");
            AppendArchiveParams(builder, request.PbnLabel, request.EventName);
            AppendMeanings(builder, request.Auction, ForeignOnly(request.AuctionExplanations, request.AuctionIsExternal), request.Dealer, request.Seat, request.IncludePartnerMeanings);
            AppendSystems(builder, request.Seat, request.SystemName, request.OpponentSystemName);
            string url = builder.ToString();

            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var doc = await GetJsonAsync(url, cancellationToken);
            sw.Stop();

            var root = doc.RootElement;
            if (!root.TryGetProperty("bid", out var bidEl))
            {
                // The service answers {"message":"Bidding is over"} rather than a call when the
                // auction has already ended; the table decides that itself, so seeing it here
                // means the two disagree -- surface it rather than inventing a Pass.
                var message = root.TryGetProperty("message", out var m) ? m.GetString() : root.GetRawText();
                throw new InvalidOperationException($"/bid returned no call for {request.Seat}: {message}");
            }

            string bid = SeatRobotEncoding.NormaliseBid(bidEl.GetString() ?? "Pass");
            string? explanation = root.TryGetProperty("explanation", out var expEl) ? expEl.GetString() : null;

            // How this seat read the calls before it -- recorded beside a foreign seat's own
            // announcement, never sent on as one.
            List<string?>? readings = null;
            if (root.TryGetProperty("readings", out var readingsEl) && readingsEl.ValueKind == JsonValueKind.Array)
                readings = readingsEl.EnumerateArray()
                    .Select(r => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("explanation", out var e)
                        ? e.GetString() : null)
                    .ToList();

            var log = new List<string> { $"GET {BaseUrl}{url}" };
            return new SeatBidResult(bid, explanation, log, sw.Elapsed, Readings: readings);
        }

        public async Task<SeatCardResult> GetCardAsync(SeatCardRequest request, CancellationToken cancellationToken)
        {
            string ctx = SeatRobotEncoding.ToContext(request.Auction);
            string vul = request.Vulnerability.ToPbnString();
            var url = new StringBuilder();

            if (request.IsOpeningLead)
            {
                url.Append("/lead?")
                   .Append($"hand={Uri.EscapeDataString(request.Hand)}")
                   .Append($"&seat={request.Seat}");
            }
            else
            {
                // /play rejects an empty `played` and tells the caller to use /lead, so the
                // branch above is required, not an optimisation.
                string played = SeatRobotEncoding.ToPlayed(request.CardsPlayed);
                url.Append("/play?")
                   .Append($"hand={Uri.EscapeDataString(request.Hand)}")
                   .Append($"&dummy={Uri.EscapeDataString(request.Dummy ?? "")}")
                   .Append($"&seat={request.Seat}")
                   .Append($"&played={Uri.EscapeDataString(played)}");
            }

            url.Append($"&dealer={request.Dealer}")
               .Append($"&ctx={Uri.EscapeDataString(ctx)}")
               .Append($"&vul={Uri.EscapeDataString(vul)}")
               .Append($"&board={Uri.EscapeDataString(request.BoardNumber)}")
               .Append("&user=robottable");
            AppendArchiveParams(url, request.PbnLabel, request.EventName);
            AppendMeanings(url, request.Auction, ForeignOnly(request.AuctionExplanations, request.AuctionIsExternal), request.Dealer, request.Decider, request.IncludePartnerMeanings);
            // The DECIDER's side plays SystemName -- mirrors BrillDirectSeatRobot, which resolves
            // the pair from request.Decider for a card and request.Seat for a call.
            AppendSystems(url, request.Decider, request.SystemName, request.OpponentSystemName);
            AppendExternal(url, request.Dealer, request.AuctionIsExternal);

            foreach (var param in PlayQueryParams)
                url.Append('&').Append(param);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var doc = await GetJsonAsync(url.ToString(), cancellationToken);
            sw.Stop();

            var root = doc.RootElement;
            if (!root.TryGetProperty("card", out var cardEl) || cardEl.GetString() is not { } cardStr)
                throw new InvalidOperationException($"No card in the response for {request.Seat}: {root.GetRawText()}");

            var card = SeatRobotEncoding.ParseCard(cardStr, request.Seat);

            double score = root.TryGetProperty("score", out var scoreEl) && scoreEl.ValueKind == JsonValueKind.Number
                ? scoreEl.GetDouble()
                : 0;

            var log = new List<string> { $"GET {BaseUrl}{url}" };
            return new SeatCardResult(card, score, log, sw.Elapsed);
        }

        /// <summary>
        /// The archive identity of the board, when the session has one -- see
        /// <see cref="SeatCardRequest.PbnLabel"/>. The service uses the label for the
        /// play-decision log folder and for the PBN snapshot it writes at the end of the board,
        /// and the event name for that snapshot's [Event]; both are simply absent from the
        /// request when the table is not being archived, which is the behaviour a seat had
        /// before the session could name itself.
        /// </summary>
        private static void AppendArchiveParams(StringBuilder url, string? pbnLabel, string? eventName)
        {
            if (!string.IsNullOrWhiteSpace(pbnLabel))
                url.Append($"&pbn_label={Uri.EscapeDataString(pbnLabel)}");
            if (!string.IsNullOrWhiteSpace(eventName))
                url.Append($"&event={Uri.EscapeDataString(eventName)}");
        }

        /// <summary>
        /// What <paramref name="seat"/> may be told about the calls so far, as the service's
        /// <c>meanings</c> parameter -- a JSON array index-aligned with <c>ctx</c>, omitted when
        /// nothing visible has text. The OPPONENTS' explanations only, unless the table permits
        /// partner's; then they are sent too, with <c>partnerMeanings=true</c>, which is the
        /// service's own switch for letting them shape the bid (it withholds them otherwise).
        ///
        /// A service seat needs it for the same reason a foreign one does: it is told only the auction tokens,
        /// so a call it has no rule for is read through the announced text and without it a foreign seat's
        /// conventional 2C arrives as natural clubs. The direct seat has had the explanations all along -- <see
        /// cref="SeatBidRequest.AuctionExplanations"/> is handed to every robot; only the two over the wire used
        /// to drop them.
        /// </summary>
        private static void AppendMeanings(StringBuilder url, IReadOnlyList<string> auction, IReadOnlyList<string?> explanations,
            PbnPlayer dealer, PbnPlayer seat, bool includePartner)
        {
            string? meanings = SeatRobotEncoding.ToMeanings(auction, explanations, dealer, seat, includePartner);
            if (meanings != null)
                url.Append($"&meanings={Uri.EscapeDataString(meanings)}");
            // Said even when no partner entry happened to carry text: it is the table's permission,
            // not a description of this array.
            if (includePartner)
                url.Append("&partnerMeanings=true");
        }

        /// <summary>
        /// The explanations the service should hear: those of FOREIGN calls only, when the request
        /// says which calls are foreign. A call one of our own seats made was made by a rule the
        /// service already has; its text fed back is parsed as an announcement and can disagree
        /// with that rule. It is also what a human's table and a browser-played entrant's table
        /// send (bridge-widget.js buildSuggestedMeaningsArray, RobotAutoplay.meaningsParamFor), so
        /// at a daily's field table Brill's three seats hear the same thing whoever sits South.
        /// With nothing marked foreign every explanation is kept, as before.
        /// </summary>
        internal static IReadOnlyList<string?> ForeignOnly(IReadOnlyList<string?> explanations, IReadOnlyList<bool> isExternal)
        {
            if (explanations == null || isExternal == null || !isExternal.Contains(true))
                return explanations!;
            var kept = new string?[explanations.Count];
            for (int i = 0; i < kept.Length; i++)
                kept[i] = i < isExternal.Count && isExternal[i] ? explanations[i] : null;
            return kept;
        }

        /// <summary>
        /// Which system each SIDE plays, as the service's <c>nsSystem</c>/<c>ewSystem</c> parameters.
        ///
        /// At a mixed table the opponents bid their own system and Brill only has to TRANSLATE what
        /// they bid; reading their auction through Brill's rules instead makes a convention Brill
        /// does not play (Lia's exclusion Blackwood 5C) come back as a natural club bid. The direct
        /// seat has resolved the pair from <see cref="SeatCardRequest.OpponentSystemName"/> all
        /// along (<c>BrillDirectSeatRobot.ResolveSystemsAsync</c>); the service seat dropped it, so
        /// a SeatMatch modelled both sides as Brill.
        ///
        /// Sent on <c>/bid</c>, <c>/lead</c> and <c>/play</c> alike. <paramref name="decider"/> is the
        /// seat whose side plays <paramref name="ownSystem"/>: the bidder for a call, declarer for
        /// dummy's card.
        /// </summary>
        private static void AppendSystems(StringBuilder url, PbnPlayer decider, string ownSystem, string opponentSystem)
        {
            if (string.IsNullOrWhiteSpace(ownSystem) || string.IsNullOrWhiteSpace(opponentSystem))
                return;
            bool ownSideIsNs = decider.IsNorthSouth();
            string ns = ownSideIsNs ? ownSystem : opponentSystem;
            string ew = ownSideIsNs ? opponentSystem : ownSystem;
            url.Append($"&nsSystem={Uri.EscapeDataString(ns)}")
               .Append($"&ewSystem={Uri.EscapeDataString(ew)}");
        }

        /// <summary>
        /// Which seats' calls came from a FOREIGN engine, as the service's <c>external</c> parameter
        /// (a string of seat letters). A call marked <c>BidOrigin.External</c> has its inferred HCP
        /// floor treated as SOFT by the sampler, because a foreign engine's own valuation is only
        /// approximated by whichever of our rules happened to match -- an opponent that upgrades
        /// otherwise pins a floor we then reason from as if we had bid it ourselves.
        ///
        /// The service's parameter is per SEAT while
        /// <see cref="SeatCardRequest.AuctionIsExternal"/> is per CALL; a seat is one robot for the
        /// whole auction, so the two agree, and a seat is named when any of its calls is external.
        /// </summary>
        private static void AppendExternal(StringBuilder url, PbnPlayer dealer, IReadOnlyList<bool> auctionIsExternal)
        {
            if (auctionIsExternal == null || auctionIsExternal.Count == 0) return;

            var external = new HashSet<PbnPlayer>();
            var seat = dealer;
            for (int i = 0; i < auctionIsExternal.Count; i++)
            {
                if (auctionIsExternal[i]) external.Add(seat);
                seat = seat.GetNextPlayer();
            }
            if (external.Count == 0) return;

            var seats = new StringBuilder();
            foreach (var p in PbnPlayerExtensions.AllPlayers)
                if (external.Contains(p)) seats.Append(p.ToString());
            url.Append($"&external={seats}");
        }

        private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
        {
            using var response = await _http.GetAsync(BaseUrl + url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // EnsureSuccessStatusCode drops the body, which is where the service says WHICH
                // parameter it rejected -- the only useful part when a seat is misconfigured.
                if (body.Length > 400) body = body.Substring(0, 400) + "...";
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} from {BaseUrl}{url} -- {body}");
            }
            return JsonDocument.Parse(body);
        }

        public void Dispose()
        {
            if (_ownsHttpClient) _http.Dispose();
        }
    }
}
