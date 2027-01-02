using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>
    /// What the Engines page has changed in the engine list, kept in <c>&lt;data&gt;/engines.edits.json</c> beside
    /// engines.json and applied on every read (<see cref="EngineCatalog.Load"/>), so engines.json itself, a
    /// hand-written file with comments, is never rewritten. Survives a redeploy: the data folder is the host's.
    /// <list type="bullet">
    /// <item><see cref="Added"/>: robots added with <b>Add a robot</b>. Deleting one takes it out again.</item>
    /// <item><see cref="Removed"/>: engines taken off the list (a test entry such as BEN-Hostineu), with
    /// <b>Delete</b>; <b>Restore</b> brings one back. A match with it queued or playing refuses the delete.</item>
    /// <item><see cref="Hours"/>: opening hours set on the page, replacing the line's <c>"hours"</c>
    /// (<see cref="EngineHours"/> syntax; "" = always open). <b>Reset</b> goes back to engines.json's.</item>
    /// <item><see cref="MatchesAtOnce"/>: how many matches may use the robot at once, replacing the line's
    /// <c>"maxMatches"</c>; 0 = any number.</item>
    /// <item><see cref="Owners"/>: who runs the robot and where to mail them, replacing the line's <c>"owner"</c> and
    /// <c>"ownerEmail"</c>; no address = nobody is mailed.</item>
    /// <item><see cref="Cards"/>: what it plays, what its opponents are told, and extra parameters, replacing the line's.</item>
    /// </list>
    /// </summary>
    public sealed class EngineEdits
    {
        public List<AddedRobot> Added { get; set; } = new();
        public List<string> Removed { get; set; } = new();
        public Dictionary<string, string> Hours { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> MatchesAtOnce { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, RobotOwner> Owners { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, RobotCards> Cards { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        private static readonly object Gate = new();
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

        public static string PathFor(string dataDir) => Path.Combine(dataDir, "engines.edits.json");

        /// <summary>The edits, or none when the file is missing; an exception naming the file when it does not parse.</summary>
        public static EngineEdits Load(string dataDir)
        {
            string path = PathFor(dataDir);
            if (!File.Exists(path)) return new EngineEdits();
            try
            {
                var e = JsonSerializer.Deserialize<EngineEdits>(File.ReadAllText(path), Json) ?? new EngineEdits();
                e.Hours = new Dictionary<string, string>(e.Hours ?? new(), StringComparer.OrdinalIgnoreCase);
                e.MatchesAtOnce = new Dictionary<string, int>(e.MatchesAtOnce ?? new(), StringComparer.OrdinalIgnoreCase);
                e.Owners = new Dictionary<string, RobotOwner>(e.Owners ?? new(), StringComparer.OrdinalIgnoreCase);
                e.Cards = new Dictionary<string, RobotCards>(e.Cards ?? new(), StringComparer.OrdinalIgnoreCase);
                e.Removed ??= new();
                e.Added ??= new();
                return e;
            }
            catch (JsonException ex) { throw new InvalidOperationException($"{path}: {ex.Message}"); }
        }

        /// <summary>Read, change and write the file as one step (two clicks at once must not lose one).</summary>
        public static EngineEdits Update(string dataDir, Action<EngineEdits> change)
        {
            lock (Gate)
            {
                var edits = Load(dataDir);
                change(edits);
                string path = PathFor(dataDir), tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(edits, Json));
                File.Move(tmp, path, overwrite: true);
                return edits;
            }
        }

        /// <summary>Takes an added robot out, with what was set for it: one added again under its name starts afresh.</summary>
        public void RemoveAdded(string name)
        {
            Added.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            Hours.Remove(name);
            MatchesAtOnce.Remove(name);
            Owners.Remove(name);
            Cards.Remove(name);
        }

        public bool IsAdded(string name) => Added.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public bool IsRemoved(string name) => Removed.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Who runs a robot: a name, and one or more addresses separated by commas. Either may be empty.</summary>
    public sealed record RobotOwner(string Name, string Email)
    {
        public const int MaxAddresses = 5;

        /// <summary>
        /// As it is typed: <c>Anna &lt;anna@example.org&gt;</c>, only addresses, or only a name. Throws with what to write when an
        /// address is not one.
        /// </summary>
        public static RobotOwner Parse(string typed)
        {
            string text = typed.Trim(), name = "", addresses = text;
            int open = text.IndexOf('<');
            if (open >= 0 && text.EndsWith('>')) (name, addresses) = (text[..open].Trim().Trim('"').Trim(), text[(open + 1)..^1]);
            else if (!text.Contains('@')) (name, addresses) = (text, "");
            if (name.Length > 60 || name.Any(c => char.IsControl(c) || c is '<' or '>' or '"' or '\\'))
                throw new ArgumentException("Give the owner a name of at most 60 characters, without quotes or < >.");
            var all = addresses.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (all.FirstOrDefault(a => a.Length > 120 || !RequestMailer.IsEmail(a)) is { } wrong)
                throw new ArgumentException($"\"{wrong}\" is not an e-mail address. Write for example: Anna <anna@example.org>");
            if (all.Length > MaxAddresses) throw new ArgumentException($"At most {MaxAddresses} addresses.");
            return new(name, string.Join(", ", all));
        }

        /// <summary>As <see cref="Parse"/> reads it.</summary>
        public override string ToString() => Email.Length == 0 ? Name : Name.Length == 0 ? Email : $"{Name} <{Email}>";
    }

    /// <summary>The cards set for a robot on the page Robots (<see cref="EngineDef.Plays"/>, <see cref="EngineDef.ToldAs"/>, <see cref="EngineDef.Params"/>).</summary>
    public sealed record RobotCards(string? Plays = null, string? ToldAs = null, Dictionary<string, string>? Params = null)
    {
        /// <summary>As typed: <c>name=value</c>, several with spaces or &amp; between. Throws with what to write when it is something else.</summary>
        public static Dictionary<string, string> ReadParams(string typed)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in typed.Split(new[] { ' ', '&', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0 || part.Length > 200 || !part[..eq].All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '{' or '}'))
                    throw new ArgumentException($"\"{part}\" is not a parameter. Write for example: samples=20");
                result[part[..eq]] = part[(eq + 1)..];
            }
            return result;
        }
    }

    /// <summary>A robot added on the Engines page: any Seat Robot API server. <paramref name="Says"/>: what it calls itself in GET /.</summary>
    public sealed record AddedRobot(string Name, string System, string Url, string? ClosedUrl = null, string? TokenEnv = null, string? BackupUrl = null, string? Says = null)
    {
        public EngineDef ToEngine()
            => new() { Name = Name, Kind = "seatapi", System = System, Url = Url, ClosedUrl = ClosedUrl, TokenEnv = TokenEnv, BackupUrl = BackupUrl };
    }
}
