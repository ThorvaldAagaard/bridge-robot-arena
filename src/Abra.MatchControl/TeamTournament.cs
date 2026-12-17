using System.Text.RegularExpressions;
using Abra.Pbn;

namespace Abra.MatchControl
{
    // The scoring half of a robot TEAMS tournament: a match's boards from its SeatMatch PBN, and the round
    // robin's ranking by the WBF Procedures for Tie Breaking (14 August 2023). Pure code -- no I/O -- so it is
    // tested on its own (Abra.MatchControl.Tests).

    /// <summary>One board of a teams match, both rooms. The HOME team sits North/South in the Open room.</summary>
    public sealed class MatchBoard
    {
        public int Board { get; set; }
        public string? Dealer { get; set; }
        public string? Vulnerable { get; set; }
        public string? Deal { get; set; }
        public RoomScore? Open { get; set; }
        public RoomScore? Closed { get; set; }
        /// <summary>IMPs to the home team; null for a void board (a room missing).</summary>
        public int? HomeImps => Open != null && Closed != null ? Scoring.DifferenceToImps(Open.NsScore - Closed.NsScore) : null;
    }

    public sealed class RoomScore
    {
        public string? Contract { get; set; }
        public string? Declarer { get; set; }
        public int? Tricks { get; set; }
        public int NsScore { get; set; }
        /// <summary>The record as SeatMatch wrote it, for the board viewer.</summary>
        public string Pbn { get; set; } = "";
    }

    /// <summary>What a match came to: IMPs, total points and boards, for each side.</summary>
    public sealed record MatchTotals(int HomeImps, int AwayImps, int HomePoints, int AwayPoints, int Played, int Void);

    public static class MatchPbnScorer
    {
        /// <summary>
        /// The boards of a SeatMatch PBN, in board order. A record is told by its [Room] tag; one without
        /// [Board], [Room] or [Score] is skipped. When a board appears twice in one room (a continued
        /// match's file repeats nothing, but a hand-merged one might) the later record wins.
        /// </summary>
        public static List<MatchBoard> Read(string pbnText)
        {
            var boards = new SortedDictionary<int, MatchBoard>();
            foreach (var r in Records(pbnText))
            {
                if (r.Score == null || !int.TryParse(r.Board, out int no)) continue;
                if (!boards.TryGetValue(no, out var b))
                    boards[no] = b = new MatchBoard { Board = no, Dealer = r.Dealer, Vulnerable = r.Vulnerable, Deal = r.Deal };
                if (r.Room == Room.Open) b.Open = r.Score;
                else if (r.Room == Room.Closed) b.Closed = r.Score;
            }
            return boards.Values.ToList();
        }

        public enum Room { Unknown, Open, Closed }

        /// <summary>One record of a match PBN, as read: its tags and its room's score.</summary>
        public sealed record PbnRecord(string? Board, Room Room, string? Dealer, string? Vulnerable, string? Deal,
                                       string? HomeTeam, string? VisitTeam, RoomScore? Score);

        /// <summary>
        /// Every record of a PBN file. A record starts at its [Event] tag (or, in a file with none, at a
        /// [Board] tag). The score is the [Score] tag's, or -- for a file from another program that
        /// leaves it out -- computed from [Contract], [Declarer], [Result] and [Vulnerable]; null when
        /// neither is there (a record with no result is no result).
        /// </summary>
        public static List<PbnRecord> Records(string pbnText)
        {
            string anchor = Regex.IsMatch(pbnText, @"(?m)^\[Event ") ? "Event" : "Board";
            var list = new List<PbnRecord>();
            foreach (var record in Regex.Split(pbnText, @"(?m)^(?=\[" + anchor + " )").Where(r => r.StartsWith("[" + anchor + " ", StringComparison.Ordinal)))
            {
                string? roomTag = Tag(record, "Room");
                var room = string.Equals(roomTag, "Open", StringComparison.OrdinalIgnoreCase) ? Room.Open
                         : string.Equals(roomTag, "Closed", StringComparison.OrdinalIgnoreCase) ? Room.Closed : Room.Unknown;
                string contract = (Tag(record, "Contract") ?? "").Trim();
                string? declarer = Tag(record, "Declarer") is { Length: > 0 } d ? d.Trim() : null;
                int? tricks = int.TryParse(Tag(record, "Result"), out int t) ? t : null;
                string? vul = Tag(record, "Vulnerable");
                int? ns = ParseScore(Tag(record, "Score")) ?? ComputeNsScore(contract, declarer, tricks, vul);
                var score = ns is int s ? new RoomScore
                {
                    Contract = contract.Length == 0 ? null : contract,
                    Declarer = declarer,
                    Tricks = tricks,
                    NsScore = s,
                    Pbn = record.TrimEnd() + "\n",
                } : null;
                list.Add(new PbnRecord(Tag(record, "Board"), room, Tag(record, "Dealer"), vul, Tag(record, "Deal"),
                                       Tag(record, "HomeTeam"), Tag(record, "VisitTeam"), score));
            }
            return list;
        }

        /// <summary>
        /// North/South's score from a contract ("4S", "3NX", "6HXX", "Pass"), its declarer, the tricks
        /// declarer took and the board's vulnerability; null when it cannot be worked out.
        /// </summary>
        public static int? ComputeNsScore(string contract, string? declarer, int? tricks, string? vulnerable)
        {
            if (contract.Length == 0) return null;
            if (contract.Equals("Pass", StringComparison.OrdinalIgnoreCase) || contract.Equals("AP", StringComparison.OrdinalIgnoreCase)) return 0;
            var m = Regex.Match(contract.ToUpperInvariant(), @"^([1-7])(C|D|H|S|NT|N)(XX|X)?$");
            if (!m.Success || tricks is not int took || declarer is not { Length: > 0 }) return null;
            var suit = m.Groups[2].Value switch { "C" => PbnSuit.Clubs, "D" => PbnSuit.Diamonds, "H" => PbnSuit.Hearts, "S" => PbnSuit.Spades, _ => PbnSuit.NoTrump };
            bool ns = declarer[0] is 'N' or 'S' or 'n' or 's';
            string v = (vulnerable ?? "").Trim().ToUpperInvariant();
            bool vul = v is "ALL" or "BOTH" || (ns ? v == "NS" : v == "EW");
            var c = new PbnContract(int.Parse(m.Groups[1].Value), suit, PbnVulnerability.Unknown, ns ? PbnPlayer.N : PbnPlayer.E,
                                    m.Groups[3].Value == "X", m.Groups[3].Value == "XX");
            int score = Scoring.CalculateScore(c, vul, took);
            return ns ? score : -score;
        }

        /// <summary>
        /// A deal as a key that does not depend on how it was written: the four hands from North round,
        /// each suit's cards in rank order. "W:..." and "N:..." of the same deal, or a program that lists
        /// a suit's cards in another order, give the same key. Null when it does not read as a deal.
        /// </summary>
        public static string? DealKey(string? deal)
        {
            if (string.IsNullOrWhiteSpace(deal)) return null;
            var m = Regex.Match(deal.Trim(), @"^([NESWnesw]):(.+)$");
            if (!m.Success) return null;
            var hands = m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (hands.Length != 4) return null;
            int first = "NESW".IndexOf(char.ToUpperInvariant(m.Groups[1].Value[0]));
            var bySeat = new string[4];
            const string ranks = "AKQJT98765432";
            for (int i = 0; i < 4; i++)
            {
                var suits = hands[i].ToUpperInvariant().Replace("10", "T").Split('.');
                if (suits.Length != 4) return null;
                bySeat[(first + i) % 4] = string.Join(".", suits.Select(s => new string(s.OrderBy(ch => ranks.IndexOf(ch)).ToArray())));
            }
            return "N:" + string.Join(" ", bySeat);
        }

        /// <summary>
        /// The match totals over its complete boards. Total points are the WBF tie-break's: each side's
        /// plus scores, the home team's being North/South's in the Open room and East/West's in the Closed.
        /// </summary>
        public static MatchTotals Totals(IReadOnlyList<MatchBoard> boards)
        {
            int hi = 0, ai = 0, hp = 0, ap = 0, played = 0, voids = 0;
            foreach (var b in boards)
            {
                if (b.HomeImps is not int imps) { voids++; continue; }
                played++;
                if (imps > 0) hi += imps; else ai -= imps;
                int open = b.Open!.NsScore, closed = b.Closed!.NsScore;
                if (open > 0) hp += open; else ap -= open;
                if (closed < 0) hp -= closed; else ap += closed;
            }
            return new MatchTotals(hi, ai, hp, ap, played, voids);
        }

        /// <summary>"NS 420" / "EW 100" / "NS -100" -> the North/South score.</summary>
        public static int? ParseScore(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            var m = Regex.Match(tag.Trim(), @"^(NS|EW)\s+(-?\d+)$", RegexOptions.IgnoreCase);
            if (!m.Success) return int.TryParse(tag.Trim(), out int raw) ? raw : null;
            int v = int.Parse(m.Groups[2].Value);
            return m.Groups[1].Value.Equals("NS", StringComparison.OrdinalIgnoreCase) ? v : -v;
        }

        private static string? Tag(string record, string name)
        {
            var m = Regex.Match(record, @"(?m)^\[" + name + @"\s+""([^""]*)""\]");
            return m.Success ? m.Groups[1].Value : null;
        }
    }

    // ------------------------------------------------------------------------------------------------
    // A match played elsewhere, recorded by uploading its file.
    // ------------------------------------------------------------------------------------------------

    /// <summary>The upload read against the round: the boards in the round's numbering and home's orientation, or why not.</summary>
    public sealed record UploadCheck(List<MatchBoard>? Boards, string? Refused, List<string> Notes);

    public static class UploadedMatch
    {
        /// <summary>
        /// Reads an uploaded two-room match PBN against the round's deals (the PBN Match Control wrote with
        /// SeatMatch --write-boards) and the pairing:
        /// <list type="bullet">
        /// <item>every record must name its room ([Room "Open"/"Closed"]) -- without it the two results of a
        ///   board cannot be told apart;</item>
        /// <item>every board is matched to the round by its CARDS (<see cref="MatchPbnScorer.DealKey"/>), not its
        ///   number, so a file another program renumbered 1..n still reads; a deal that is not one of the
        ///   round's refuses the file -- it was played on other cards;</item>
        /// <item>[HomeTeam]/[VisitTeam], when given, must be the pairing either way round. Reversed, the rooms
        ///   are exchanged (the pairing's home sits North/South in ITS Open room, which is the file's Closed),
        ///   so the IMPs come out from the pairing's home side. Not given: read as the pairing, and noted;</item>
        /// <item>a round board missing from the file, or with one room only, is a VOID board, as in a match
        ///   played here.</item>
        /// </list>
        /// </summary>
        public static UploadCheck Check(string upload, string roundDeals, string home, string away)
        {
            var notes = new List<string>();
            var round = MatchPbnScorer.Records(roundDeals)
                .Select(r => (No: int.TryParse(r.Board, out int n) ? n : 0, r.Dealer, r.Vulnerable, r.Deal, Key: MatchPbnScorer.DealKey(r.Deal)))
                .Where(r => r.Key != null && r.No > 0).ToList();
            if (round.Count == 0) return new UploadCheck(null, "The round's deals could not be read.", notes);
            var byKey = round.GroupBy(r => r.Key!).ToDictionary(g => g.Key, g => g.First());

            var records = MatchPbnScorer.Records(upload);
            if (records.Count == 0) return new UploadCheck(null, "The file holds no boards.", notes);
            if (records.Any(r => r.Room == MatchPbnScorer.Room.Unknown))
                return new UploadCheck(null, $"{records.Count(r => r.Room == MatchPbnScorer.Room.Unknown)} record(s) name no room: every record needs [Room \"Open\"] or [Room \"Closed\"].", notes);

            // The teams. Every record that names them must agree.
            var named = records.Where(r => !string.IsNullOrWhiteSpace(r.HomeTeam) && !string.IsNullOrWhiteSpace(r.VisitTeam))
                               .Select(r => (H: r.HomeTeam!.Trim(), V: r.VisitTeam!.Trim())).Distinct().ToList();
            bool swap = false;
            if (named.Count > 1)
                return new UploadCheck(null, $"The file names more than one match: {string.Join("; ", named.Select(n => $"{n.H} v {n.V}"))}.", notes);
            if (named.Count == 1)
            {
                var (h, v) = named[0];
                bool same = Eq(h, home) && Eq(v, away), reversed = Eq(h, away) && Eq(v, home);
                if (!same && !reversed)
                    return new UploadCheck(null, $"The file is {h} v {v}; this match is {home} v {away}.", notes);
                if (reversed)
                {
                    swap = true;
                    notes.Add($"The file has {away} as home team: read from {home}'s side.");
                }
            }
            else notes.Add($"The file names no teams ([HomeTeam]/[VisitTeam]): read with {home} North/South in the Open room.");

            var boards = round.ToDictionary(r => r.Key!, r => new MatchBoard { Board = r.No, Dealer = r.Dealer, Vulnerable = r.Vulnerable, Deal = r.Deal });
            int foreign = 0, noResult = 0;
            var otherConditions = new SortedDictionary<int, string>();
            foreach (var r in records)
            {
                var key = MatchPbnScorer.DealKey(r.Deal);
                if (key == null || !byKey.ContainsKey(key)) { foreign++; continue; }
                if (OtherConditions(r, byKey[key]) is { } why) otherConditions.TryAdd(byKey[key].No, why);
                if (r.Score == null) { noResult++; continue; }
                var room = swap ? (r.Room == MatchPbnScorer.Room.Open ? MatchPbnScorer.Room.Closed : MatchPbnScorer.Room.Open) : r.Room;
                if (room == MatchPbnScorer.Room.Open) boards[key].Open = r.Score; else boards[key].Closed = r.Score;
            }
            if (foreign > 0)
                return new UploadCheck(null, $"{foreign} record(s) are not on this round's deals (or have no readable [Deal]). Play the round's boards, as downloaded.", notes);
            if (noResult > 0) notes.Add($"{noResult} record(s) carry no result ([Score], or [Contract]/[Declarer]/[Result]) and were left out.");
            // A warning, not a refusal (agreed 2026-12-01): the cards are the round's, but another dealer or
            // vulnerability makes it another board than the other tables played. Accepted and scored as played.
            if (otherConditions.Count > 0)
                notes.Add($"Warning: {otherConditions.Count} board(s) were played with another dealer or vulnerability than the round's -- "
                        + $"accepted, but not the boards the other tables played: {string.Join(", ", otherConditions.Select(o => $"{o.Key} ({o.Value})"))}.");

            var list = boards.Values.OrderBy(b => b.Board).ToList();
            int missing = list.Count(b => b.Open == null && b.Closed == null), half = list.Count(b => (b.Open == null) != (b.Closed == null));
            if (missing == list.Count) return new UploadCheck(null, "No board of the round has a result in the file.", notes);
            if (missing > 0) notes.Add($"{missing} of the round's {list.Count} boards are not in the file: void.");
            if (half > 0) notes.Add($"{half} board(s) have one room only: void.");
            return new UploadCheck(list, null, notes);
        }

        private static bool Eq(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// How an uploaded record's dealer and vulnerability differ from the round's board ("dealer N, not E;
        /// vulnerable None, not NS"); null when they agree. A tag the record leaves out is not a difference.
        /// </summary>
        private static string? OtherConditions(MatchPbnScorer.PbnRecord record, (int No, string? Dealer, string? Vulnerable, string? Deal, string? Key) board)
        {
            var diffs = new List<string>();
            string? dealer = Seat(record.Dealer), roundDealer = Seat(board.Dealer);
            if (dealer != null && roundDealer != null && dealer != roundDealer) diffs.Add($"dealer {dealer}, not {roundDealer}");
            string? vul = Vul(record.Vulnerable), roundVul = Vul(board.Vulnerable);
            if (vul != null && roundVul != null && vul != roundVul) diffs.Add($"vulnerable {vul}, not {roundVul}");
            return diffs.Count == 0 ? null : string.Join("; ", diffs);

            static string? Seat(string? s) => string.IsNullOrWhiteSpace(s) ? null : char.ToUpperInvariant(s.Trim()[0]).ToString();
            static string? Vul(string? s) => (s ?? "").Trim().ToUpperInvariant() switch
            {
                "" => null,
                "ALL" or "BOTH" => "All",
                "NONE" or "-" or "LOVE" => "None",
                "NS" => "NS",
                "EW" => "EW",
                var other => other,
            };
        }
    }

    // ------------------------------------------------------------------------------------------------
    // The round robin's ranking.
    // ------------------------------------------------------------------------------------------------

    /// <summary>A scored round-robin match between two teams.</summary>
    public sealed record TeamResult(string Home, string Away, int HomeImps, int AwayImps, int HomePoints, int AwayPoints, int Played)
    {
        public double HomeVp => RoundRobinPlan.Vp(HomeImps - AwayImps, Played);
        public double AwayVp => RoundRobinPlan.Vp(AwayImps - HomeImps, Played);
    }

    public sealed record TeamRankRow(string Team, int Rank, double Vp, int ImpsWon, int ImpsLost, int PointsWon, int PointsLost, int Played,
                                     int Wins, int Losses, int Draws,
                                     /// <summary>Still level after every WBF criterion: a one-board play-off decides it.</summary>
                                     bool TieUnresolved)
    {
        public double? ImpQuotient => ImpsLost == 0 ? null : (double)ImpsWon / ImpsLost;
    }

    /// <summary>
    /// VP, then the WBF Procedures for Tie Breaking (updated 14 August 2023), section 1 "Round Robin
    /// Events": 1.1 for two teams level, 1.2 for three, 1.3 for four or more. A group still level after
    /// the last criterion before the one-board ("sudden death") play-off keeps its order of entry and is
    /// flagged <see cref="TeamRankRow.TieUnresolved"/> -- the play-off is a match to be played, not a
    /// number to compute. A team with no result yet ranks below every team with one.
    /// </summary>
    public static class TeamRanking
    {
        public static List<TeamRankRow> Rank(IReadOnlyList<string> teams, IReadOnlyList<TeamResult> results)
        {
            var stats = teams.ToDictionary(t => t, _ => new Stat());
            foreach (var r in results)
            {
                if (!stats.TryGetValue(r.Home, out var h) || !stats.TryGetValue(r.Away, out var a)) continue;
                h.Add(r.HomeVp, r.HomeImps, r.AwayImps, r.HomePoints, r.AwayPoints);
                a.Add(r.AwayVp, r.AwayImps, r.HomeImps, r.AwayPoints, r.HomePoints);
            }
            var ctx = new Ctx(stats, results);

            var ordered = new List<(string Team, bool Unresolved)>();
            // Exact VP: the scale is rounded to 2 decimals per match, so the sums compare as cents.
            foreach (var level in teams.Where(t => stats[t].Played > 0)
                                       .GroupBy(t => (long)Math.Round(stats[t].Vp * 100))
                                       .OrderByDescending(g => g.Key))
                ordered.AddRange(ctx.Break(level.ToList()));
            ordered.AddRange(teams.Where(t => stats[t].Played == 0).Select(t => (t, false)));

            var rows = new List<TeamRankRow>();
            for (int i = 0; i < ordered.Count; i++)
            {
                var (team, unresolved) = ordered[i];
                var s = stats[team];
                rows.Add(new TeamRankRow(team, i + 1, Math.Round(s.Vp, 2), s.ImpsWon, s.ImpsLost, s.PointsWon, s.PointsLost, s.Played,
                                         s.Wins, s.Losses, s.Draws, unresolved));
            }
            return rows;
        }

        private sealed class Stat
        {
            public double Vp;
            public int ImpsWon, ImpsLost, PointsWon, PointsLost, Played, Wins, Losses, Draws;
            public void Add(double vp, int impsFor, int impsAgainst, int ptsFor, int ptsAgainst)
            {
                Vp += vp; ImpsWon += impsFor; ImpsLost += impsAgainst; PointsWon += ptsFor; PointsLost += ptsAgainst; Played++;
                if (impsFor > impsAgainst) Wins++; else if (impsFor < impsAgainst) Losses++; else Draws++;
            }
        }

        /// <summary>
        /// A quotient won/lost, kept in lowest terms so that equality (GroupBy, Distinct) agrees with the
        /// exact cross-multiplied comparison: 2/4 and 1/2 are one value. Nothing lost is infinitely good
        /// (1/0); nothing won and nothing lost is 0/0, ranked as zero.
        /// </summary>
        private readonly record struct Quotient : IComparable<Quotient>
        {
            public long Won { get; }
            public long Lost { get; }

            public Quotient(long won, long lost)
            {
                if (lost == 0) { Won = won > 0 ? 1 : 0; Lost = won > 0 ? 0 : 1; return; }
                if (won == 0) { Won = 0; Lost = 1; return; }
                long g = Gcd(won, lost);
                Won = won / g; Lost = lost / g;
            }

            private static long Gcd(long a, long b) { while (b != 0) (a, b) = (b, a % b); return a; }

            public int CompareTo(Quotient o)
            {
                bool inf = Lost == 0, oInf = o.Lost == 0;
                if (inf || oInf) return inf.CompareTo(oInf);
                return (Won * o.Lost).CompareTo(o.Won * Lost);
            }
        }

        private sealed class Ctx
        {
            private readonly Dictionary<string, Stat> _s;
            private readonly IReadOnlyList<TeamResult> _r;
            public Ctx(Dictionary<string, Stat> s, IReadOnlyList<TeamResult> r) { _s = s; _r = r; }

            private Quotient ImpQ(string t) => new(_s[t].ImpsWon, _s[t].ImpsLost);
            private Quotient PointQ(string t) => new(_s[t].PointsWon, _s[t].PointsLost);

            /// <summary>The match between two teams (null when they have not met).</summary>
            private TeamResult? Match(string a, string b) => _r.FirstOrDefault(r => (r.Home == a && r.Away == b) || (r.Home == b && r.Away == a));

            private (int Imps, int Points, double Vp)? For(string team, string opp)
            {
                var m = Match(team, opp);
                if (m == null) return null;
                return m.Home == team ? (m.HomeImps, m.HomePoints, m.HomeVp) : (m.AwayImps, m.AwayPoints, m.AwayVp);
            }

            /// <summary>Net IMPs (or points) a team earned in its matches against the others of the group.</summary>
            private long NetAmong(string t, List<string> group, bool points)
            {
                long net = 0;
                foreach (var o in group.Where(o => o != t))
                {
                    var m = Match(t, o);
                    if (m == null) continue;
                    bool home = m.Home == t;
                    net += points ? (home ? m.HomePoints - m.AwayPoints : m.AwayPoints - m.HomePoints)
                                  : (home ? m.HomeImps - m.AwayImps : m.AwayImps - m.HomeImps);
                }
                return net;
            }

            /// <summary>+1 beat, 0 level, -1 lost, null not met (on VPs).</summary>
            private int? Beat(string a, string b)
            {
                var x = For(a, b);
                if (x == null) return null;
                var y = For(b, a)!.Value;
                return x.Value.Vp.CompareTo(y.Vp);
            }

            /// <summary>Orders a group level on VP; each entry carries whether it is still level after everything.</summary>
            public List<(string, bool)> Break(List<string> group) => group.Count switch
            {
                1 => new() { (group[0], false) },
                2 => Two(group),
                3 => Three(group),
                _ => FourOrMore(group),
            };

            /// <summary>Splits a group by a criterion (higher first) and breaks each part that is still level with <paramref name="then"/>.</summary>
            private static List<(string, bool)> SplitBy<TKey>(List<string> group, Func<string, TKey> key, Func<List<string>, List<(string, bool)>> then)
                where TKey : IComparable<TKey>
            {
                var parts = group.GroupBy(key).OrderByDescending(g => g.Key).ToList();
                var result = new List<(string, bool)>();
                foreach (var p in parts) result.AddRange(p.Count() == 1 ? new() { (p.First(), false) } : then(p.ToList()));
                return result;
            }

            private static bool Separates<TKey>(List<string> group, Func<string, TKey> key) => group.Select(key).Distinct().Count() > 1;

            // 1.1 Two teams: a) IMP quotient, b) IMPs in their match, c) total points in their match,
            // d) total-point quotient, e) sudden death.
            private List<(string, bool)> Two(List<string> g)
            {
                string a = g[0], b = g[1];
                int c = ImpQ(a).CompareTo(ImpQ(b));
                if (c == 0 && For(a, b) is { } x && For(b, a) is { } y)
                {
                    c = x.Imps.CompareTo(y.Imps);
                    if (c == 0) c = x.Points.CompareTo(y.Points);
                }
                if (c == 0) c = PointQ(a).CompareTo(PointQ(b));
                if (c > 0) return new() { (a, false), (b, false) };
                if (c < 0) return new() { (b, false), (a, false) };
                return new() { (a, true), (b, true) };
            }

            // 1.2 Three teams.
            private List<(string, bool)> Three(List<string> g)
            {
                // a) IMP quotient; one tie remaining -> 1.1.
                if (Separates(g, ImpQ)) return SplitBy(g, ImpQ, Two);

                // b) one team earned more VPs against each of the other two -> first, the rest by 1.1.
                foreach (var t in g)
                {
                    var others = g.Where(o => o != t).ToList();
                    if (others.All(o => Beat(t, o) == 1)) return Prepend(t, Two(others));
                }
                // c) one team beat one and tied the other -> first, the rest by 1.1.
                foreach (var t in g)
                {
                    var r = g.Where(o => o != t).Select(o => Beat(t, o)).ToList();
                    if (r.Count(v => v == 1) == 1 && r.Count(v => v == 0) == 1) return Prepend(t, Two(g.Where(o => o != t).ToList()));
                }
                // d) one team beaten by the other two -> third, the rest by 1.1.
                foreach (var t in g)
                {
                    var others = g.Where(o => o != t).ToList();
                    if (others.All(o => Beat(t, o) == -1)) return Append(Two(others), t);
                }
                // In all other cases: a) net IMPs among them, b) net total points among them, c) total-point
                // quotient -- each time a remaining pair by 1.1 -- d) sudden death.
                if (Separates(g, t => NetAmong(t, g, points: false))) return SplitBy(g, t => NetAmong(t, g, points: false), Two);
                if (Separates(g, t => NetAmong(t, g, points: true))) return SplitBy(g, t => NetAmong(t, g, points: true), Two);
                if (Separates(g, PointQ)) return SplitBy(g, PointQ, Two);
                return g.Select(t => (t, true)).ToList();
            }

            // 1.3 Four teams or more.
            private List<(string, bool)> FourOrMore(List<string> g)
            {
                // a) IMP quotient; what remains level goes to 1.1 / 1.2, or on down this list.
                if (Separates(g, ImpQ)) return SplitBy(g, ImpQ, Break);

                // b) one team earned more VPs against each of the others, or uniquely tied one and beat
                // the rest -> first; the rest by 1.2 if three remain, else on down this list.
                string? top = null;
                foreach (var t in g)
                {
                    var r = g.Where(o => o != t).Select(o => Beat(t, o)).ToList();
                    bool beatsAll = r.All(v => v == 1);
                    bool tiedOneBeatRest = r.Count(v => v == 0) == 1 && r.Count(v => v == 1) == r.Count - 1;
                    if (beatsAll || tiedOneBeatRest)
                    {
                        if (tiedOneBeatRest && !beatsAll)
                        {
                            // "uniquely": no other team of the group has the same record.
                            bool unique = g.Where(o => o != t).All(o =>
                            {
                                var ro = g.Where(x => x != o).Select(x => Beat(o, x)).ToList();
                                return !(ro.Count(v => v == 0) == 1 && ro.Count(v => v == 1) == ro.Count - 1);
                            });
                            if (!unique) continue;
                        }
                        top = t;
                        break;
                    }
                }
                if (top != null)
                {
                    var rest = g.Where(o => o != top).ToList();
                    return Prepend(top, rest.Count <= 3 ? Break(rest) : AfterB(rest));
                }
                return AfterB(g);
            }

            // 1.3 c) total-point quotient, d) sudden death.
            private List<(string, bool)> AfterB(List<string> g)
            {
                if (Separates(g, PointQ)) return SplitBy(g, PointQ, Break);
                return g.Select(t => (t, true)).ToList();
            }

            private static List<(string, bool)> Prepend(string t, List<(string, bool)> rest) { rest.Insert(0, (t, false)); return rest; }
            private static List<(string, bool)> Append(List<(string, bool)> first, string t) { first.Add((t, false)); return first; }
        }
    }
}
