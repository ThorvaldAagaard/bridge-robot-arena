using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Abra.MatchControl
{
    /// <summary>
    /// Round r is SquareDeal's session r of one unlimited phase, boards 1..n, so every match of a round plays
    /// the same boards and every round its own -- or, <c>robot_teams.same_deals</c>, every round-robin round set
    /// 1 (<see cref="DealSet"/>).
    /// <list type="bullet">
    /// <item>A <b>secret</b> event (no <c>robot_teams.seed</c>): the key is made here on first use and kept only in
    ///   <c>&lt;data&gt;/tournaments/&lt;id&gt;/</c> as SquareDeal's <c>tournament.sqk</c> (line <c>1,0:&lt;key&gt;</c>),
    ///   beside a <c>tournament.sqd</c> carrying its SHA-256 (<c>KH</c>). It is never sent to the site, an engine, a
    ///   log or a PBN header. No delayed value yet: that, and publishing the two files, is .</item>
    /// <item>A <b>test</b> event: the organiser's seed, from the site; its files say so in their header.</item>
    /// </list>
    /// A round's file is dealt once and kept (<c>round-&lt;n&gt;.pbn</c>); the matches play it as a boards file.
    /// </summary>
    public sealed class TournamentDeals
    {
        private readonly MatchRunnerOptions _options;
        private readonly object _gate = new();

        public TournamentDeals(MatchRunnerOptions options) => _options = options;

        /// <summary>Whether an event's settings (tournaments.robot_teams) say BigDeal deals it.</summary>
        public static bool IsBigDeal(JsonObject? settings) => (string?)settings?["deals"] == "bigdeal";

        /// <summary>
        /// Whether every round-robin round plays the SAME boards (<c>robot_teams.same_deals</c>): the robot round robin's
        /// format, where a board compares across every opponent. Knockout stages still get boards of their own.
        /// </summary>
        public static bool SameDeals(JsonObject? settings) => (bool?)settings?["same_deals"] == true;

        /// <summary>
        /// The BigDeal set a round plays: its round number, or set 1 for every round-robin round of a
        /// <see cref="SameDeals"/> event (a knockout stage keeps its round number, so never set 1).
        /// </summary>
        public static int DealSet(JsonObject? settings, int round, string? stage) =>
            SameDeals(settings) && (string.IsNullOrEmpty(stage) || stage == "round_robin") ? 1 : round;

        /// <summary>
        /// Where an event's boards come from when Match Control does not deal them (<c>robot_teams.deals_from</c>,
        /// a name such as "2026 Soloway"), or null for a dealt event. Its <c>round-&lt;n&gt;.pbn</c> files are put in
        /// the event's folder before each round starts.
        /// </summary>
        public static string? DealsFrom(JsonObject? settings) =>
            (string?)settings?["deals_from"] is { Length: > 0 } s ? s.Trim() : null;

        /// <summary>The organiser's known seed (a test event), or null for a secret key.</summary>
        public static string? KnownSeed(JsonObject? settings) =>
            (string?)settings?["seed"] is { Length: > 0 } s && BigDeal.CheckSeed(s) == null ? s : null;

        private string Folder(string tournamentId)
        {
            if (!Guid.TryParse(tournamentId, out _)) throw new ArgumentException($"Not a tournament id: {tournamentId}");
            return Path.Combine(_options.DataDir, "tournaments", tournamentId);
        }

        /// <summary>
        /// The key of a secret event: read from its .sqk, or made and written (with the .sqd) the first time.
        /// SquareDeal's own formats, so the files can be published as they are: the key line with CRLF, and KH =
        /// SHA-256 of the whole key file.
        /// </summary>
        private string SecretKey(string tournamentId, string name)
        {
            lock (_gate)
            {
                string dir = Folder(tournamentId), sqk = Path.Combine(dir, "tournament.sqk");
                if (File.Exists(sqk))
                {
                    foreach (var line in File.ReadAllLines(sqk))
                        if (line.StartsWith("1,0:", StringComparison.Ordinal)) return line[4..].Trim();
                    throw new InvalidOperationException($"{sqk} holds no key for phase 1.");
                }
                Directory.CreateDirectory(dir);
                string key = BigDeal.NewKey();
                byte[] keys = Encoding.ASCII.GetBytes($"1,0:{key}\r\n");
                string kh = Convert.ToHexString(SHA256.HashData(keys)).ToLowerInvariant();
                string sqd = "# Description file of tournament for program squaredeal 2.1\r\n#\r\n"
                    + $"TN {name.Replace('\r', ' ').Replace('\n', ' ')}\r\n"
                    + "# Description of phases of tournament\r\n"
                    + "# Per phase a line with SN nessions:nboards:filename:description\r\n"
                    + "SN 0:?:round#:Round #\r\n"
                    + $"KH {kh}\r\n";
                File.WriteAllBytes(sqk + ".tmp", keys);
                File.Move(sqk + ".tmp", sqk);
                File.WriteAllText(Path.Combine(dir, "tournament.sqd"), sqd);
                return key;
            }
        }

        /// <summary>
        /// Round <paramref name="round"/>'s boards: dealt the first time (into the event's folder), read back after.
        /// A <see cref="SameDeals"/> event's round-robin rounds all read set 1 (<c>round-1.pbn</c>).
        /// Returns the file's path relative to the data folder (a <see cref="MatchJob.BoardsFile"/>) and its text.
        /// </summary>
        public async Task<(string BoardsFile, string Pbn)> RoundAsync(string tournamentId, string name, JsonObject? settings,
            int round, string? stage, int boards, CancellationToken ct)
        {
            if (round < 1 || boards < 1) throw new InvalidOperationException($"round {round} with {boards} boards cannot be dealt.");
            round = DealSet(settings, round, stage);
            string dir = Folder(tournamentId), file = Path.Combine(dir, $"round-{round}.pbn");
            string relative = Path.GetRelativePath(_options.DataDir, file);
            if (File.Exists(file))
            {
                string kept = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
                return (relative, kept);
            }
            // An event that plays boards from elsewhere (robot_teams.deals_from, e.g. "2026 Soloway") is never dealt
            // here: its round files are put in its folder by hand, and a missing one waits rather than playing
            // boards nobody chose.
            if (DealsFrom(settings) is { } from)
                throw new MissingRoundFileException($"round-{round}.pbn is not in {dir}: this event plays boards from {from}, which Match Control does not deal.");
            string? seed = KnownSeed(settings);
            string key = seed ?? SecretKey(tournamentId, name);
            string work = Path.Combine(_options.DataDir, "tmp");
            Directory.CreateDirectory(work);
            Directory.CreateDirectory(dir);
            string pbn = await BigDeal.DealAsync(_options.BigDeal, work, key, boards, session: round, ct: ct, header: seed != null)
                .ConfigureAwait(false);
            await File.WriteAllTextAsync(file + ".tmp", pbn, ct).ConfigureAwait(false);
            File.Move(file + ".tmp", file, overwrite: true);
            return (relative, pbn);
        }
    }

    /// <summary>A round of a <see cref="TournamentDeals.DealsFrom"/> event whose boards file has not been put in place yet.</summary>
    public sealed class MissingRoundFileException(string message) : IOException(message);
}
