using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using SeatApi;

namespace Abra.SeatMatch
{
    /// <summary>
    /// <c>--home-engine-config</c> / <c>--away-engine-config</c>.
    ///
    /// <para> It travels as the service's <c>config=</c> parameter: a JSON merge patch over the service build's
    /// own C# defaults, which are fetched from <c>/play-config?format=defaults</c> rather than compiled in, so
    /// this tool needs no reference to the engine. Before board 1 the service is asked what it would run for
    /// that patch, and the match does not start unless that is exactly the file's config -- a setting the
    /// deployed service does not know, or a URL too long for its host, fails here instead of on the first
    /// card.</para>
    /// </summary>
    internal static class EngineConfigPatch
    {
        /// <summary>
        /// Settings that belong to the machine the engine runs on, not to "the settings": the service
        /// always uses its own, so they are neither sent nor compared. <c>Type</c> travels as
        /// <c>engine=</c>, which the service lets win over the patch.
        /// </summary>
        private static readonly string[] HostSettings =
        {
            "Type",
            "Brill.NnLeadModelDirectory",
            "NeuralNetwork.ModelDirectory",
            "SampleValidation.ModelDirectory",
            "BEN.UseLocalExecutable", "BEN.ExecutablePath", "BEN.LocalPort", "BEN.RemoteBaseUrl",
        };

        /// <summary>A loaded config: the pair's settings and where they came from, for the log.</summary>
        public sealed record Loaded(JsonObject Config, string Source, string? EngineType);

        /// <summary>
        /// Reads the config for <paramref name="pair"/> ("ns" or "ew") out of
        /// <paramref name="path"/>. Throws with a message for the user when the file holds none.
        /// </summary>
        public static Loaded Load(string path, string pair)
        {
            string text;
            string source = Path.GetFileName(path);
            if (string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(path);
                var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.Name, "engine-config.json", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"{source} carries no engine-config.json (a match report zip has one).");
                using var reader = new StreamReader(entry.Open());
                text = reader.ReadToEnd();
                source += "!" + entry.FullName;
            }
            else
                text = File.ReadAllText(path);

            var root = JsonMergePatch.ParseObject(text);
            JsonObject config = root;
            string pairKey = pair == "ew" ? "EwEngine" : "NsEngine";
            var pairNode = root.FirstOrDefault(p => string.Equals(p.Key, pairKey, StringComparison.OrdinalIgnoreCase)).Value;
            if (pairNode is JsonObject pairObject)
            {
                config = pairObject;
                source += $" ({pairKey})";
            }
            else if (root.Any(p => p.Key.EndsWith("Engine", StringComparison.OrdinalIgnoreCase) && p.Value is JsonObject))
                throw new InvalidDataException($"{source} has no {pairKey}.");

            string? type = null;
            var typeNode = config.FirstOrDefault(p => string.Equals(p.Key, "Type", StringComparison.OrdinalIgnoreCase)).Value;
            if (typeNode is JsonValue tv)
            {
                if (!tv.TryGetValue(out type))
                    throw new InvalidDataException($"{source}: the engine Type is written as a number; save the config again (it writes the name).");
            }
            return new Loaded(config, source, type?.ToLowerInvariant());
        }

        /// <summary>
        /// The team with <c>config=</c> added to its play parameters, after checking every server
        /// it plays on runs exactly the loaded settings. Prints what differs from the defaults.
        /// </summary>
        public static async Task<TeamSpec> ApplyAsync(TeamSpec team, Loaded loaded, string side, TextWriter log, CancellationToken cancellationToken)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };

            var defaults = JsonMergePatch.ParseObject(await GetAsync(http, team.BaseUrl, "/play-config?format=defaults", side, cancellationToken));
            // A setting the service does not have stops the match. It arises two ways -- a key a since-removed
            // setting left behind. The second is the common one (a replay once ran on a stale net9.0 build,
            // warned and played on), and either way the rematch is not the match.
            var config = (JsonObject)loaded.Config.DeepClone();
            var unknown = new List<string>();
            Prune(config, defaults, "", unknown);
            if (unknown.Count > 0)
                throw new InvalidOperationException($"--{side}-engine-config: {loaded.Source} names {unknown.Count} setting(s) "
                    + $"{team.BaseUrl} does not have, so it cannot play {side}'s cards as the match did. The service is most "
                    + "likely older than the program that saved the config -- rebuild or update it:\n      "
                    + string.Join("\n      ", unknown));

            var patch = JsonMergePatch.Diff(defaults, config) ?? new JsonObject();
            foreach (var path in HostSettings) Remove(patch, path);
            string patchText = patch.ToJsonString();

            var changes = JsonMergePatch.Differences(defaults, Merged(defaults, patch));
            log.WriteLine($"  {Capitalize(side)} plays its cards with {loaded.Source}: "
                + (changes.Count == 0 ? "the engine defaults." : $"{changes.Count} setting(s) differ from the defaults --"));
            foreach (var change in changes)
                log.WriteLine($"      {change}");

            string param = "config=" + Uri.EscapeDataString(patchText);
            foreach (var url in team.AllServers)
            {
                // The served config must be the file's: defaults + patch, apart from what the host owns.
                string served = await GetAsync(http, url!, $"/play-config?format=patch&engine={Uri.EscapeDataString(team.EngineName)}&{param}", side, cancellationToken);
                var drift = JsonMergePatch.Differences(Merged(defaults, patch), Merged(defaults, JsonMergePatch.ParseObject(served)))
                    .Where(d => !HostSettings.Any(h => d.StartsWith(h + ":", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (drift.Count > 0)
                    throw new InvalidOperationException($"{url} would not play {side}'s cards with {loaded.Source}:\n      "
                        + string.Join("\n      ", drift));
            }

            return team with { ExtraQueryParams = team.ExtraQueryParams.Append(param).ToList() };
        }

        private static async Task<string> GetAsync(HttpClient http, string baseUrl, string pathAndQuery, string side, CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            try
            {
                response = await http.GetAsync(baseUrl.TrimEnd('/') + pathAndQuery, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"--{side}-engine-config: {baseUrl} did not answer ({ex.Message}).", ex);
            }
            using (response)
            {
                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.IsSuccessStatusCode) return body;
                string why = (int)response.StatusCode switch
                {
                    404 when pathAndQuery.Contains("config=") => " -- the query may be too long for the server's host (IIS allows 4 KB by default)",
                    404 => " -- this service predates /play-config, so it cannot run a saved config",
                    414 => " -- the config is too long for a query string on this server",
                    _ => "",
                };
                throw new InvalidOperationException($"--{side}-engine-config: {baseUrl} answered {(int)response.StatusCode}{why}: {Trim(body)}");
            }
        }

        private static JsonObject Merged(JsonObject defaults, JsonObject patch)
        {
            var copy = (JsonObject)defaults.DeepClone();
            JsonMergePatch.Merge(copy, patch);
            return copy;
        }

        // Removes from `config` every key `known` lacks (case-insensitively), recording its path.
        private static void Prune(JsonObject config, JsonObject known, string path, List<string> removed)
        {
            foreach (var (key, value) in config.ToList())
            {
                string here = path.Length == 0 ? key : path + "." + key;
                string? match = known.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    config.Remove(key);
                    removed.Add(here);
                }
                else if (value is JsonObject vo && known[match] is JsonObject ko)
                    Prune(vo, ko, here, removed);
            }
        }

        private static void Remove(JsonObject root, string path)
        {
            var parts = path.Split('.');
            JsonObject? node = root;
            for (int i = 0; i < parts.Length - 1 && node != null; i++)
                node = node[parts[i]] as JsonObject;
            node?.Remove(parts[^1]);
            // An emptied section is dropped, so a config that only differed in host settings sends "{}".
            if (parts.Length > 1 && root[parts[0]] is JsonObject section && section.Count == 0)
                root.Remove(parts[0]);
        }

        private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

        private static string Trim(string body) => body.Length <= 300 ? body : body[..300] + " ...";
    }
}
