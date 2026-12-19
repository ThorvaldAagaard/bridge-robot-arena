using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>The link to the match in the result mails (RequestMailer.SeeTheMatch).</summary>
    public class MailedMatchLinkTests
    {
        private static string Link(bool stream, string? publicUrl, string? publishUrl = "http://live-host:8098/")
            => RequestMailer.SeeTheMatch(new MatchJob { Id = "abc123", Stream = stream }, new MatchRunnerOptions { PublicUrl = publicUrl, PublishUrl = publishUrl });

        [Theory]
        [InlineData(true, "https://live.example.org/")]
        [InlineData(false, "https://live.example.org")]
        public void The_mail_links_to_the_match_itself_streamed_or_not(bool stream, string publicUrl)
            => Assert.Contains("  https://live.example.org/past/abc123/\n", Link(stream, publicUrl));

        [Fact]
        public void Without_a_live_page_there_is_no_link()
        {
            Assert.Equal("", Link(true, null));
            Assert.Equal("", Link(true, "https://live.example.org/", publishUrl: null));
        }
    }
}
