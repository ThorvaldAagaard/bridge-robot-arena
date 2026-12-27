using System.Globalization;
using System.Text.RegularExpressions;

namespace Abra.Pbn
{
    /// <summary>
    /// Scores one table against a FIELD: a PBN that holds many tables' results of the same boards, one
    /// record per (board, entrant), the entrant named in one seat's tag (usually <c>[South]</c>) and the
    /// other three seats played by the same robots at every table. A table played later on those boards
    /// is scored as one more entrant: cross-IMP or cross-matchpoints against everyone who played every board.
    ///
    /// <para>The rules, as an online daily event scores its field:</para>
    /// <list type="number">
    /// <item>Only entrants who played EVERY board are scored, and they are the whole comparison pool: an
    /// entrant who stopped after five boards is not compared on boards 1-5 either.</item>
    /// <item>A cross-IMP board figure is the MEAN of the comparisons with the other tables, not their sum,
    /// so a field of three and a field of thirty are on the same scale. The event ranks on the total.</item>
    /// <item>A matchpoint board figure is 2 for each table beaten and 1 for each tie, as a percentage of
    /// the top. The event ranks on the mean percentage.</item>
    /// <item>Rounding is half up (towards +infinity): 2 decimals for a board, 1 for a mean percentage.</item>
    /// </list>
    ///
    /// <para>Every score here is the ENTRANT'S side's: North-South's score when the entrant sits North or South,
    /// East-West's when it sits East or West.</para>
    /// </summary>
    public static class FieldScoring
    {
        public const string Imp = "imp";
        public const string Mp = "mp";

        /// <summary>
        /// One entrant's result on one board of the field: <see cref="Score"/> from the entrant's side (null when it cannot be
        /// scored), and the contract as the record gives it ("4S", "3NTX", "Pass"), its declarer and the tricks taken.
        /// </summary>
        public sealed record FieldRecord(string Board, string DealKey, string Entrant, int? Score,
                                         string? Contract = null, string? Declarer = null, int? Tricks = null);

        /// <summary>A field PBN as read.</summary>
        public sealed class Field
        {
            /// <summary><see cref="Imp"/> or <see cref="Mp"/>, from <c>[Scoring]</c>; IMP when it does not say.</summary>
            public required string Method { get; init; }
            /// <summary>False when no record had a <c>[Scoring]</c> tag that names IMP or MP, so <see cref="Method"/> is a guess.</summary>
            public required bool MethodStated { get; init; }
            /// <summary>The first <c>[PlayMode]</c> (full, declare_only, defend_only), lower case; null when the file has none.</summary>
            public string? PlayMode { get; init; }
            /// <summary>The first <c>[BiddingSystem]</c>; null when the file has none.</summary>
            public string? BiddingSystem { get; init; }
            /// <summary>The first <c>[Event]</c>; null when the file has none.</summary>
            public string? Event { get; init; }
            public required PbnPlayer EntrantSeat { get; init; }
            public required IReadOnlyList<FieldRecord> Records { get; init; }
            /// <summary>The boards, keyed on their deal (<see cref="DealKey"/>), in the order the file first has them.</summary>
            public required IReadOnlyList<string> Boards { get; init; }
            /// <summary>Each board's <c>[Board]</c> as the file first gives it, by deal key.</summary>
            public required IReadOnlyDictionary<string, string> BoardLabels { get; init; }
            public required IReadOnlyList<string> Entrants { get; init; }
            /// <summary>The entrants with a result on every board: the comparison pool.</summary>
            public required IReadOnlyList<string> Complete { get; init; }

            /// <summary>Played in full (no preset auction, no preset contract): the only kind a table can be scored against today.</summary>
            public bool FullPlay => PlayMode is null or "full";

            internal Dictionary<(string Deal, string Entrant), int?> Scores { get; init; } = new();

            /// <summary>The entrant's score on a board; null when it has none (did not play it, or the record cannot be scored).</summary>
            public int? ScoreOf(string dealKey, string entrant) => Scores.TryGetValue((dealKey, entrant), out int? s) ? s : null;

            /// <summary>The complete entrants' scores on a board.</summary>
            public IReadOnlyList<int> PoolScores(string dealKey) =>
                Complete.Select(e => ScoreOf(dealKey, e)).Where(s => s.HasValue).Select(s => s!.Value).ToList();
        }

        /// <summary>
        /// The key a board is known by: its deal, written from North. A field joined from several days may repeat a
        /// [Board] number for different deals; the deal never repeats. Written from North because one board's records
        /// may give its deal from different seats -- "E:K5432..." in one, "N:AJ6..." in the next (a daily's field file,
        /// 2026-12-24) -- and the two are the same deal.
        /// </summary>
        public static string DealKey(PbnDeal deal) => (deal with { FirstHandPlayer = PbnPlayer.N }).ToPbnDealString();

        /// <summary><see cref="DealKey(PbnDeal)"/> of a PBN deal string; the string itself when it is no deal.</summary>
        public static string DealKey(string dealString) =>
            new SimplePbnParser().ParseDealString(dealString) is { Hands.Count: 4 } deal ? DealKey(deal) : dealString;

        /// <summary>
        /// Reads a field PBN. The entrant of a record is the name in <paramref name="entrantSeat"/>'s tag; a record
        /// without a deal or without that name is skipped. A record whose result cannot be scored is kept as an
        /// absence -- it is what makes that entrant incomplete -- never as a zero.
        /// </summary>
        public static Field Read(string pbnText, PbnPlayer entrantSeat = PbnPlayer.S)
        {
            var games = new SimplePbnParser().ParseBoardsFromFileContents(pbnText);
            string seatTag = entrantSeat switch { PbnPlayer.N => "North", PbnPlayer.E => "East", PbnPlayer.W => "West", _ => "South" };
            bool entrantNs = entrantSeat.IsNorthSouth();

            var records = new List<FieldRecord>();
            var scores = new Dictionary<(string, string), int?>();
            var boards = new List<string>();
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            string? method = null, playMode = null, system = null, eventName = null;
            foreach (var g in games)
            {
                method ??= g.GetTagValue("Scoring")?.Trim().ToUpperInvariant() switch
                {
                    "IMP" or "IMPS" or "CROSS-IMP" or "CROSSIMP" or "BUTLER" => Imp,
                    "MP" or "MPS" or "MATCHPOINTS" => Mp,
                    _ => null,
                };
                playMode ??= Blank(g.GetTagValue("PlayMode"))?.ToLowerInvariant();
                system ??= Blank(g.GetTagValue("BiddingSystem"));
                eventName ??= Blank(g.GetTagValue("Event"));
                if (g.Deal == null) continue;
                string? entrant = Blank(g.GetTagValue(seatTag));
                if (entrant == null) continue;
                string key = DealKey(g.Deal);
                if (!labels.ContainsKey(key))
                {
                    boards.Add(key);
                    labels[key] = Blank(g.Board) ?? (boards.Count).ToString(CultureInfo.InvariantCulture);
                }
                // An entrant twice on one board (a file joined twice): the first record counts.
                if (scores.ContainsKey((key, entrant))) continue;
                int? ns = NsScore(g);
                int? score = ns.HasValue ? (entrantNs ? ns : -ns) : null;
                scores[(key, entrant)] = score;
                records.Add(new FieldRecord(labels[key], key, entrant, score, Blank(g.Contract), Blank(g.Declarer),
                    int.TryParse((g.Result ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int tricks) ? tricks : null));
            }

            var entrants = records.Select(r => r.Entrant).Distinct(StringComparer.Ordinal).ToList();
            var complete = entrants.Where(e => boards.All(b => scores.TryGetValue((b, e), out int? s) && s.HasValue)).ToList();
            return new Field
            {
                Method = method ?? Imp,
                MethodStated = method != null,
                PlayMode = playMode,
                BiddingSystem = system,
                Event = eventName,
                EntrantSeat = entrantSeat,
                Records = records,
                Boards = boards,
                BoardLabels = labels,
                Entrants = entrants,
                Complete = complete,
                Scores = scores,
            };
        }

        private static readonly Regex ContractPattern = new(@"^([1-7])(NT|N|S|H|D|C)(X{0,2})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// A record's result as North-South's score, from <c>[Contract]</c>, <c>[Declarer]</c>, <c>[Result]</c> and
        /// the vulnerability; 0 for a passed-out board (<c>[Contract "Pass"]</c>, or no contract after an auction
        /// of four passes); null when it cannot be scored.
        /// </summary>
        public static int? NsScore(PbnGame game)
        {
            string contract = (game.Contract ?? "").Trim();
            if (contract.Length == 0) return game.IsPassedOut ? 0 : null;
            if (contract.Equals("Pass", StringComparison.OrdinalIgnoreCase)) return 0;
            var m = ContractPattern.Match(contract);
            if (!m.Success) return null;
            if (!PbnPlayerExtensions.TryParse((game.Declarer ?? "").Trim(), out PbnPlayer declarer)
                || declarer is not (PbnPlayer.N or PbnPlayer.E or PbnPlayer.S or PbnPlayer.W)) return null;
            if (!int.TryParse((game.Result ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int tricks) || tricks > 13) return null;
            var suit = char.ToUpperInvariant(m.Groups[2].Value[0]) switch
            {
                'S' => PbnSuit.Spades, 'H' => PbnSuit.Hearts, 'D' => PbnSuit.Diamonds, 'C' => PbnSuit.Clubs, _ => PbnSuit.NoTrump,
            };
            int doubled = m.Groups[3].Value.Length;
            var c = new PbnContract(m.Groups[1].Value[0] - '0', suit, game.Vulnerable, declarer, doubled == 1, doubled == 2);
            int score = Scoring.CalculateScore(c, game.Vulnerable.IsSideVulnerable(declarer), tricks);
            return declarer.IsNorthSouth() ? score : -score;
        }

        // ------------------------------------------------------------------ The arithmetic

        /// <summary>Half up, towards +infinity: 0.125 -> 0.13, -0.125 -> -0.12.</summary>
        public static double Round(double value, int decimals)
        {
            double factor = Math.Pow(10, decimals);
            return Math.Floor(value * factor + 0.5) / factor;
        }

        /// <summary>
        /// Cross-IMP one board: each score IMPed against every other. With <paramref name="average"/> the MEAN of
        /// those comparisons, rounded to 2 decimals; without, their sum.
        /// </summary>
        public static double[] CrossImpBoard(IReadOnlyList<int> scores, bool average = true)
        {
            var result = new double[scores.Count];
            for (int i = 0; i < scores.Count; i++)
            {
                int total = 0;
                for (int j = 0; j < scores.Count; j++)
                    if (i != j) total += Scoring.DifferenceToImps(scores[i] - scores[j]);
                result[i] = average ? Round((double)total / Math.Max(1, scores.Count - 1), 2) : total;
            }
            return result;
        }

        /// <summary>Matchpoints one board: 2 for each score beaten, 1 for each tied, as a percentage of the top (1 decimal). Alone: 50.</summary>
        public static double[] CrossMpBoard(IReadOnlyList<int> scores)
        {
            double top = 2 * (scores.Count - 1);
            var result = new double[scores.Count];
            for (int i = 0; i < scores.Count; i++)
            {
                if (top <= 0) { result[i] = 50; continue; }
                int mp = 0;
                for (int j = 0; j < scores.Count; j++)
                {
                    if (i == j) continue;
                    if (scores[i] > scores[j]) mp += 2;
                    else if (scores[i] == scores[j]) mp += 1;
                }
                result[i] = Round(mp / top * 100, 1);
            }
            return result;
        }

        /// <summary>One entrant's place in a scored event.</summary>
        public sealed class Standing
        {
            public required string Entrant { get; init; }
            /// <summary>The board figures added up (IMPs, or percentage points).</summary>
            public required double Total { get; init; }
            /// <summary>Boards with something to compare against.</summary>
            public required int BoardsScored { get; init; }
            /// <summary>What the event ranks on: the cross-IMP total, or the mean percentage.</summary>
            public required double Figure { get; init; }
            public int Rank { get; set; }
        }

        /// <summary>
        /// Scores an event from a scores-by-(board, entrant) table: the pool is the entrants who played every
        /// board; ranked on <see cref="Standing.Figure"/>, equal figures sharing a rank.
        /// </summary>
        public static List<Standing> Score(IReadOnlyList<string> boards, IReadOnlyList<string> entrants, Func<string, string, int?> scoreOf, string method)
        {
            var complete = entrants.Where(e => boards.All(b => scoreOf(b, e).HasValue)).ToList();
            var totals = complete.ToDictionary(e => e, _ => 0.0);
            var scored = complete.ToDictionary(e => e, _ => 0);
            foreach (string board in boards)
            {
                var scores = complete.Select(e => scoreOf(board, e)!.Value).ToList();
                if (scores.Count < 2) continue;
                double[] points = method == Mp ? CrossMpBoard(scores) : CrossImpBoard(scores);
                for (int i = 0; i < complete.Count; i++)
                {
                    totals[complete[i]] += Round(points[i], 2);
                    scored[complete[i]]++;
                }
            }
            var standings = complete.Select(e => new Standing
            {
                Entrant = e,
                Total = Round(totals[e], 2),
                BoardsScored = scored[e],
                Figure = method == Mp ? (scored[e] > 0 ? Round(totals[e] / scored[e], 1) : 0) : Round(totals[e], 2),
            })
            .OrderByDescending(s => s.Figure).ThenByDescending(s => s.BoardsScored).ToList();
            for (int i = 0; i < standings.Count; i++)
                standings[i].Rank = i > 0 && Math.Abs(standings[i].Figure - standings[i - 1].Figure) < 1e-9 ? standings[i - 1].Rank : i + 1;
            return standings;
        }

        // ------------------------------------------------------------------ One table against the field

        /// <summary>
        /// A table played on a field's boards, scored as it goes: each board as soon as it is played (its figure
        /// does not depend on the table's other boards), and its place in the field once it has played them all.
        /// </summary>
        public sealed class FieldTable
        {
            /// <summary>The table's name in the event; never an entrant's name, whatever the file holds.</summary>
            private const string Me = "\u0001table";
            private readonly Field _field;
            private readonly Dictionary<string, int> _scores = new(StringComparer.Ordinal);
            private readonly Dictionary<string, double> _points = new(StringComparer.Ordinal);

            public FieldTable(Field field) => _field = field;

            public Field Field => _field;

            /// <summary>
            /// The table's result on a board (its deal, as any PBN deal string), as North-South's score. Returns its figure (IMPs, or a percentage), or
            /// null when the board is not in the field or nobody there played it to compare with.
            /// </summary>
            public double? Board(string deal, int nsScore)
            {
                string dealKey = DealKey(deal);
                if (!_field.BoardLabels.ContainsKey(dealKey)) return null;
                int score = _field.EntrantSeat.IsNorthSouth() ? nsScore : -nsScore;
                _scores[dealKey] = score;
                var pool = _field.PoolScores(dealKey);
                if (pool.Count == 0) { _points.Remove(dealKey); return null; }
                var all = new List<int>(pool.Count + 1) { score };
                all.AddRange(pool);
                double points = Round((_field.Method == Mp ? CrossMpBoard(all) : CrossImpBoard(all))[0], 2);
                _points[dealKey] = points;
                return points;
            }

            /// <summary>The figure a board was given; null when it has none (not played, or nothing to compare with).</summary>
            public double? PointsOf(string deal) => _points.TryGetValue(DealKey(deal), out double p) ? p : null;

            /// <summary>
            /// The field's tables on a board (any PBN deal string of it): every entrant of the comparison pool, best result
            /// for the entrant's side first, with what the table won or lost against each -- IMPs, or matchpoints (2 beaten,
            /// 1 tied, 0 lost) -- for <paramref name="nsScore"/>, the table's North-South score. Empty for a board not in the field.
            /// </summary>
            public IReadOnlyList<FieldTableResult> Tables(string deal, int nsScore)
            {
                string key = DealKey(deal);
                bool ns = _field.EntrantSeat.IsNorthSouth();
                int mine = ns ? nsScore : -nsScore;
                var complete = _field.Complete.ToHashSet(StringComparer.Ordinal);
                return _field.Records
                    .Where(r => r.DealKey == key && r.Score.HasValue && complete.Contains(r.Entrant))
                    .Select(r => new FieldTableResult(r.Entrant, r.Contract, r.Declarer, r.Tricks, ns ? r.Score!.Value : -r.Score!.Value,
                        _field.Method == Mp ? (mine > r.Score!.Value ? 2 : mine == r.Score.Value ? 1 : 0) : Scoring.DifferenceToImps(mine - r.Score!.Value)))
                    .OrderByDescending(t => ns ? t.NsScore : -t.NsScore).ThenBy(t => t.Entrant, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            /// <summary>The board (any PBN deal string of it) is one of the field's.</summary>
            public bool Contains(string deal) => _field.BoardLabels.ContainsKey(DealKey(deal));

            /// <summary>Boards of the field the table has a result on.</summary>
            public int Played => _scores.Count;

            /// <summary>Played every board of the field: only then does it have a place in it.</summary>
            public bool Finished => _field.Boards.All(_scores.ContainsKey);

            /// <summary>
            /// Where the table stands: the running figure over the boards played so far, and -- once
            /// <see cref="Finished"/> -- its rank among the field's complete entrants with the table added.
            /// </summary>
            public TableStanding Standing()
            {
                double total = Round(_points.Values.Sum(), 2);
                int scored = _points.Count;
                double figure = _field.Method == Mp ? (scored > 0 ? Round(_points.Values.Sum() / scored, 1) : 0) : total;
                int? rank = null;
                int of = _field.Complete.Count + 1;
                if (Finished)
                {
                    var entrants = _field.Complete.Append(Me).ToList();
                    var standings = Score(_field.Boards, entrants,
                        (b, e) => e == Me ? (_scores.TryGetValue(b, out int s) ? s : null) : _field.ScoreOf(b, e), _field.Method);
                    var mine = standings.First(s => s.Entrant == Me);
                    rank = mine.Rank;
                    figure = mine.Figure;
                    total = mine.Total;
                }
                return new TableStanding(_field.Method, total, figure, scored, Played, _field.Boards.Count, Finished, rank, of);
            }
        }

        /// <summary>
        /// One of the field's tables on a board, as <see cref="FieldTable.Tables"/> gives it: its result (<see cref="NsScore"/>
        /// is North-South's) and <see cref="Versus"/>, what the table played later won or lost against it.
        /// </summary>
        public sealed record FieldTableResult(string Entrant, string? Contract, string? Declarer, int? Tricks, int NsScore, double Versus);

        /// <summary>
        /// A table's standing against the field: <see cref="Figure"/> is what the event ranks on (IMPs, or the mean
        /// percentage); <see cref="Rank"/> of <see cref="Of"/> once <see cref="Finished"/>, null before.
        /// </summary>
        public sealed record TableStanding(string Method, double Total, double Figure, int BoardsScored, int Played, int Boards,
                                           bool Finished, int? Rank, int Of)
        {
            /// <summary>"+12.40 IMPs" or "56.3%".</summary>
            public string FigureText => Method == Mp
                ? Figure.ToString("0.0", CultureInfo.InvariantCulture) + "%"
                : Figure.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " IMPs";

            /// <summary>
            /// One line for a person: the figure, and the place in the field. Before the table has played every
            /// board: "so far" while it plays, and with <paramref name="final"/> why it has no place.
            /// </summary>
            public string Describe(bool final = false) => Finished
                ? $"{FigureText} against the field, {Ordinal(Rank!.Value)} of {Of}"
                : $"{FigureText} against the field over {Played} of {Boards} boards"
                  + (final ? " -- not finished: a table is placed only when it plays every board" : " so far");
        }

        /// <summary>1st, 2nd, 3rd, 4th, 11th, 12th, 13th, 21st ...</summary>
        public static string Ordinal(int n)
        {
            int t = n % 100;
            string suffix = t is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
            return n.ToString(CultureInfo.InvariantCulture) + suffix;
        }

        private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
