using System.Net.Http.Json;
using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>A visitor's match request as Abra.LiveHost keeps it (its MatchRequests.cs), contact included.</summary>
    public sealed class MatchRequestView
    {
        public string Id { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public string Home { get; set; } = "";
        public string Away { get; set; } = "";
        /// <summary>The cards the requester chose; null = the engine's default.</summary>
        public string? HomeCard { get; set; }
        public string? AwayCard { get; set; }
        public int Boards { get; set; }
        public string? PbnName { get; set; }
        public string Name { get; set; } = "";
        public string? Contact { get; set; }
        public string? Comment { get; set; }
        /// <summary>The requester's IP address, as the live host saw it (operator only).</summary>
        public string? ClientAddress { get; set; }
        /// <summary>The Bridge Challenge username the requester came with; unverified (operator only).</summary>
        public string? User { get; set; }
        public string Status { get; set; } = "";
        public string? Note { get; set; }
        public string? JobId { get; set; }
        public string? MatchState { get; set; }
        /// <summary>A replay request (the past matches' Replay link): the job id of the match whose robots and boards it plays again.</summary>
        public string? ReplayOf { get; set; }
        /// <summary>The pace the requester chose on the public form (ms between decisions); null = the operator's.</summary>
        public int? Pace { get; set; }
        /// <summary>The BigDeal seed the requester gave for generated boards (the same boards as every match with it); null = new random boards.</summary>
        public string? Seed { get; set; }
        /// <summary>
        /// The requester's choice: on the live page (true, the default) or off it (false), which plays the match in the
        /// parallel pool without waiting for the streamed lane. The Accept dialog prefills its checkbox with it.
        /// </summary>
        public bool Stream { get; set; } = true;
        /// <summary>What the requester chose that the home robot is told about the away robot's card ("-" = nothing), and the other way; null = not asked.</summary>
        public string? HomeReads { get; set; }
        public string? AwayReads { get; set; }
        /// <summary>
        /// One table against a field: Away sits South and Home in the other three seats, on every board of the uploaded
        /// field file, and the table is scored against the field's results. Null or false = a team match.
        /// </summary>
        public bool? Field { get; set; }
        /// <summary>The field file's [Event]; null when it has none.</summary>
        public string? FieldEvent { get; set; }
        /// <summary>The field file's [BiddingSystem]: what the robots around the field's tables bid; null when it does not say.</summary>
        public string? FieldSystem { get; set; }
    }

    /// <summary>
    /// Match requests from the public live page. They are KEPT by Abra.LiveHost, which is what the public
    /// reaches; this side reads and decides them over the live host's publish port (LIVEHOST_PUBLISH_URL), the
    /// same trusted channel SeatMatch streams on, so Match Control itself stays off the internet.
    /// </summary>
    public sealed class LiveHostRequests
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly HttpClient _http;
        private readonly string? _base;
        /// <summary>The engine list last posted, so an unchanged one is not posted every 30 s.</summary>
        private readonly PublishedPayload _engines = new();

        public LiveHostRequests(IHttpClientFactory factory, MatchRunnerOptions options)
        {
            _http = factory.CreateClient("livehost");
            _base = string.IsNullOrEmpty(options.PublishUrl) ? null : options.PublishUrl.TrimEnd('/') + "/";
        }

        public bool Enabled => _base != null;

        public async Task<List<MatchRequestView>> ListAsync(CancellationToken ct = default)
        {
            if (_base == null) return new();
            try
            {
                return await _http.GetFromJsonAsync<List<MatchRequestView>>(_base + "requests", Json, ct).ConfigureAwait(false) ?? new();
            }
            catch (HttpRequestException) when (!ct.IsCancellationRequested)
            {
                // Once more on a fresh connection: a GET is safe to repeat, and the first failure is almost
                // always a pooled connection the live host had already closed.
                await Task.Delay(300, ct).ConfigureAwait(false);
                return await _http.GetFromJsonAsync<List<MatchRequestView>>(_base + "requests", Json, ct).ConfigureAwait(false) ?? new();
            }
        }

        public async Task<Stream> PbnAsync(string id, CancellationToken ct = default)
        {
            var r = await _http.GetAsync(_base + $"requests/{id}.pbn", ct).ConfigureAwait(false);
            r.EnsureSuccessStatusCode();
            var ms = new MemoryStream();
            await r.Content.CopyToAsync(ms, ct).ConfigureAwait(false);
            ms.Position = 0;
            return ms;
        }

        public async Task UpdateAsync(string id, object update, CancellationToken ct = default)
        {
            var r = await _http.PostAsJsonAsync(_base + $"requests/{id}", update, Json, ct).ConfigureAwait(false);
            r.EnsureSuccessStatusCode();
        }

        public async Task PublishEnginesAsync(IEnumerable<EngineDef> engines, EngineCards cards, CancellationToken ct = default)
        {
            if (_base == null) return;
            // Every engine, sorted like this app's pickers; one not offered to visitors (requestable false, or
            // hours "closed") is listed greyed out and refused. An engine with hours says so: it plays only
            // then. With the cards it can be entered with, the default first.
            var all = engines.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var offered = all.Where(e => e.OfferedToVisitors).ToList();
            var list = all.Select(e =>
            {
                var c = cards.For(e);
                return new
                {
                    name = e.Name,
                    available = e.OfferedToVisitors,
                    note = !e.OfferedToVisitors ? null
                        : e.Hours is { Length: > 0 } h ? $"plays only {h} arena time; a match outside that waits, or pauses until it opens" : null,
                    cards = c.Cards,
                    defaultCard = c.Default,
                    // The system each card is bid with (GIB-BBO -> BBOGib): the form matches a field file's [BiddingSystem] with it.
                    cardSystems = c.Cards.ToDictionary(card => card, card => SeatApi.SeatApiSystems.SystemFor(card) ?? card),
                    reads = e.OfferedToVisitors ? ReadsFor(e, offered, cards) : null,
                    // What a visitor may choose from when it does not know the other robot's card.
                    readsSystems = e.OfferedToVisitors ? cards.ReadsOf(e).ReadsSystems : null,
                };
            });
            // Posted at start-up and then only when it changed. The live host keeps the list in its data folder,
            // so it survives a restart of the live host without being sent again.
            string payload = JsonSerializer.Serialize(list, Json);
            if (_engines.IsUnchanged(payload)) return;
            using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
            var r = await _http.PostAsync(_base + "publish-request-engines", content, ct).ConfigureAwait(false);
            r.EnsureSuccessStatusCode();
            _engines.Sent(payload);
        }

        /// <summary>One reading as the request form shows it: how good, the name the reader is told, and whether the visitor is asked about it.</summary>
        public sealed record CardReadView(string Quality, string? Told, bool Asks, string? Suggest = null);

        /// <summary>
        /// How <paramref name="reader"/> reads every other offered robot on each of its cards: opponent -> card
        /// -> reading. The request form shows the two directions of the chosen pairing before it is sent.
        /// </summary>
        public static Dictionary<string, Dictionary<string, CardReadView>> ReadsFor(EngineDef reader, IEnumerable<EngineDef> opponents, EngineCards cards)
        {
            var reads = cards.ReadsOf(reader);
            var result = new Dictionary<string, Dictionary<string, CardReadView>>();
            foreach (var opponent in opponents)
            {
                if (opponent.Name == reader.Name) continue;
                var byCard = new Dictionary<string, CardReadView>();
                foreach (var card in cards.For(opponent).Cards)
                {
                    var r = CardAlignment.For(reader, opponent, TeamArguments.Chosen(opponent, card), reads);
                    byCard[card] = new CardReadView(r.Quality, r.Told, r.Asks, r.Suggest);
                }
                result[opponent.Name] = byCard;
            }
            return result;
        }
    }

    /// <summary>
    /// Keeps the live host's request side current, every 30 s: the robots a visitor may pick (engines.json
    /// without <c>"requestable": false</c>), and the state of each accepted request's match, so the public
    /// list says "playing now" / "played" without anyone touching it.
    /// </summary>
    public sealed class RequestSync : BackgroundService
    {
        private readonly LiveHostRequests _requests;
        private readonly MatchRunner _runner;
        private readonly MatchRunnerOptions _options;
        private readonly RequestMailer _mailer;
        private readonly EngineCards _cards;
        private readonly ILogger<RequestSync> _log;
        private string? _lastError;

        public RequestSync(LiveHostRequests requests, MatchRunner runner, MatchRunnerOptions options, RequestMailer mailer, EngineCards cards, ILogger<RequestSync> log)
        {
            _requests = requests;
            _runner = runner;
            _options = options;
            _mailer = mailer;
            _cards = cards;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_requests.Enabled) return;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await SyncOnceAsync(stoppingToken).ConfigureAwait(false);
                    _lastError = null;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
                {
                    if (stoppingToken.IsCancellationRequested) return;
                    // Once per distinct failure: the live host restarting is not worth a line every 30 s.
                    if (ex.Message != _lastError) _log.LogWarning("Match requests: could not sync with the live host: {Message}", ex.Message);
                    _lastError = ex.Message;
                }
                try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false); }
                catch (TaskCanceledException) { return; }
            }
        }

        public async Task SyncOnceAsync(CancellationToken ct = default)
        {
            var engines = EngineCatalog.Load(_options.DataDir);
            // Each engine's cards, from its GET / every 10 minutes (EngineCards.RefreshEvery); a slow server
            // delays this sync by at most the ask's 10 s.
            await _cards.RefreshAsync(engines, ct).ConfigureAwait(false);
            await _requests.PublishEnginesAsync(engines, _cards, ct).ConfigureAwait(false);
            var list = await _requests.ListAsync(ct).ConfigureAwait(false);
            foreach (var r in list)
            {
                if (r.Status != "accepted" || r.JobId == null) continue;
                var job = _runner.Find(r.JobId);
                string? state = job?.State.ToString();
                if (state != null && state != r.MatchState)
                    await _requests.UpdateAsync(r.Id, new { matchState = state }, ct).ConfigureAwait(false);
            }
            // The requester's mails: started, then the result with the PBN (RequestMail.cs).
            await _mailer.SendDueAsync(list, ct).ConfigureAwait(false);
        }
    }
}
