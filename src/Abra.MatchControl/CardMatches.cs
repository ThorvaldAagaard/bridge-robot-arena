using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>
    /// What was answered when a robot could not read an opponent's card: <c>&lt;data&gt;/card-matches.json</c>, card -> reader -> the
    /// name the reader is told. "" = it is told nothing. Written by the page Card matches, by the question before a match, and when a
    /// request is accepted; read each time it is needed, so it may be edited by hand.
    /// <para>An answer belongs to the card, so a robot with a new card is asked about again. For a reader without an answer, what
    /// others are told about the card is only suggested (<see cref="AnsweredFor"/>): what fits one robot's list may not fit another's.</para>
    /// </summary>
    public sealed class CardMatches
    {
        /// <summary>How a page or a request writes "tell it nothing".</summary>
        public const string Nothing = "-";

        private readonly SortedDictionary<string, SortedDictionary<string, string>> _cards;

        private CardMatches(SortedDictionary<string, SortedDictionary<string, string>> cards) => _cards = cards;

        public static readonly CardMatches None = new(new());

        private static readonly object Gate = new();
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private static (string Path, DateTime Utc, long Length, CardMatches Read)? _last;

        public static string PathFor(string dataDir) => Path.Combine(dataDir, "card-matches.json");

        /// <summary>The answers, none when there is no file; an exception naming the file when it does not parse.</summary>
        public static CardMatches Load(string dataDir)
        {
            var file = new FileInfo(PathFor(dataDir));
            if (!file.Exists) return None;
            lock (Gate)
            {
                if (_last is { } last && last.Path == file.FullName && last.Utc == file.LastWriteTimeUtc && last.Length == file.Length) return last.Read;
                try
                {
                    var read = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string?>?>>(File.ReadAllText(file.FullName), Json) ?? new();
                    var cards = New<SortedDictionary<string, string>>();
                    foreach (var (card, readers) in read)
                        foreach (var (reader, told) in readers ?? new())
                            Of(cards, card)[reader] = told?.Trim() ?? "";
                    var matches = new CardMatches(cards);
                    _last = (file.FullName, file.LastWriteTimeUtc, file.Length, matches);
                    return matches;
                }
                catch (JsonException ex) { throw new InvalidOperationException($"{file.FullName}: {ex.Message}"); }
            }
        }

        /// <summary>Keeps an answer, or forgets it when <paramref name="told"/> is null. "" = tell the reader nothing.</summary>
        public static void Save(string dataDir, string reader, string card, string? told)
        {
            lock (Gate)
            {
                var cards = New<SortedDictionary<string, string>>();
                foreach (var (c, r, t) in Load(dataDir).All) Of(cards, c)[r] = t;
                if (told != null) Of(cards, card)[reader] = told;
                else if (cards.TryGetValue(Key(card), out var readers) && readers.Remove(reader) && readers.Count == 0) cards.Remove(Key(card));
                string path = PathFor(dataDir), tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(cards, Json));
                File.Move(tmp, path, overwrite: true);
                _last = null;
            }
        }

        public IEnumerable<(string Card, string Reader, string Told)> All => _cards.SelectMany(c => c.Value.Select(r => (c.Key, r.Key, r.Value)));

        /// <summary>What was answered for this reader; "" = tell it nothing; null = not answered.</summary>
        public string? Answer(string reader, string card)
            => _cards.TryGetValue(Key(card), out var readers) && readers.TryGetValue(reader, out var told) ? told : null;

        /// <summary>The names other readers are told for a card: a robot's card before a general system, then the most used.</summary>
        public IEnumerable<string> AnsweredFor(string card)
            => !_cards.TryGetValue(Key(card), out var readers) ? Array.Empty<string>()
                : readers.Values.Where(t => t.Length > 0).GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => SeatApiCardNames.GenericSystems.Contains(g.Key)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.Key);

        /// <summary>A card and its old names are one.</summary>
        private static string Key(string card) => SeatApiCardNames.CardOrSelf(card.Trim());
        private static SortedDictionary<string, T> New<T>() => new(StringComparer.OrdinalIgnoreCase);
        private static SortedDictionary<string, string> Of(SortedDictionary<string, SortedDictionary<string, string>> cards, string card)
            => cards.TryGetValue(Key(card), out var readers) ? readers : cards[Key(card)] = New<string>();
    }
}
