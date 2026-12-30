using Abra.Pbn;

namespace Abra.SeatMatch.Tests
{
    /// <summary>A played match read from a BBO Vugraph file or a PBN (PlayedMatch), and shown again (MatchReplay).</summary>
    public class PlayedMatchTests
    {
        // Each hand is one suit, so the play is easy to follow: S spades, W hearts, N diamonds, E clubs.
        private const string Hands = "SAKQJT98765432HDC,SHAKQJT98765432DC,SHDAKQJT98765432C,SHDCAKQJT98765432";
        private const string Vg = "vg|Test Cup,Final,I,1,2,Reds,10,Blues,4.5|";
        private const string Names = "pn|S1,W1,N1,E1,S2,W2,N2,E2|";

        private static string Lin(string results, string boards, string vg = Vg) => $"{vg}rs|{results}|{Names}pg||\r\n{boards}";
        private static string Table(string id, string rest) => $"qx|{id}|st||md|3{Hands}|sv|o|{rest}pg||\r\n";
        // North deals: 1D, pass, 7S by South; West leads a heart, South ruffs and claims.
        private const string Grand = "mb|1D|mb|p|mb|7S!|an|solid|mb|p|mb|p|mb|p|pc|hA|pc|d2|pc|c2|pc|s2|pg||mc|13|";

        [Fact]
        public void Reads_a_vugraph_file()
        {
            var m = PlayedMatch.Read(Lin("7SS=,7SSx-1", Table("o1", Grand) + Table("c1", "mb|p|mb|p|mb|1S|mb|p|mb|7S|mb|d|mb|p|mb|p|mb|p|pc|hA|mc|12|")));
            Assert.Equal(("Test Cup - Final", "Reds", "Blues", 10m, 4.5m), (m.Title, m.Home, m.Away, m.CarryHome, m.CarryAway));
            Assert.False(m.Timed);
            var b = Assert.Single(m.Boards);
            Assert.Equal((PbnPlayer.N, PbnVulnerability.None), (b.Dealer, b.Vulnerable));
            Assert.Equal("S1", b.Open.Names[PbnPlayer.S]);
            Assert.Equal("E2", b.Closed.Names[PbnPlayer.E]);
            Assert.Equal((13, 1510), (b.Open.Tricks, b.Open.NsScore));
            Assert.Equal("solid", b.Open.Calls[2].Explanation);
            Assert.Equal(new[] { PbnPlayer.W, PbnPlayer.N, PbnPlayer.E, PbnPlayer.S }, b.Open.Cards.Select(c => c.Seat));
            Assert.Equal((12, -100), (b.Closed.Tricks, b.Closed.NsScore));
            Assert.True(b.Closed.Contract!.IsDoubled);
        }

        [Fact]
        public void A_table_with_only_a_result_is_enough()
        {
            var b = Assert.Single(PlayedMatch.Read(Lin("7SS=,4HW-2", Table("o1", Grand))).Boards);
            Assert.Empty(b.Closed.Calls);
            Assert.Equal((8, 100), (b.Closed.Tricks, b.Closed.NsScore));
            Assert.Equal("W2", b.Closed.Names[PbnPlayer.W]);
        }

        [Fact]
        public void What_does_not_hold_is_left_out_with_the_reason()
        {
            string wrongCard = Table("o2", "mb|1D|mb|p|mb|p|mb|p|pc|sA|mc|7|");   // East leads, and has no spade
            var m = PlayedMatch.Read(Lin("7SS=,7SS=,1DN=,1DN=", Table("o1", Grand) + wrongCard));
            Assert.Single(m.Boards);
            Assert.Contains("Board 2: Open room: E does not have SA", Assert.Single(m.LeftOut));
        }

        [Fact]
        public void A_pairs_event_and_a_strange_file_are_refused()
        {
            Assert.Contains("one table", Assert.Throws<FormatException>(() => PlayedMatch.Read(Lin("7SS=,", Table("o1", Grand)))).Message);
            Assert.Contains("neither", Assert.Throws<FormatException>(() => PlayedMatch.Read("hello")).Message);
        }

        private const string TimedPbn = """
            [Event "Abra.SeatMatch"]
            [Board "1"]
            [Room "Open"]
            [HomeTeam "Reds"]
            [VisitTeam "Blues"]
            [Dealer "N"]
            [Vulnerable "None"]
            [Deal "N:..AKQJT98765432. ...AKQJT98765432 AKQJT98765432... .AKQJT98765432.."]
            [Declarer "S"]
            [Contract "7S"]
            [Result "13"]
            [Auction "N"]
            1D Pass 7S =1= Pass
            Pass Pass
            [Note "1:solid"]
            [Play "W"]
            HA D2 C2 S2
            - - - SA
            *
            % Times v2 (seconds with tenths; dummy's cards are declarer's time)
            [AuctionTimeTable "Time"]
            0.2
            0.1
            ?
            0.1
            0.1
            0.1
            [PlayTimeTable "Time"]
            0.3
            0.1
            0.1
            0.1
            -
            -
            -
            0.2

            """;

        private static string Both(string open) => open + open.Replace("\"Open\"", "\"Closed\"");

        [Fact]
        public void Reads_a_pbn_with_its_times()
        {
            var m = PlayedMatch.Read(Both(TimedPbn));
            Assert.True(m.Timed);
            var r = Assert.Single(m.Boards).Closed;
            Assert.Equal(new double?[] { 0.2, 0.1, null, 0.1, 0.1, 0.1 }, r.Calls.Select(c => c.Seconds));
            Assert.Equal("solid", r.Calls[2].Explanation);
            // South won the first trick and led to the second.
            Assert.Equal((PbnPlayer.S, "SA", 0.2), (r.Cards[4].Seat, r.Cards[4].Card.ToString(), r.Cards[4].Seconds));
        }

        /// <summary>The viewers of a match held for a robot are told which, and never its address (2026-12-30).</summary>
        [Fact]
        public void A_technical_pause_names_the_robot_and_not_its_address()
        {
            TeamSpec Team(string name, string url) => new() { Name = name, Kind = SeatRobotKind.SeatApi, BaseUrl = url };
            var sid = Team("Sid", "http://one:80/seat/");
            var lundi = Team("Lundi", "http://two") with { PlayBaseUrl = "http://cards" };
            Assert.Equal("Sid", TeamSpec.AtFault("HTTP 502 from http://one:80/seat/bid", sid, lundi));
            Assert.Equal("Lundi", TeamSpec.AtFault("HTTP 502 from http://cards/play", sid, lundi));
            Assert.Equal("", TeamSpec.AtFault("no answer", sid, lundi));
            Assert.Equal("", TeamSpec.AtFault("http://one:80/seat/bid", sid, sid with { Name = "Sid 2" }));

            using var watch = new MatchWatchServer(null, null, "Sid", "Lundi", 1, true);
            watch.SetPaused(true, "Sid");
            Assert.Contains("\"pausedTechnical\":\"Sid\"", watch.Snapshot);
            watch.SetPaused(false);
            Assert.DoesNotContain("\"pausedTechnical\":\"", watch.Snapshot);
        }

        [Fact]
        public async Task Shows_the_match_in_its_own_time_and_writes_it_again()
        {
            string dir = Directory.CreateTempSubdirectory("abra-replay-").FullName;
            try
            {
                var m = PlayedMatch.Read(Both(TimedPbn));
                var o = new MatchReplay.Options { Out = Path.Combine(dir, "shown.pbn") };
                // A slow pace: only the one call without a time may follow it, and the result, which is held ten times as long.
                using var watch = new MatchWatchServer(null, null, m.Home, m.Away, 1, true) { PaceMs = 100 };
                watch.SetRecorded(m.Timed);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await MatchReplay.ShowAsync(m, o, (0, 0), null, watch, () => false);
                Assert.InRange(clock.Elapsed.TotalSeconds, 1.4 + 0.09 + 1.0, 8);
                Assert.Contains("\"recorded\":true", watch.Snapshot);
                Assert.Contains("\"boardsDone\":1", watch.Snapshot);

                var again = PlayedMatch.Read(File.ReadAllText(o.Out));
                Assert.Equal(m.Boards[0].Open.Calls, again.Boards[0].Open.Calls);
                Assert.Equal(m.Boards[0].Open.Cards, again.Boards[0].Open.Cards);
                Assert.Equal(m.Boards[0].Open.NsScore, again.Boards[0].Open.NsScore);
                // What a stopped match carries on from.
                Assert.True(ResumedMatch.Load(o.Out, null, "Reds", "Blues", true).IsCarried("1"));
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
