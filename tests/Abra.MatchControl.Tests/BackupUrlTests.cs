using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// engines.json "backupUrl": a match started with "Use backup servers" plays the engine there; every other
    /// match plays its url. BBAZBridge, 2026-12-03: our container bba-zbridge, with zbridge.club as the backup.
    /// </summary>
    public class BackupUrlTests
    {
        private static readonly EngineDef Bba = new()
        {
            Name = "BBAZBridge", Kind = "seatapi", System = "BBAZBridge",
            Url = "http://bba-zbridge:4000/brill/bba/team", BackupUrl = "https://zbridge.club/brill/bba/team",
        };

        [Fact]
        public void Match_plays_url()
        {
            var e = Bba.For(new MatchJob { Home = "BBAZBridge", Away = "Brill" });
            Assert.Same(Bba, e);
            Assert.True(e.IsHostedHere);
        }

        [Fact]
        public void Backup_match_plays_backup_url_and_keeps_the_rest()
        {
            var e = Bba.For(new MatchJob { Home = "BBAZBridge", Away = "Brill", UseBackup = true });
            Assert.Equal("https://zbridge.club/brill/bba/team", e.Url);
            Assert.Equal("BBAZBridge", e.Name);
            Assert.Equal("BBAZBridge", e.System);
            Assert.False(e.IsHostedHere);
            Assert.Equal("http://bba-zbridge:4000/brill/bba/team", Bba.Url);   // the catalog's entry is untouched
            Assert.Contains("https://zbridge.club/brill/bba/team", TeamArguments.For("home", e, Bba));
        }

        [Fact]
        public void Backup_match_without_backup_url_plays_url()
        {
            var plain = new EngineDef { Name = "Rusty", Kind = "seatapi", System = "Rusty", Url = "https://rusty.example/" };
            Assert.Same(plain, plain.For(new MatchJob { UseBackup = true }));
        }

        [Fact]
        public void Health_check_is_the_url_only()
            => Assert.Equal(new[] { "http://bba-zbridge:4000/brill/bba/team" }, EngineHealth.UrlsOf(Bba));
    }
}
