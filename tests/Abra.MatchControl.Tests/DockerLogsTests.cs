using System.Text;
using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>Docker's multiplexed log stream (a container without a TTY), as DockerLogs reads it.</summary>
    public class DockerLogsTests
    {
        private static byte[] Frame(byte stream, string text)
        {
            var payload = Encoding.UTF8.GetBytes(text);
            int n = payload.Length;
            return new byte[] { stream, 0, 0, 0, (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n }.Concat(payload).ToArray();
        }

        [Fact]
        public void Stdout_and_stderr_frames_are_joined_in_order()
        {
            var bytes = Frame(1, "bid 1S\n").Concat(Frame(2, "warn: slow\n")).Concat(Frame(1, "play SA\n")).ToArray();
            Assert.True(DockerLogs.LooksMultiplexed(bytes));
            Assert.Equal("bid 1S\nwarn: slow\nplay SA\n", DockerLogs.Demultiplex(bytes));
        }

        [Fact]
        public void A_frame_cut_by_the_size_cap_keeps_what_is_there()
        {
            var bytes = Frame(1, "first\n").Concat(Frame(1, "second line\n")).ToArray()[..^5];
            Assert.Equal("first\nsecond ", DockerLogs.Demultiplex(bytes));
        }

        [Fact]
        public void Health_checks_are_left_out_and_the_application_kept()
        {
            string log = string.Join("\n",
                "2026-11-24T01:25:17.374Z Request took 0.01 seconds",
                "2026-11-24T01:25:17.374Z Available memory after request: 18983.91 MB",
                "2026-11-24T01:25:17.375Z 127.0.0.1 - - [2026-11-24 01:25:17] \"GET /bid?user=healthcheck&dealer=N&seat=N HTTP/1.1\" 200 264 0.014587",
                "2026-11-24T01:25:20.100Z Loading model for 21GF",
                "2026-11-24T01:25:21.000Z Request took 2.40 seconds",
                "2026-11-24T01:25:21.001Z 172.18.0.5 - - [2026-11-24 01:25:21] \"GET /bid?user=SeatMatch&seat=E HTTP/1.1\" 200 300 2.4",
                "2026-11-24T01:25:32.277Z 127.0.0.1 - - [24/Nov/2026:01:25:32 +0000] \"GET /health HTTP/1.1\" 200 110 \"-\" \"Python-urllib/3.12\"",
                "");
            var (text, dropped) = DockerLogs.WithoutHealthChecks(log);
            Assert.Equal(4, dropped);
            Assert.Equal(string.Join("\n",
                "2026-11-24T01:25:20.100Z Loading model for 21GF",
                "2026-11-24T01:25:21.000Z Request took 2.40 seconds",
                "2026-11-24T01:25:21.001Z 172.18.0.5 - - [2026-11-24 01:25:21] \"GET /bid?user=SeatMatch&seat=E HTTP/1.1\" 200 300 2.4",
                ""), text);
        }

        [Fact]
        public void A_log_of_health_checks_only_is_empty()
            => Assert.Equal("", DockerLogs.WithoutHealthChecks("t GET \"GET /health HTTP/1.1\" 200\nt \"GET /health HTTP/1.1\" 200\n").Text);

        [Fact]
        public void Plain_text_is_not_taken_for_frames()
            => Assert.False(DockerLogs.LooksMultiplexed(Encoding.UTF8.GetBytes("2026-11-24T06:00:00Z hello")));
    }
}
