using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>The knockout's fixed bracket and its winner rule (Knockout.cs).</summary>
    public class KnockoutTests
    {
        private static List<KnockoutTeam> Seeds(params int[] seeds) => seeds.Select(s => new KnockoutTeam($"t{s}", s)).ToList();

        private static string Show(IEnumerable<KnockoutPairing> pairs) => string.Join(" ", pairs.Select(p => $"{p.Home.Seed}v{p.Away.Seed}"));

        [Fact]
        public void Eight_teams_play_1v8_4v5_2v7_3v6()
        {
            Assert.Equal("1v8 4v5 2v7 3v6", Show(Knockout.Pair(Seeds(1, 2, 3, 4, 5, 6, 7, 8), 8)));
        }

        [Fact]
        public void Four_teams_play_1v4_2v3()
        {
            Assert.Equal("1v4 2v3", Show(Knockout.Pair(Seeds(1, 2, 3, 4), 4)));
        }

        [Fact]
        public void The_bracket_is_fixed_not_reseeded()
        {
            // Quarter-final winners 1, 5 (beat 4), 7 (beat 2) and 3: the 1v8 winner meets the 4v5 winner.
            Assert.Equal("1v5 3v7", Show(Knockout.Pair(Seeds(1, 5, 7, 3), 8)));
            // Without upsets it is 1v4 and 2v3, and 1 and 2 can only meet in the final.
            Assert.Equal("1v4 2v3", Show(Knockout.Pair(Seeds(4, 3, 2, 1), 8)));
            Assert.Equal("1v2", Show(Knockout.Pair(Seeds(2, 1), 8)));
        }

        [Fact]
        public void Sixteen_keep_the_top_two_apart_until_the_final()
        {
            var order = Knockout.SeedOrder(16);
            Assert.Equal(new[] { 1, 16, 8, 9, 4, 13, 5, 12, 2, 15, 7, 10, 3, 14, 6, 11 }, order);
        }

        [Fact]
        public void Stage_names_match_the_events_board_keys()
        {
            Assert.Equal("final", Knockout.StageName(2));
            Assert.Equal("semifinal", Knockout.StageName(4));
            Assert.Equal("quarterfinal", Knockout.StageName(8));
            Assert.Equal("round_of_16", Knockout.StageName(16));
            Assert.Equal("knockout", Knockout.RoundType("quarterfinal"));
            Assert.Equal("final", Knockout.RoundType("final"));
        }

        [Fact]
        public void A_tie_goes_to_the_higher_seed()
        {
            Assert.True(Knockout.HomeWins(40, 40, 1, 8));
            Assert.False(Knockout.HomeWins(40, 40, 6, 3));
            Assert.False(Knockout.HomeWins(39, 40, 1, 8));
        }

        [Fact]
        public void Bracket_size_is_the_qualifiers_capped_by_the_field()
        {
            Assert.Equal(8, Knockout.BracketSize(8, 8));
            Assert.Equal(4, Knockout.BracketSize(8, 7));
            Assert.Equal(4, Knockout.BracketSize(4, 10));
        }
        // a knockout-only event with a field that does not fill its bracket.
        [Fact]
        public void Twenty_five_teams_give_the_top_seven_a_bye_in_a_round_of_32()
        {
            Assert.Equal(32, Knockout.FullBracketSize(25));
            Assert.Equal("round_of_32", Knockout.StageName(Knockout.StageSize(25)));
            var (pairs, byes) = Knockout.PairStage(Seeds(Enumerable.Range(1, 25).ToArray()), 32);
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7 }, byes.Select(b => b.Seed).OrderBy(s => s));
            Assert.Equal(9, pairs.Count);
            // Seed 1's bye sits beside 16v17, so seed 1 meets that winner in the Round of 16.
            Assert.Equal("16v17", Show(pairs.Take(1)));
            Assert.Equal(new[] { 8, 9, 10, 11, 12, 13, 14, 15, 16 }, pairs.Select(p => p.Home.Seed).OrderBy(s => s));
            Assert.All(pairs, p => Assert.Equal(33, p.Home.Seed + p.Away.Seed));
        }

        [Fact]
        public void After_the_byes_the_round_of_16_pairs_by_bracket_slot()
        {
            // Seeds 1-7 had byes; the Round of 32 went to the higher seed everywhere but 17 beat 16.
            var entrants = Seeds(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 17);
            var (pairs, byes) = Knockout.PairStage(entrants, 32);
            Assert.Empty(byes);
            Assert.Equal("1v17 8v9 4v13 5v12 2v15 7v10 3v14 6v11", Show(pairs));
        }

        [Fact]
        public void A_full_field_has_no_byes()
        {
            var (pairs, byes) = Knockout.PairStage(Seeds(1, 2, 3, 4, 5, 6, 7, 8), 8);
            Assert.Empty(byes);
            Assert.Equal("1v8 4v5 2v7 3v6", Show(pairs));
            Assert.Throws<ArgumentException>(() => Knockout.Pair(Seeds(1, 2, 3), 4));
        }



        [Fact]
        public void Stages_are_named_as_the_site_names_them()
        {
            Assert.Equal("Quarter-final", Knockout.DisplayName("quarterfinal"));
            Assert.Equal("Semi-final", Knockout.DisplayName("semifinal"));
            Assert.Equal("Final", Knockout.DisplayName("final"));
            Assert.Equal("Round of 16", Knockout.DisplayName("round_of_16"));
        }

        // a streamed tournament match's live page links to the tournament on the site.
        [Fact]
        public void A_knockout_match_links_to_the_matches_tab()
        {
            var job = new MatchJob { TournamentId = "abc", TournamentStage = "semifinal" };
            var link = MatchRunner.TournamentLink(job, "https://site.example/");
            Assert.Equal("https://site.example/#tournament?tournamentId=abc&tab=matches", link?.Url);
            Assert.Equal("Knockout standings", link?.Text);
        }

        [Fact]
        public void A_round_robin_match_links_to_the_standings()
        {
            var job = new MatchJob { TournamentId = "abc", TournamentStage = "round_robin" };
            Assert.Equal("https://site.example/#tournament?tournamentId=abc", MatchRunner.TournamentLink(job, "https://site.example")?.Url);
            // A job queued before the stage was recorded: the standings too.
            Assert.Equal("https://site.example/#tournament?tournamentId=abc", MatchRunner.TournamentLink(new MatchJob { TournamentId = "abc" }, "https://site.example")?.Url);
        }

        [Fact]
        public void No_link_without_a_tournament_or_a_site()
        {
            Assert.Null(MatchRunner.TournamentLink(new MatchJob(), "https://site.example/"));
            Assert.Null(MatchRunner.TournamentLink(new MatchJob { TournamentId = "abc", TournamentStage = "final" }, ""));
        }
    }
}
