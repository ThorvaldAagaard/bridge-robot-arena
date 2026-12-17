using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SeatApi
{
    /// <summary>
    /// WHICH engine answered behind a Seat Robot API URL -- the server's own account of itself plus
    /// the model each answer named -- so a match record says what it was played against.
    ///
    /// <para><b>Why the URL is not enough.</b> One URL can serve several engines and change its default between
    /// two matches: <c>https://bridge.localgeek.jp/apis/brill</c> serves PidginV1, BRL, PidginV2 and PidginV3.1,
    /// picked by <c>?model=</c>, and with no parameter it answers with whatever the operator made the default
    /// that week. A Brill-vs-Pidgin match replayed two days later changed 107 of 120 boards, every one at a
    /// Pidgin call, and neither record could say which model had played either time. A server that names its
    /// model on each answer (<c>"model": "PidginV3.1"</c> -- an optional field of the response, the Seat Robot
    /// API) settles it, and that is what is counted here.</para>
    ///
    /// <para>Written by the process that TALKS to the server: Abra.SeatMatch (into its PBN header and console)
    /// and Brill.TmSeatBridge.</para>
    /// </summary>
    public sealed class SeatRobotIdentity
    {
        /// <summary>What the robot was called (<c>--name</c>).</summary>
        public string Name { get; set; } = "";

        /// <summary>The URL as configured, query included (it may choose the model). Never a token.</summary>
        public string Url { get; set; } = "";

        /// <summary>The team name the robot was seated under, for a bridge; null for SeatMatch.</summary>
        public string? Team { get; set; }

        /// <summary>The seats it took, as text ("Open North, Open South, ..."), for a bridge.</summary>
        public string? Seats { get; set; }

        /// <summary>The server's <c>default_model</c>, read from its root when the run started, or null.</summary>
        public string? DefaultModel { get; set; }

        /// <summary>The server root's answer verbatim (truncated), or null when it gave none we could read.</summary>
        public string? ServerInfo { get; set; }

        /// <summary>Every model name the answers carried, with how many answers named it.</summary>
        public Dictionary<string, int> ModelsAnswered { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The server that played the cards when it was not the bidding one (a bridge's <c>--play-robot</c>,
        /// the launcher's "Mixed" robot): its name and URL, and the models its card answers named. Null otherwise.
        /// </summary>
        public string? PlayName { get; set; }

        public string? PlayUrl { get; set; }

        public Dictionary<string, int>? PlayModelsAnswered { get; set; }

        /// <summary>The build of the process that wrote this record.</summary>
        public string? Client { get; set; }

        public string Machine { get; set; } = "";

        public int ProcessId { get; set; }

        /// <summary>When the writing process started talking to the server (UTC, ISO-8601).</summary>
        public string StartedUtc { get; set; } = "";

        /// <summary>When this record was last written (UTC, ISO-8601).</summary>
        public string UpdatedUtc { get; set; } = "";

        /// <summary>
        /// One line: the URL, the model the URL ASKED for (a <c>model=</c> / <c>model_id=</c>
        /// parameter), the models that actually answered, and the server's default. The answered
        /// models come first because they are the only part that is evidence rather than configuration.
        /// </summary>
        public string Describe()
        {
            var parts = new List<string> { $"{(Name.Length > 0 ? Name : "robot")} at {Url}" };
            if (RequestedModel(Url) is { } requested) parts.Add($"asked for model {requested}");
            parts.Add(ModelsAnswered.Count > 0
                ? $"answered as {SeatRobotModels.Describe(ModelsAnswered)}"
                : "no answer named its model");
            if (!string.IsNullOrWhiteSpace(DefaultModel)) parts.Add($"server default {DefaultModel}");
            if (!string.IsNullOrWhiteSpace(PlayUrl))
                parts.Add($"cards played by {(string.IsNullOrWhiteSpace(PlayName) ? "robot" : PlayName)} at {PlayUrl}"
                    + (PlayModelsAnswered is { Count: > 0 } played ? $", answered as {SeatRobotModels.Describe(played)}" : ""));
            return string.Join("; ", parts);
        }

        /// <summary>The model a URL's query asks for (<c>model=</c> or <c>model_id=</c>), or null.</summary>
        public static string? RequestedModel(string url)
        {
            int q = url.IndexOf('?');
            if (q < 0) return null;
            foreach (var pair in url[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                string key = pair[..eq];
                if (key.Equals("model", StringComparison.OrdinalIgnoreCase) || key.Equals("model_id", StringComparison.OrdinalIgnoreCase))
                    return Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
            return null;
        }
    }

    /// <summary>
    /// The models the Seat Robot API servers of THIS process have answered as, per configured URL.
    /// Process-wide because the robots are built deep inside the table (one per room, per seat) and
    /// the record is written by whoever owns the run; <c>SeatApiRobot</c> reports every answer here.
    /// </summary>
    public static class SeatRobotModels
    {
        private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, int>> Seen =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The registry key of a configured URL: trimmed, no trailing slash, query kept (it may pick the model).</summary>
        public static string Key(string url)
        {
            string trimmed = url.Trim();
            int q = trimmed.IndexOf('?');
            return q < 0 ? trimmed.TrimEnd('/') : trimmed[..q].TrimEnd('/') + trimmed[q..];
        }

        /// <summary>Counts the <c>model</c> an answer names, if it names one. Never throws.</summary>
        public static void Observe(string key, JsonElement answer)
        {
            if (answer.ValueKind != JsonValueKind.Object
                || !answer.TryGetProperty("model", out var model)
                || model.ValueKind != JsonValueKind.String
                || model.GetString() is not { Length: > 0 } name)
                return;
            Seen.GetOrAdd(key, _ => new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase))
                .AddOrUpdate(name, 1, (_, n) => n + 1);
        }

        /// <summary>The models <paramref name="url"/> has answered as so far (a copy; empty when none).</summary>
        public static Dictionary<string, int> AnsweredBy(string url)
            => Seen.TryGetValue(Key(url), out var models)
                ? new Dictionary<string, int>(models, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>"PidginV3.1 (2,345)" -- most-answered first; more than one is itself the finding.</summary>
        public static string Describe(IReadOnlyDictionary<string, int> models)
            => string.Join(", ", models.OrderByDescending(m => m.Value).ThenBy(m => m.Key, StringComparer.Ordinal)
                .Select(m => $"{m.Key} ({m.Value:N0} answer{(m.Value == 1 ? "" : "s")})"));

        /// <summary>
        /// Reads a server root's self-description: its <c>default_model</c> and the body (truncated),
        /// or nulls when the root answers nothing JSON. The root is not part of the Seat Robot API, so
        /// any failure is an absence, never an error.
        /// </summary>
        public static (string? DefaultModel, string? ServerInfo, string? Build) ParseServerRoot(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return (null, null, null);
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, null, null);
                string? model = doc.RootElement.TryGetProperty("default_model", out var m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString()
                    : null;
                string info = body.Trim();
                return (model, info.Length > MaxServerInfo ? info[..MaxServerInfo] + "..." : info, DescribeBuild(doc.RootElement));
            }
            catch (JsonException)
            {
                return (null, null, null);
            }
        }

        /// <summary>
        /// The build a server root names (the Seat Robot API, "Please say which build is answering"):
        /// <c>engine</c>, <c>version</c> and <c>build</c>, free-form, as one line -- "Brill 1.4.2+ab12cd3
        /// (2026-11-23 09:12 UTC)". Null when it names none of them.
        /// </summary>
        public static string? DescribeBuild(JsonElement root)
        {
            static string? Text(JsonElement root, string name)
                => root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number
                    && v.ToString().Trim() is { Length: > 0 } s ? s : null;
            string? engine = Text(root, "engine"), version = Text(root, "version"), build = Text(root, "build");
            if (version == null && build == null) return null;
            var line = string.Join(" ", new[] { engine, version }.Where(s => s != null));
            if (build != null && build != version) line = line.Length == 0 ? build : $"{line} ({build})";
            return line;
        }

        private const int MaxServerInfo = 1000;
    }

    /// <summary>
    /// One file per RUN, not per team, so a later match against the same team cannot overwrite the record of an
    /// earlier one before its report is built; Only a bridge on the SAME machine is found -- a robot seated from
    /// elsewhere leaves the report saying so.
    /// </summary>
    public static class SeatBridgeIdentityFiles
    {
        public static string Folder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Brill", "SeatBridge");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };

        public static string Serialize(SeatRobotIdentity identity) => JsonSerializer.Serialize(identity, JsonOptions);

        public static SeatRobotIdentity? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonSerializer.Deserialize<SeatRobotIdentity>(json, JsonOptions); }
            catch (JsonException) { return null; }
        }

        /// <summary>The file one bridge run writes.</summary>
        public static string PathFor(SeatRobotIdentity identity)
        {
            var invalid = Path.GetInvalidFileNameChars();
            string team = new string((identity.Team ?? identity.Name).Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray());
            string started = DateTimeOffset.TryParse(identity.StartedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
                ? at.UtcDateTime.ToString("yyyyMMdd_HHmmss")
                : "unknown";
            return Path.Combine(Folder, $"{team}_{started}_{identity.ProcessId}.json");
        }

        /// <summary>
        /// Writes the record, stamping <see cref="SeatRobotIdentity.UpdatedUtc"/>. Best-effort: a bridge
        /// must never stop playing because its identity could not be written. Returns the error, or null.
        /// </summary>
        public static string? Write(SeatRobotIdentity identity)
        {
            try
            {
                identity.UpdatedUtc = DateTime.UtcNow.ToString("o");
                Directory.CreateDirectory(Folder);
                string path = PathFor(identity);
                string temp = path + ".tmp";
                File.WriteAllText(temp, Serialize(identity));
                File.Move(temp, path, overwrite: true);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ex.Message;
            }
        }

        /// <summary>
        /// The bridge runs on this machine that played as <paramref name="team"/> while the match ran:
        /// started no later than <paramref name="untilUtc"/> and still writing at or after
        /// <paramref name="fromUtc"/>. Several are possible (a bridge restarted mid-match); oldest first.
        /// </summary>
        public static List<SeatRobotIdentity> ForMatch(string team, DateTime fromUtc, DateTime untilUtc)
        {
            var found = new List<SeatRobotIdentity>();
            try
            {
                if (string.IsNullOrWhiteSpace(team) || !Directory.Exists(Folder)) return found;
                foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
                {
                    SeatRobotIdentity? identity;
                    try { identity = Parse(File.ReadAllText(file)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                    if (identity == null || !string.Equals(identity.Team, team, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!TryUtc(identity.StartedUtc, out var started) || !TryUtc(identity.UpdatedUtc, out var updated)) continue;
                    if (started <= untilUtc && updated >= fromUtc) found.Add(identity);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable folder is an absence: the report says nothing was found.
            }
            return found.OrderBy(i => i.StartedUtc, StringComparer.Ordinal).ToList();
        }

        private static bool TryUtc(string? iso, out DateTime utc)
        {
            bool ok = DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var at);
            utc = ok ? at.UtcDateTime : default;
            return ok;
        }
    }
}
