using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using SeatApi;

namespace Abra.MatchControl
{
    /// <summary>One engine's cards: what it can be entered with, its default, and where the list came from.</summary>
    public sealed record EngineCardList(IReadOnlyList<string> Cards, string Default, string Source, DateTime? AskedUtc);


    /// <summary>A <c>GET /</c> answer as EngineCards keeps it.</summary>
    /// <param name="KeepsAGame"><c>"stateless": false</c>: it sits at one table, so it can play one match at a time.</param>
    /// <param name="Stated">The system it names as its own (<see cref="EngineCards.StatedDefault"/>), also when it lists none.</param>
    /// <param name="Players"><c>"players": true</c>: it wants to know who sits where.</param>
    /// <param name="Nearest"><c>"nearest"</c>: for a card of its own, the cards near to it, best first.</param>
    /// <param name="TableManager">It is a Table Manager robot behind Abra.TmSeatApi, by its <c>via</c>.</param>
    public sealed record EngineAnswer(IReadOnlyList<string>? Cards, string? Default, IReadOnlyList<string>? ReadsSystems, bool Players, string? Stated = null, bool KeepsAGame = false, IReadOnlyList<string>? Cardings = null, bool TableManager = false,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? Nearest = null);

    /// <summary>
    /// The cards each engine can be entered with: the <c>playsSystems</c> of its <c>GET /</c>, with
    /// <c>defaults.ourSystem</c> as the default, asked every <see cref="RefreshEvery"/> by <see
    /// cref="RequestSync"/> and published with the engines to the live host.
    /// <list type="bullet">
    /// <item>engines.json <c>"cards"</c> wins: for a server that lists nothing (BBO's, Jack) or lists more than it
    /// should be entered with (BBA-SeatApi lists every card it can read). Its first entry is the default.</item>
    /// <item>Else what the engine last answered. A failed ask keeps the previous answer.</item>
    /// <item>Else, never answered: the one card Match Control names it by today (<see cref="TeamArguments.GivenCard"/>).</item>
    /// </list>
    /// Old names are given as their card names (<c>21GF-GIB</c> -> <c>GIB-BBO</c>); a generic name (<c>SAYC</c>) and a name
    /// in no table (a server's own dialect) are kept as they are.
    /// </summary>
    public sealed class EngineCards
    {
        public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(10);
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
        /// <summary>For one robot that somebody waits for: a server that sleeps when nobody uses it may take over a minute to wake.</summary>
        private static readonly HttpClient Patient = new(new SocketsHttpHandler { ConnectTimeout = RobotInquiry.ConnectTimeout }) { Timeout = TimeSpan.FromSeconds(120) };

        private readonly ConcurrentDictionary<string, (EngineAnswer Answer, DateTime Utc)> _learned = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateTime> _asked = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Where the answers about cards are kept (<see cref="CardMatches"/>); null = none are.</summary>
        public string? DataDir { get; init; }

        /// <summary>By name and address: a robot added again at another address does not get the old one's list.</summary>
        private static string Key(EngineDef engine) => engine.Name + "\n" + engine.Url;

        /// <summary>The cards <paramref name="engine"/> can be entered with, by the rules above.</summary>
        public EngineCardList For(EngineDef engine)
        {
            if (engine.Cards is { Length: > 0 } listed)
            {
                var cards = Normalise(listed);
                return new EngineCardList(cards, cards[0], "engines.json", null);
            }
            if (_learned.TryGetValue(Key(engine), out var learned) && learned.Answer.Cards is { Count: > 0 } answered)
            {
                // The card set for it on the page Robots goes before the server's default, when the server plays it.
                if (engine.Plays is { } plays && answered.FirstOrDefault(c => SeatApiCardNames.Same(c, plays)) is { } ours)
                    return new EngineCardList(answered.Where(c => c == ours).Concat(answered.Where(c => c != ours)).ToList(), ours, "GET /", learned.Utc);
                return new EngineCardList(answered, learned.Answer.Default ?? answered[0], "GET /", learned.Utc);
            }
            string own = TeamArguments.GivenCard(engine);
            return new EngineCardList(new[] { own }, own, "its default card", null);
        }

        /// <summary>
        /// Why <paramref name="engine"/> cannot play <paramref name="card"/>, or null when it can (none or blank = its
        /// default). A card it is not entered with would be sent as ourSystem and answered 400, or played as its
        /// default with the match saying otherwise -- so a match, a round robin or a tournament team is refused.
        /// </summary>
        public string? CardError(EngineDef engine, string? card)
        {
            if (string.IsNullOrWhiteSpace(card)) return null;
            var list = For(engine);
            return list.Cards.Any(c => SeatApiCardNames.Same(c, card.Trim())) ? null
                : $"{engine.Name} is not entered with {card.Trim()}: its cards are {string.Join(", ", list.Cards)} ({list.Source}).";
        }

        /// <summary>The default card <paramref name="engine"/>'s GET / last stated (or engines.json <c>"cards"</c>' first); null when neither is known.</summary>
        public string? LearnedDefault(EngineDef engine)
        {
            var list = For(engine);
            return list.Source == "its default card" ? null : list.Default;
        }

        /// <summary>What <paramref name="engine"/> last said about reading the opponents, with what was answered about cards; nothing known = no list.</summary>
        /// <remarks>Only Abra.TmSeatApi picks the opponents' card from the players' names; another server that asks for the names and lists
        /// what it reads is told the card.</remarks>
        public EngineReads ReadsOf(EngineDef engine)
        {
            var matches = DataDir == null ? null : CardMatches.Load(DataDir);
            return _learned.TryGetValue(Key(engine), out var learned)
                ? new EngineReads(learned.Answer.ReadsSystems, learned.Answer.Players && learned.Answer.TableManager, learned.Answer.Cardings, matches)
                : new EngineReads(null, false, null, matches);
        }

        /// <summary>The cards <paramref name="engine"/>'s server says are near to <paramref name="card"/>, best first.</summary>
        public IReadOnlyList<string> NearestOf(EngineDef engine, string card)
            => _learned.TryGetValue(Key(engine), out var learned) && learned.Answer.Nearest is { } nearest
               && nearest.FirstOrDefault(n => SeatApiCardNames.Same(n.Key, card)).Value is { } near ? near : Array.Empty<string>();

        /// <summary>For the tests: an engine's GET / answer, as if it had been asked.</summary>
        public void Learn(EngineDef engine, EngineAnswer answer) => _learned[Key(engine)] = (answer, DateTime.UtcNow);

        /// <summary>
        /// Asks every engine not asked within <see cref="RefreshEvery"/>, in parallel: a closed one and one with no
        /// URL are not asked. Never throws.
        /// </summary>
        public async Task RefreshAsync(IEnumerable<EngineDef> engines, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var due = engines.Where(e => !e.Closed && !string.IsNullOrWhiteSpace(e.Url)
                                         && (!_asked.TryGetValue(Key(e), out var last) || now - last >= RefreshEvery)).ToList();
            await Task.WhenAll(due.Select(e => LearnAsync(Http, e, ct))).ConfigureAwait(false);
        }

        /// <summary>Asks one engine now, whenever it was last asked: just added, or Update on its card. Null when it did not answer; what it said before is then kept.</summary>
        public Task<EngineAnswer?> AskNowAsync(EngineDef engine, CancellationToken ct) => LearnAsync(Patient, engine, ct);

        private async Task<EngineAnswer?> LearnAsync(HttpClient http, EngineDef engine, CancellationToken ct)
        {
            _asked[Key(engine)] = DateTime.UtcNow;
            var answer = await AskAsync(http, engine, ct).ConfigureAwait(false);
            if (answer != null) _learned[Key(engine)] = (answer, DateTime.UtcNow);
            return answer;
        }

        private static async Task<EngineAnswer?> AskAsync(HttpClient http, EngineDef engine, CancellationToken ct)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, RobotInquiry.Endpoint(engine.Url, ""));
                if (!string.IsNullOrEmpty(engine.TokenEnv) && Environment.GetEnvironmentVariable(engine.TokenEnv) is { Length: > 0 } secret)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                return ReadAnswer(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>
        /// The cards in a <c>GET /</c> answer: <c>playsSystems</c>, card names for old names, the default
        /// (<c>defaults.ourSystem</c>, else the first) first. Null when it lists none. Public for the tests.
        /// </summary>
        public static (IReadOnlyList<string> Cards, string Default)? Read(string body)
            => ReadAnswer(body) is { Cards: { Count: > 0 } cards, Default: { } def } ? (cards, def) : null;

        /// <summary>
        /// A <c>GET /</c> answer: the cards (<see cref="Read"/>), <c>readsSystems</c> as listed and <c>players</c>.
        /// Null when it is not a JSON object.
        /// </summary>
        public static EngineAnswer? ReadAnswer(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                IReadOnlyList<string>? reads = root.TryGetProperty("readsSystems", out var r) && r.ValueKind == JsonValueKind.Array
                    ? r.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList() : null;
                bool players = root.TryGetProperty("players", out var p) && p.ValueKind == JsonValueKind.True;
                var cards = Cards(root);
                return new EngineAnswer(cards?.Cards, cards?.Default, reads is { Count: > 0 } ? reads : null, players, StatedDefault(body),
                    root.TryGetProperty("stateless", out var s) && s.ValueKind == JsonValueKind.False,
                    root.TryGetProperty("cardings", out var c) && c.ValueKind == JsonValueKind.Array
                        ? c.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList() : null,
                    // "Abra.TmSeatApi (Table Manager)"; robots installed before ABRA 1.0 have another prefix.
                    root.TryGetProperty("via", out var via) && via.ValueKind == JsonValueKind.String
                        && via.GetString()!.Contains("TmSeatApi", StringComparison.OrdinalIgnoreCase), Nearest(root));
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary><c>"nearest": {"MyRobot-21GF": ["GIB-BBO", "21GF"]}</c>; one name may stand without the brackets.</summary>
        private static Dictionary<string, IReadOnlyList<string>>? Nearest(JsonElement root)
        {
            if (!root.TryGetProperty("nearest", out var n) || n.ValueKind != JsonValueKind.Object) return null;
            var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var card in n.EnumerateObject())
                result[card.Name] = card.Value.ValueKind == JsonValueKind.String ? new[] { card.Value.GetString()! }
                    : card.Value.ValueKind == JsonValueKind.Array ? card.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList()
                    : Array.Empty<string>();
            return result;
        }

        private static (IReadOnlyList<string> Cards, string Default)? Cards(JsonElement root)
        {
            // The cards: playsSystems, the default (defaults.ourSystem) first.
            {
                if (!root.TryGetProperty("playsSystems", out var plays) || plays.ValueKind != JsonValueKind.Array)
                    return null;
                var names = plays.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList();
                if (names.Count == 0 || Normalise(names) is not { Count: > 0 } cards) return null;
                string? stated = OurSystem(root);
                // The default first, when it is one of the cards; a default it does not list is ignored.
                string? Listed(string name) => cards.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase))
                                               ?? cards.FirstOrDefault(c => SeatApiCardNames.Same(c, name));
                string def = stated is { Length: > 0 } && Listed(Name(stated)) is { } found ? found : cards[0];
                return (new[] { def }.Concat(cards.Where(c => c != def)).ToList(), def);
            }
        }

        private static string? OurSystem(JsonElement root)
            => root.TryGetProperty("defaults", out var d) && d.ValueKind == JsonValueKind.Object
               && d.TryGetProperty("ourSystem", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;

        /// <summary>
        /// <c>defaults.ourSystem</c> by its card name, also from a server that lists no <c>playsSystems</c>. Only a suggestion
        /// for "Add a robot": in a match such a server is not told a system it did not list.
        /// </summary>
        public static string? StatedDefault(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.ValueKind == JsonValueKind.Object && OurSystem(doc.RootElement) is { } s && !string.IsNullOrWhiteSpace(s) ? Name(s) : null;
            }
            catch (JsonException) { return null; }
        }

        /// <summary>A name as it is published: a generic name as it is, an old name as its card name, else itself.</summary>
        private static string Name(string name)
            => SeatApiCardNames.GenericSystems.Contains(name.Trim()) ? name.Trim().ToUpperInvariant() : SeatApiCardNames.CardOrSelf(name.Trim());

        private static List<string> Normalise(IEnumerable<string> names)
        {
            var cards = new List<string>();
            foreach (var n in names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(Name))
                if (!cards.Contains(n, StringComparer.OrdinalIgnoreCase)) cards.Add(n);
            return cards;
        }
    }
}
