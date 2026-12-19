namespace Abra.SeatMatch.Tests
{
    /// <summary>Without --first a match gets its own boards, and a match that is carried on keeps the ones it had.</summary>
    public class FirstDealTests
    {
        [Fact]
        public void A_random_start_is_another_one_each_time()
        {
            var starts = Enumerable.Range(0, 50).Select(_ => Program.RandomFirst()).ToList();
            Assert.All(starts, n => Assert.InRange(n, 1, int.MaxValue - 100_000));
            Assert.True(starts.Distinct().Count() > 45);
        }

        [Fact]
        public void A_stopped_match_tells_its_first_deal()
        {
            string file = Path.GetTempFileName();
            try
            {
                // Its first boards may be missing: void ones are played again.
                File.WriteAllText(file, "% PBN 2.1\r\n[Event \"Abra.SeatMatch\"]\r\n[Board \"3\"]\r\n% BoardNumber 1000002\r\n[Room \"Open\"]\r\n");
                Assert.Equal(1_000_000, Program.FirstDealOf(file));
                File.WriteAllText(file, "[Event \"x\"]\n[Board \"3\"]\n");   // boards from a file
                Assert.Null(Program.FirstDealOf(file));
            }
            finally { File.Delete(file); }
        }
    }
}
