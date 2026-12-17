namespace Abra.MatchControl
{
    /// <summary>A team going into a knockout stage: its tournament_players id and its round-robin rank (its seed in the bracket).</summary>
    public sealed record KnockoutTeam(string Id, int Seed);

    /// <summary>One pairing of a knockout stage: the higher seed is HOME (player1).</summary>
    public sealed record KnockoutPairing(KnockoutTeam Home, KnockoutTeam Away);

    /// <summary>
    /// The robot teams tournament's knockout: a FIXED bracket seeded from the round-robin ranking -- with eight,
    /// 1v8, 4v5, 2v7, 3v6, and the winners of the first two meet, as do those of the last two -- no carry-over,
    /// no match for third place. A knockout-only event seeds the bracket from the organiser's order instead,
    /// with byes to the top seeds. Pure;
    /// </summary>
    public static class Knockout
    {
        /// <summary>
        /// The bracket's seed order for <paramref name="size"/> (a power of two): consecutive pairs play each
        /// other, and the winners of consecutive matches meet next. 8 -> 1,8,4,5,2,7,3,6. Built so the top two
        /// seeds can only meet in the final, the top four only in the semi-finals, and so on.
        /// </summary>
        public static int[] SeedOrder(int size)
        {
            if (size < 2 || (size & (size - 1)) != 0) throw new ArgumentException($"A knockout needs a power of two teams, not {size}.", nameof(size));
            var order = new List<int> { 1, 2 };
            while (order.Count < size)
            {
                int n = order.Count * 2;
                order = order.SelectMany(s => new[] { s, n + 1 - s }).ToList();
            }
            return order.ToArray();
        }

        /// <summary>
        /// The stage these teams play (all of a stage's entrants): 2 = final, 4 = semifinal, 8 = quarterfinal,
        /// more = "round_of_16" etc. Those names are also the keys of tournaments.robot_teams.boards.
        /// </summary>
        public static string StageName(int teams) => teams switch
        {
            2 => "final",
            4 => "semifinal",
            8 => "quarterfinal",
            _ => $"round_of_{teams}",
        };

        /// <summary>A stage as people read it ("Quarter-final", "Round of 16"), as the site names it.</summary>
        public static string DisplayName(string stage) => stage switch
        {
            "final" => "Final",
            "semifinal" => "Semi-final",
            "quarterfinal" => "Quarter-final",
            _ when stage.StartsWith("round_of_", StringComparison.Ordinal) => "Round of " + stage["round_of_".Length..],
            _ => stage,
        };

        /// <summary>tournament_rounds.round_type for a stage (its CHECK knows knockout / semifinal / final).</summary>
        public static string RoundType(string stage) => stage is "semifinal" or "final" ? stage : "knockout";

        /// <summary>
        /// Pairs a stage's entrants. Each keeps the bracket slot its seed gives it in the FIRST stage, so a
        /// later stage pairs by slot, not by seed: the winner of 4v5 meets the winner of 1v8 whoever they are.
        /// The higher seed (lower number) is home.
        /// </summary>
        public static List<KnockoutPairing> Pair(IReadOnlyList<KnockoutTeam> entrants, int bracketSize)
        {
            var (pairs, byes) = PairStage(entrants, bracketSize);
            if (byes.Count > 0) throw new ArgumentException($"Seeds {string.Join(", ", byes.Select(b => b.Seed))} have no opponent in a bracket of {bracketSize}.");
            return pairs;
        }

        /// <summary>
        /// Pairs a stage that may have BYES: a knockout-only event whose field does not fill its bracket
        /// (25 teams in a bracket of 32). The stage's matches are blocks of consecutive bracket slots (2 slots
        /// in the first stage, 4 in the next, ...); a block with two entrants is a match, one with a single
        /// entrant is a bye -- it goes through to the next stage -- and an empty one is nothing. The missing
        /// seeds are the lowest, so the byes go to the top seeds. A full stage has no byes, as <see cref="Pair"/>.
        /// </summary>
        public static (List<KnockoutPairing> Pairs, List<KnockoutTeam> Byes) PairStage(IReadOnlyList<KnockoutTeam> entrants, int bracketSize)
        {
            var order = SeedOrder(bracketSize);
            int SlotOf(KnockoutTeam t) => Array.IndexOf(order, t.Seed) is int i and >= 0 ? i
                : throw new ArgumentException($"Seed {t.Seed} is not in a bracket of {bracketSize}.");
            int block = bracketSize / (StageSize(entrants.Count) / 2);
            var pairs = new List<KnockoutPairing>();
            var byes = new List<KnockoutTeam>();
            foreach (var group in entrants.GroupBy(t => SlotOf(t) / block).OrderBy(g => g.Key))
            {
                var teams = group.OrderBy(SlotOf).ToList();
                if (teams.Count > 2) throw new ArgumentException($"Seeds {string.Join(", ", teams.Select(t => t.Seed))} meet in one match of a bracket of {bracketSize}.");
                if (teams.Count == 1) { byes.Add(teams[0]); continue; }
                var (a, b) = (teams[0], teams[1]);
                pairs.Add(a.Seed <= b.Seed ? new KnockoutPairing(a, b) : new KnockoutPairing(b, a));
            }
            return (pairs, byes);
        }

        /// <summary>The stage a number of entrants plays: the smallest power of two that holds them (25 -> 32, a Round of 32).</summary>
        public static int StageSize(int entrants)
        {
            int size = 2;
            while (size < entrants) size *= 2;
            return size;
        }

        /// <summary>
        /// Whether an event is a knockout only (<c>robot_teams.knockout_only</c>): no round robin, every team in
        /// the bracket by its seed (tournament_players.seed, the organiser's order), byes to the top seeds when
        /// the field does not fill the bracket.
        /// </summary>
        public static bool IsKnockoutOnly(System.Text.Json.Nodes.JsonObject? settings) => (bool?)settings?["knockout_only"] == true;

        /// <summary>
        /// The stage of a REPLAY round (<c>tournament_rounds.stage</c>): matches of the round robin played again later
        /// (an imported round robin's Brill replays). Shown and scored in IMPs; no VPs, not ranked, not a knockout.
        /// </summary>
        public const string ReplayStage = "replay";

        /// <summary>
        /// Whether an event has no knockout at all (<c>robot_teams.qualifiers</c> = 0): it is complete when its round
        /// robin is. A missing setting is the default 8, not 0.
        /// </summary>
        public static bool IsRoundRobinOnly(System.Text.Json.Nodes.JsonObject? settings) => (int?)settings?["qualifiers"] == 0;

        /// <summary>
        /// The bracket's size for an event: its qualifiers, capped at the largest power of two the field
        /// fills (the site enforces both when the event is created; this is the same rule, for safety).
        /// </summary>
        public static int BracketSize(int qualifiers, int teams)
        {
            int size = 2;
            while (size * 2 <= Math.Min(qualifiers, teams)) size *= 2;
            return teams < 2 ? 0 : size;
        }

        /// <summary>A knockout-only event's bracket: every team, so the smallest power of two that holds the field.</summary>
        public static int FullBracketSize(int teams) => teams < 2 ? 0 : StageSize(teams);

        /// <summary>
        /// Who goes through: more IMPs; level on IMPs, the higher round-robin seed (the organiser's rule
        /// for this event; there is no play-off). Returns true when HOME wins.
        /// </summary>
        public static bool HomeWins(int homeImps, int awayImps, int homeSeed, int awaySeed)
            => homeImps != awayImps ? homeImps > awayImps : homeSeed <= awaySeed;
    }
}
