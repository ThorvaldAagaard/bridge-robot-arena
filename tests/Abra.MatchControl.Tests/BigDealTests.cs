using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// BigDeal is called exactly as Hans van Staveren's SquareDeal calls it. The reference is a real, published
    /// event: the World Bridge Games 2024 (Buenos Aires) files in the BigDeal repository -- WBG2024.sqd (DV
    /// 43275.91) and WBG2024.sqk, whose key 1,1 dealt Open Round Robin 1.
    /// </summary>
    public class BigDealTests
    {
        // WBG2024.sqk line 1,1 (published after the event) and WBG2024.sqd's DV, exactly as written there.
        private const string WbgKey = "hrzkVbQb9F0QhgIYEwfBUwKjNHDoGZXMYxVBbJZaWXnJf233CI5MJo7buhPR";
        private const string WbgDv = "43275.91";

        [Fact]
        public void Arguments_are_squaredeals()
        {
            var args = BigDeal.Arguments(WbgKey, "1-16", "OPRR01", WbgDv);
            // The key split at int(len/2), the DV base64-encoded with NO newline, then "original".
            Assert.Equal(new[] { "-W", "hrzkVbQb9F0QhgIYEwfBUwKjNHDoGZ", "-e", "XMYxVBbJZaWXnJf233CI5MJo7buhPRNDMyNzUuOTE=original",
                                 "-p", "OPRR01", "-n", "1-16", "-f", "pbn" }, args);
        }

        [Fact]
        public void Reserve_and_session_follow_the_dv()
        {
            var args = BigDeal.Arguments("abcdefghijklmnopqrst", "1-8", "x", reserve: true, session: 3);
            Assert.Equal("klmnopqrstreserveses3", args[3]);
            Assert.Equal("abcdefghij", args[1]);
        }

        [Theory]
        [InlineData("ab", null)]
        [InlineData("Brill-v-BEN_2026", null)]
        [InlineData("a", "A seed is 2-60 characters.")]
        [InlineData("has space", "A seed holds only letters, digits, '-' and '_'.")]
        [InlineData("semi;colon", "A seed holds only letters, digits, '-' and '_'.")]
        public void Seeds_are_checked(string seed, string? error) => Assert.Equal(error, BigDeal.CheckSeed(seed));

        [Fact]
        public void New_keys_are_squaredeal_size_and_differ()
        {
            string a = BigDeal.NewKey(), b = BigDeal.NewKey();
            Assert.Equal(60, a.Length);
            Assert.Null(BigDeal.CheckSeed(a));
            Assert.NotEqual(a, b);
        }

        [Fact]
        public void Seed_is_read_back_from_the_header()
        {
            string pbn = BigDeal.Header("Seed-42", BigDeal.Arguments("Seed-42", "1-4", "deals")) + "[Event \"\"]\r\n";
            Assert.Equal("Seed-42", BigDeal.SeedOf(pbn));
            Assert.Null(BigDeal.SeedOf("[Event \"\"]\r\n"));
        }

        /// <summary>
        /// The real dealer re-deals WBG 2024 Open Round Robin 1 -- the boards that were played -- and a seed
        /// deals the same boards twice, and other boards as another session. Needs bigdealx: BIGDEAL_EXE, the
        /// BigDeal checkout's Windows binary, or the container's /usr/local/bin/bigdealx.
        /// </summary>
        [BigDealFact]
        public async Task Real_dealer_reproduces_wbg_2024()
        {
            string exe = FindBigDealx();
            string work = Path.Combine(Path.GetTempPath(), "abra-bigdeal-tests");
            Directory.CreateDirectory(work);

            string wbg = await BigDeal.DealAsync(exe, work, WbgKey, 16, delayedValue: WbgDv);
            var deals = Deals(wbg);
            Assert.Equal(16, deals.Count);
            Assert.Equal("N:AJ65.K82.AK8.J75 8.AQT75.QJT4.Q64 KT2..96532.KT983 Q9743.J9643.7.A2", deals[0]);
            Assert.Equal("N:973.987.KQJ432.2 AKJ6542.A5.A8.85 QT.KQT642.6.AQT6 8.J3.T975.KJ9743", deals[15]);
            Assert.Equal(WbgKey, BigDeal.SeedOf(wbg));

            string once = await BigDeal.DealAsync(exe, work, "abcdefghijklmnopqrst", 2);
            string again = await BigDeal.DealAsync(exe, work, "abcdefghijklmnopqrst", 2);
            string set2 = await BigDeal.DealAsync(exe, work, "abcdefghijklmnopqrst", 2, session: 2);
            Assert.Equal("N:K97.AT75.87532.K 842.KJ986.A9.AT7 A.Q2.KQJT64.9543 QJT653.43..QJ862", Deals(once)[0]);
            Assert.Equal(Deals(once), Deals(again));
            Assert.Equal("N:KJ.KJ92.KQ.AKJT2 432.AQT65.AT42.8 AT5.873.J9873.Q7 Q9876.4.65.96543", Deals(set2)[0]);
        }

        /// <summary>
        /// A secret event: the key is made once, kept as SquareDeal's .sqk with its SHA-256 in the .sqd, never
        /// written into a dealt file, and each round is its own set, dealt once and kept. A test event's known
        /// seed deals the same boards anywhere, and says so in the file.
        /// </summary>
        [BigDealFact]
        public async Task Tournament_rounds_are_dealt_from_a_kept_secret_key()
        {
            string data = Path.Combine(Path.GetTempPath(), "abra-tournament-deals-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var deals = new TournamentDeals(new MatchRunnerOptions { DataDir = data, BigDeal = FindBigDealx() });
                string id = Guid.NewGuid().ToString();
                var secret = new System.Text.Json.Nodes.JsonObject { ["deals"] = "bigdeal" };
                Assert.True(TournamentDeals.IsBigDeal(secret));
                Assert.False(TournamentDeals.IsBigDeal(new System.Text.Json.Nodes.JsonObject { ["first_deal"] = 5 }));

                var r1 = await deals.RoundAsync(id, "Test Event", secret, 1, "round_robin", 4, CancellationToken.None);
                var r2 = await deals.RoundAsync(id, "Test Event", secret, 2, "round_robin", 4, CancellationToken.None);
                var r1Again = await deals.RoundAsync(id, "Test Event", secret, 1, "round_robin", 4, CancellationToken.None);
                Assert.Equal(Path.Combine("tournaments", id, "round-1.pbn"), r1.BoardsFile);
                Assert.Equal(4, Deals(r1.Pbn).Count);
                Assert.NotEqual(Deals(r1.Pbn), Deals(r2.Pbn));
                Assert.Equal(r1.Pbn, r1Again.Pbn);

                // Same boards every round: round 5 of the round robin reads round 1's file; a knockout stage does not.
                var same = new System.Text.Json.Nodes.JsonObject { ["deals"] = "bigdeal", ["same_deals"] = true };
                var s5 = await deals.RoundAsync(id, "Test Event", same, 5, "round_robin", 4, CancellationToken.None);
                Assert.Equal(r1.BoardsFile, s5.BoardsFile);
                Assert.Equal(r1.Pbn, s5.Pbn);
                var ko = await deals.RoundAsync(id, "Test Event", same, 6, "final", 4, CancellationToken.None);
                Assert.NotEqual(Deals(r1.Pbn), Deals(ko.Pbn));

                string dir = Path.Combine(data, "tournaments", id);
                byte[] sqk = File.ReadAllBytes(Path.Combine(dir, "tournament.sqk"));
                string key = System.Text.Encoding.ASCII.GetString(sqk).Trim()[4..];
                Assert.Equal(60, key.Length);
                string kh = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sqk)).ToLowerInvariant();
                Assert.Contains($"KH {kh}", File.ReadAllText(Path.Combine(dir, "tournament.sqd")));
                Assert.DoesNotContain(key, r1.Pbn);
                Assert.Null(BigDeal.SeedOf(r1.Pbn));

                // The kept key deals round 1 again exactly as SquareDeal's session 1 of phase 1,0 would.
                string redealt = await BigDeal.DealAsync(FindBigDealx(), data, key, 4, session: 1);
                Assert.Equal(Deals(r1.Pbn), Deals(redealt));

                var known = new System.Text.Json.Nodes.JsonObject { ["deals"] = "bigdeal", ["seed"] = "TestEvent-1" };
                var k1 = await deals.RoundAsync(Guid.NewGuid().ToString(), "Known", known, 1, "round_robin", 4, CancellationToken.None);
                Assert.Equal("TestEvent-1", BigDeal.SeedOf(k1.Pbn));
                Assert.Equal(Deals(await BigDeal.DealAsync(FindBigDealx(), data, "TestEvent-1", 4, session: 1)), Deals(k1.Pbn));
            }
            finally
            {
                try { Directory.Delete(data, recursive: true); } catch (IOException) { }
            }
        }

        private static List<string> Deals(string pbn) => pbn.Split('\n')
            .Where(l => l.StartsWith("[Deal \"", StringComparison.Ordinal))
            .Select(l => l.Trim()[7..^2]).ToList();

        private static string? BigDealx => new[] { Environment.GetEnvironmentVariable("BIGDEAL_EXE"), "/usr/local/bin/bigdealx" }
            .FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));

        private static string FindBigDealx() => BigDealx!;

        /// <summary>A test that runs the real bigdealx: skipped, and said so, on a computer without one.</summary>
        private sealed class BigDealFactAttribute : FactAttribute
        {
            public BigDealFactAttribute()
            {
                if (BigDealx == null) Skip = "Needs bigdealx: set BIGDEAL_EXE to one built from github.com/hansvanstaveren/BigDeal.";
            }
        }
    }
}
