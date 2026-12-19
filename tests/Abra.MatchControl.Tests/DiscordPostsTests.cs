using System.Text.Json;
using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>When a match is posted on Discord and what the post says (DiscordPosts).</summary>
    public class DiscordPostsTests
    {
        private const string Live = "http://livehost:8098/";
        private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        private static readonly string[] Started = ["start"];

        private static MatchJob Job(MatchState state = MatchState.Running, bool stream = true) => new()
        {
            Id = "m1", Home = "BEN", Away = "Lia", Title = "BEN v Lia", Boards = 32, State = state, Stream = stream,
            HomeImps = 45, AwayImps = 30, Played = 32, EndedUtc = Now.AddMinutes(-1),
        };

        private static string? Due(MatchJob job, params string[] posted) => DiscordPosts.Due(job, posted, Live, Now);

        [Fact]
        public void A_streamed_match_is_posted_when_it_runs_and_only_once()
        {
            Assert.Null(Due(Job(MatchState.Queued)));
            Assert.Equal("start", Due(Job()));
            Assert.Null(Due(Job(), Started));
            Assert.Null(DiscordPosts.Due(Job(), [], "", Now));   // no live page
        }

        [Fact]
        public void A_match_off_the_stream_is_posted_only_once_it_goes_on_air()
        {
            var job = Job(stream: false);
            Assert.Null(Due(job));
            job.OnAir = true;
            Assert.Equal("start", Due(job));
        }

        [Fact]
        public void A_requested_match_is_posted_off_the_page_too_without_a_link_to_it()
        {
            var job = Job(stream: false);
            job.Requested = true;
            Assert.Equal("start", Due(job));
            string start = JsonSerializer.Serialize(DiscordPosts.Compose(job, "start", new MatchRunnerOptions { PublicUrl = "https://live.example/" }));
            Assert.Contains("Started: BEN v Lia", start);
            Assert.DoesNotContain("https://live.example/", start);
        }

        [Fact]
        public void The_result_follows_a_posted_start_also_when_the_match_left_the_page()
        {
            Assert.Null(Due(Job(MatchState.Finished)));
            Assert.Equal("result:0", Due(Job(MatchState.Finished, stream: false), Started));
            Assert.Null(Due(Job(MatchState.Finished), "start", "result:0"));
        }

        [Fact]
        public void No_result_for_a_stopped_void_or_old_match()
        {
            Assert.Null(Due(Job(MatchState.Cancelled), Started));
            var empty = Job(MatchState.Finished);
            empty.Played = 0;
            Assert.Null(Due(empty, Started));
            var old = Job(MatchState.Finished);
            old.EndedUtc = Now.AddDays(-1);
            Assert.Null(Due(old, Started));
        }

        [Fact]
        public void A_continued_match_that_finishes_again_has_a_new_result()
        {
            var job = Job(MatchState.Finished);
            job.Continued = 1;
            Assert.Equal("result:1", Due(job, "start", "result:0"));
        }

        [Fact]
        public void The_posts_link_to_the_live_page_and_the_past_match_and_mention_nobody()
        {
            var options = new MatchRunnerOptions { PublicUrl = "https://live.example/" };
            string start = JsonSerializer.Serialize(DiscordPosts.Compose(Job(), "start", options));
            Assert.Contains("Live now: BEN v Lia", start);
            Assert.Contains("\"url\":\"https://live.example/past/m1/\"", start);   // the live page shows another match when this one is paused
            Assert.Contains("\"parse\":[]", start);

            string result = JsonSerializer.Serialize(DiscordPosts.Compose(Job(MatchState.Finished), "result:0", options));
            Assert.Contains("BEN 45 - 30 Lia", result);
            Assert.Contains("https://live.example/past/m1/", result);
        }

        [Fact]
        public void A_title_cannot_carry_markdown()
            => Assert.Equal(@"\[x\](http://a) \*b\*", DiscordPosts.Plain("[x](http://a) *b*"));

        [Fact]
        public void Only_a_discord_webhook_is_accepted()
        {
            Assert.True(DiscordPosts.IsWebhook("https://discord.com/api/webhooks/123/abc_DEF-1"));
            Assert.False(DiscordPosts.IsWebhook("https://example.com/api/webhooks/123/abc"));
        }
    }
}
