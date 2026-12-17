using System.Text;
using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>A Windows robot's daily trace files cut to a match's span, as the owner mail attaches them.</summary>
    public class TraceLogsTests
    {
        private static string Folder(params (string Day, string Text)[] files)
        {
            string dir = Path.Combine(Path.GetTempPath(), "tracelogs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            foreach (var (day, text) in files) File.WriteAllText(Path.Combine(dir, $"Trace-{day}.txt"), text, Encoding.Latin1);
            return dir;
        }

        private static DateTime Utc(string s) => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);

        [Fact]
        public void Lines_outside_the_span_are_left_out_and_untimed_lines_go_with_the_line_before()
        {
            string dir = Folder(("2026-11-25",
                "2026-11-25T19:00:00.1Z [Information] earlier match\nAI block of the earlier match\n" +
                "2026-11-25T19:33:56.0Z [Information] GetBid board 1\n==== North ====\nOurCard=ROBOBRIDGE\n" +
                "2026-11-25T20:21:00.5Z [Information] last play\n" +
                "2026-11-25T20:30:00.0Z [Information] next match\nits block\n"));
            try
            {
                var (text, why) = TraceLogs.Read(dir, Utc("2026-11-25T19:33:55Z"), Utc("2026-11-25T20:21:21Z"));
                Assert.Null(why);
                Assert.Equal("2026-11-25T19:33:56.0Z [Information] GetBid board 1\n==== North ====\nOurCard=ROBOBRIDGE\n" +
                             "2026-11-25T20:21:00.5Z [Information] last play\n", Encoding.Latin1.GetString(text!));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void A_match_over_midnight_reads_both_days_and_bytes_survive_unchanged()
        {
            string dir = Folder(("2026-11-25", "2026-11-25T23:59:00.0Z a\néÿ\x01\n"), ("2026-11-26", "2026-11-26T00:01:00.0Z b\n"));
            try
            {
                var (text, _) = TraceLogs.Read(dir, Utc("2026-11-25T23:30:00Z"), Utc("2026-11-26T00:10:00Z"));
                Assert.Equal("2026-11-25T23:59:00.0Z a\néÿ\x01\n2026-11-26T00:01:00.0Z b\n", Encoding.Latin1.GetString(text!));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void A_missing_folder_or_file_says_why()
        {
            Assert.Contains("not mounted", TraceLogs.Read("/no/such/dir", DateTime.UtcNow, DateTime.UtcNow).Why);
            string dir = Folder();
            try { Assert.Contains("no Trace file", TraceLogs.Read(dir, Utc("2026-11-25T10:00:00Z"), Utc("2026-11-25T11:00:00Z")).Why); }
            finally { Directory.Delete(dir, true); }
        }
    }
}
