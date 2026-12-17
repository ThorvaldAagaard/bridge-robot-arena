using System.Text.Json;

namespace SeatApi
{
    /// <summary>
    /// The files behind the Seat Robot API's optional <c>GET /cc</c> and <c>GET /carding</c> (the Seat Robot
    /// API, section 4): a system's convention card, BBA's <c>.bbsa</c> text, and its leads and signals, a
    /// <c>carding.json</c>. Brill.Service and Abra.TmSeatApi serve them from their output folder (<c>cc/</c>,
    /// <c>biddingSystem/Systems/</c>), and Brill.RobotProbe <c>--declared</c> compares what a robot serves with
    /// them.
    ///
    /// <para>Linked as source (no shared assembly), like SeatApiCardNames. Never throws for a name that is not
    /// there: the server answers 404.</para>
    /// </summary>
    public static class SeatApiCardFiles
    {
        /// <summary>
        /// <c>&lt;ccDir&gt;/&lt;system&gt;.bbsa</c>, the file name matched without regard to case; null when there is
        /// none. Only a plain card name is looked up (letters, digits, <c>-</c>, <c>_</c>, <c>+</c>, <c>.</c>, no
        /// path), so a request cannot reach outside the folder.
        /// </summary>
        public static string? CardPath(string? ccDir, string? system)
        {
            if (string.IsNullOrWhiteSpace(ccDir) || !IsPlainName(system) || !Directory.Exists(ccDir)) return null;
            string wanted = system!.Trim() + ".bbsa";
            return Directory.EnumerateFiles(ccDir, "*.bbsa")
                .FirstOrDefault(f => string.Equals(Path.GetFileName(f), wanted, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The <c>carding.json</c> under <paramref name="systemsDir"/> (one folder per system) for
        /// <paramref name="name"/>: the one whose <c>"cards"</c> lists it (a card name, as GET / <c>cardings</c>
        /// gives them), else whose <c>"robots"</c> or <c>"system"</c> is it, else the folder of that name. Null
        /// when none is.
        /// </summary>
        public static string? CardingPath(string? systemsDir, string? name)
        {
            if (string.IsNullOrWhiteSpace(systemsDir) || !IsPlainName(name) || !Directory.Exists(systemsDir)) return null;
            string n = name!.Trim();
            var files = Directory.EnumerateDirectories(systemsDir)
                .Select(d => Path.Combine(d, "carding.json"))
                .Where(File.Exists)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            string? byRobotOrSystem = null, byFolder = null;
            foreach (string file in files)
            {
                var (cards, robots, system) = Names(file);
                if (cards.Contains(n, StringComparer.OrdinalIgnoreCase)) return file;
                if (byRobotOrSystem == null && (robots.Contains(n, StringComparer.OrdinalIgnoreCase) || string.Equals(system, n, StringComparison.OrdinalIgnoreCase)))
                    byRobotOrSystem = file;
                if (byFolder == null && string.Equals(Path.GetFileName(Path.GetDirectoryName(file)), n, StringComparison.OrdinalIgnoreCase))
                    byFolder = file;
            }
            return byRobotOrSystem ?? byFolder;
        }

        /// <summary>One difference between what a robot serves and our copy. <c>null</c> on a side = it says nothing there.</summary>
        public sealed record Difference(string Key, string? Theirs, string? Ours)
        {
            /// <summary>Both say something, and not the same thing: the one that matters.</summary>
            public bool Conflicts => Theirs != null && Ours != null;
        }

        /// <summary>
        /// Two <c>.bbsa</c> cards, setting by setting (<c>Name = value</c>, split at the last <c>=</c>; BBA's
        /// <c>Not defined</c> placeholders left out). Every setting whose value differs or that only one card has.
        /// </summary>
        public static List<Difference> CompareCards(string theirs, string ours)
        {
            var t = CardSettings(theirs);
            var o = CardSettings(ours);
            return t.Keys.Union(o.Keys, StringComparer.OrdinalIgnoreCase)
                .Select(k => new Difference(k, t.GetValueOrDefault(k), o.GetValueOrDefault(k)))
                .Where(d => !string.Equals(d.Theirs, d.Ours, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static Dictionary<string, string> CardSettings(string text)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                int eq = line.LastIndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim();
                if (key != "Not defined") d[key] = line[(eq + 1)..].Trim();
            }
            return d;
        }

        /// <summary>
        /// Two carding.json documents, leaf by leaf, over what the cards are played by -- <c>leads</c>,
        /// <c>signals</c> and <c>reads</c>; <c>system</c>, <c>source</c>, <c>notes</c> and the like are prose
        /// about the file. A JSON <c>null</c> or a missing field is "says nothing" (the schema's "not known"),
        /// so it is a difference only against a side that does say. Paths as <c>leads.suit.fromAK</c>. Throws
        /// <see cref="JsonException"/> when <paramref name="theirs"/> is not JSON.
        /// </summary>
        public static List<Difference> CompareCarding(string theirs, string ours)
        {
            var t = new Dictionary<string, string>(StringComparer.Ordinal);
            var o = new Dictionary<string, string>(StringComparer.Ordinal);
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using (var doc = JsonDocument.Parse(theirs, options)) Leaves(doc.RootElement, t);
            using (var doc = JsonDocument.Parse(ours, options)) Leaves(doc.RootElement, o);
            return t.Keys.Union(o.Keys)
                .OrderBy(k => k, StringComparer.Ordinal)
                .Select(k => new Difference(k, t.GetValueOrDefault(k), o.GetValueOrDefault(k)))
                .Where(d => d.Theirs != d.Ours)
                .ToList();

            static void Leaves(JsonElement root, Dictionary<string, string> into)
            {
                if (root.ValueKind != JsonValueKind.Object) return;
                foreach (var section in new[] { "leads", "signals", "reads" })
                    if (root.TryGetProperty(section, out var e)) Walk(e, section, into);
            }
            static void Walk(JsonElement e, string path, Dictionary<string, string> into)
            {
                switch (e.ValueKind)
                {
                    case JsonValueKind.Object:
                        // "other": the schema's free-text remark (signals.other), prose rather than an agreement.
                        foreach (var p in e.EnumerateObject().Where(p => p.Name != "other")) Walk(p.Value, $"{path}.{p.Name}", into);
                        break;
                    case JsonValueKind.Null:
                    case JsonValueKind.Undefined:
                        break;   // says nothing
                    case JsonValueKind.String:
                        into[path] = e.GetString()!;
                        break;
                    default:      // numbers, true/false, arrays: compared as written
                        into[path] = e.GetRawText();
                        break;
                }
            }
        }

        private static bool IsPlainName(string? name) =>
            !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 64
            && name.Trim().All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '+' or '.')
            && !name.Contains("..", StringComparison.Ordinal);

        /// <summary>
        /// Every card's <c>"nearest"</c> chain in the <c>carding.json</c> files under <paramref
        /// name="systemsDir"/>: what a robot that cannot read the card is told instead, in order. Empty when the
        /// folder is not there. A file that does not parse is skipped.
        /// </summary>
        public static Dictionary<string, IReadOnlyList<string>> NearestChains(string? systemsDir)
        {
            var chains = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(systemsDir) || !Directory.Exists(systemsDir)) return chains;
            foreach (string file in Directory.EnumerateDirectories(systemsDir).Select(d => Path.Combine(d, "carding.json")).Where(File.Exists)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (!doc.RootElement.TryGetProperty("nearest", out var nearest) || nearest.ValueKind != JsonValueKind.Object) continue;
                    foreach (var card in nearest.EnumerateObject())
                        if (card.Value.ValueKind == JsonValueKind.Array)
                            chains[card.Name] = card.Value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
                }
                catch (Exception ex) when (ex is JsonException or IOException) { }
            }
            return chains;
        }

        private static (List<string> Cards, List<string> Robots, string? System) Names(string file)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var root = doc.RootElement;
                List<string> Strings(string key) => root.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
                    ? a.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
                    : new();
                string? system = root.TryGetProperty("system", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                return (Strings("cards"), Strings("robots"), system);
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                return (new(), new(), null);
            }
        }
    }
}
