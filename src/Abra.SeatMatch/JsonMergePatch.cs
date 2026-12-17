using System.Text.Json;
using System.Text.Json.Nodes;

namespace Abra.SeatMatch
{
    /// <summary>
    /// RFC 7386 JSON merge patch on plain <see cref="JsonNode"/>s: objects merge key by key, anything
    /// else (values, arrays) replaces, <c>null</c> sets null.
    ///
    /// <para>The type-free half of <c>PlayEngineConfigJson</c>, linked as source so a tool that must not
    /// reference Brill.PlayEngine -- Abra.SeatMatch, which carries no native code -- can still turn a saved
    /// engine config into the exact patch the service runs.</para>
    /// </summary>
    public static class JsonMergePatch
    {
        /// <summary>The members of <paramref name="to"/> that differ from <paramref name="from"/>; null when none do.</summary>
        public static JsonObject? Diff(JsonObject from, JsonObject to)
        {
            JsonObject? result = null;
            foreach (var (key, toValue) in to)
            {
                JsonNode? fromValue = Find(from, key) is { } k ? from[k] : null;
                JsonNode? change;
                if (fromValue is JsonObject fo && toValue is JsonObject tobj)
                {
                    change = Diff(fo, tobj);
                    if (change == null) continue;
                }
                else
                {
                    if (JsonNode.DeepEquals(fromValue, toValue)) continue;
                    change = toValue?.DeepClone();
                }
                result ??= new JsonObject();
                result[key] = change;
            }
            return result;
        }

        /// <summary>
        /// Applies <paramref name="patch"/> to <paramref name="target"/> in place. Keys match
        /// case-insensitively, as the serializer reads them. A key the target does not have is an
        /// error: a misspelled setting would otherwise run the default while the caller believes it
        /// changed it.
        /// </summary>
        /// <exception cref="JsonException">The patch names a setting the target does not have.</exception>
        public static void Merge(JsonObject target, JsonObject patch, string path = "")
        {
            foreach (var (key, value) in patch.ToList())
            {
                string here = path.Length == 0 ? key : path + "." + key;
                string existing = Find(target, key) ?? throw new JsonException($"Unknown play-engine setting '{here}'.");
                if (value is JsonObject vo && target[existing] is JsonObject to)
                    Merge(to, vo, here);
                else
                    target[existing] = value?.DeepClone();
            }
        }

        /// <summary>Every leaf on which the two differ, as "Path.To.Setting: a -> b".</summary>
        public static IReadOnlyList<string> Differences(JsonNode? a, JsonNode? b)
        {
            var list = new List<string>();
            Walk(a, b, "", list);
            return list;
        }

        /// <summary>A JSON object from text, comments and trailing commas allowed.</summary>
        /// <exception cref="JsonException">The text is not a JSON object.</exception>
        public static JsonObject ParseObject(string json)
            => JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject ?? throw new JsonException("A play-engine config must be a JSON object.");

        private static string? Find(JsonObject obj, string key)
            => obj.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

        private static void Walk(JsonNode? a, JsonNode? b, string path, List<string> sink)
        {
            if (a is JsonObject ao && b is JsonObject bo)
            {
                foreach (var key in ao.Select(p => p.Key).Union(bo.Select(p => p.Key)))
                {
                    ao.TryGetPropertyValue(key, out var av);
                    bo.TryGetPropertyValue(key, out var bv);
                    Walk(av, bv, path.Length == 0 ? key : path + "." + key, sink);
                }
                return;
            }
            if (!JsonNode.DeepEquals(a, b))
                sink.Add($"{path}: {a?.ToJsonString() ?? "null"} -> {b?.ToJsonString() ?? "null"}");
        }
    }
}
