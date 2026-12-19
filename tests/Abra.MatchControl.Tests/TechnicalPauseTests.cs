using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// A match paused for a technical problem (SeatMatch --pause-on-failure): the line SeatMatch prints, the engine
    /// whose server it names (the one Match Control waits for), and how long each pause in a row waits.
    /// </summary>
    public class TechnicalPauseTests
    {
        private const string DownTwoLine =
            "  PAUSED (technical problem) on board 247: Open room: HTTP 502 from https://robot.example.net:8443/bid?hand=85.K8653.J9.J952&seat=N -- ";

        [Fact]
        public void Reads_the_pause_line()
        {
            var parsed = MatchRunner.ParseTechnicalPause(DownTwoLine);
            Assert.NotNull(parsed);
            Assert.Equal("247", parsed!.Value.Board);
            Assert.StartsWith("Open room: HTTP 502 from https://robot.example.net", parsed.Value.Reason);
        }

        [Theory]
        [InlineData("  PAUSED -- delete /data/x/pause to resume (Ctrl+C stops and keeps the boards played so far).")]
        [InlineData("  LIVE 605 - 473 over 246 of 400 boards, 0 void")]
        [InlineData("")]
        public void Other_lines_are_not_a_technical_pause(string line)
        {
            Assert.Null(MatchRunner.ParseTechnicalPause(line));
        }

        [Fact]
        public void The_reason_loses_the_query()
        {
            Assert.Equal("Open room: HTTP 502 from https://robot.example.net:8443/bid --",
                MatchRunner.Readable(MatchRunner.ParseTechnicalPause(DownTwoLine)!.Value.Reason));
        }

        [Fact]
        public void The_engine_at_fault_is_the_one_whose_url_the_reason_names()
        {
            var engines = new[]
            {
                new EngineDef { Name = "DownTwo", Url = "https://robot.example.net:8443" },
                new EngineDef { Name = "Lia", Url = "http://192.168.1.20:18651", ClosedUrl = "http://192.168.1.20:18652" },
            };
            Assert.Equal("DownTwo", MatchRunner.EngineAtFault(DownTwoLine, engines));
            Assert.Equal("Lia", MatchRunner.EngineAtFault("Closed room: no answer from http://192.168.1.20:18652/play?x=1 within 300 s", engines));
            Assert.Null(MatchRunner.EngineAtFault("Open room: the Closed room did not finish", engines));
        }

        [Fact]
        public void The_full_request_is_kept_for_the_owner_of_the_engine_at_fault_only()
        {
            var lia = new EngineDef { Name = "Lia", Url = "http://192.168.1.20:18651", ClosedUrl = "http://192.168.1.20:18652" };
            string reason = "Open room: HTTP 500 from http://192.168.1.20:18651/bid?hand=AK.Q.J&seat=N -- {} (retried once; the first attempt got: "
                          + "HTTP 500 from http://192.168.1.20:18651/bid?hand=AK.Q.J&seat=N -- {}) after http://192.168.1.20:18661/bid?hand=QJ.K.A&seat=E";
            Assert.Equal(new[] { "http://192.168.1.20:18651/bid?hand=AK.Q.J&seat=N" }, MatchRunner.RequestUrls(reason, lia));
            Assert.Equal(2, MatchRunner.RequestUrls(reason, null).Count);
            Assert.Empty(MatchRunner.RequestUrls("Open room: the Closed room did not finish", lia));
        }

        [Theory]
        [InlineData(1, 1)]
        [InlineData(2, 2)]
        [InlineData(3, 4)]
        [InlineData(5, 16)]
        [InlineData(6, 30)]
        [InlineData(20, 30)]
        public void Each_pause_in_a_row_waits_twice_as_long_up_to_half_an_hour(int streak, int minutes)
        {
            Assert.Equal(TimeSpan.FromMinutes(minutes), MatchRunner.TechnicalWait(streak));
        }

        [Fact]
        public void The_owner_is_mailed_by_the_name_engines_json_gives()
        {
            Assert.Equal(new[] { "\"Some Owner\" <owner@example.com>" }, RequestMailer.OwnerRecipients("Some Owner", new[] { "owner@example.com" }));
            Assert.Equal(new[] { "\"Bad Name\" <a@example.com>" }, RequestMailer.OwnerRecipients("Bad \"Name\"<>", new[] { "a@example.com" }));
            Assert.Equal(new[] { "a@example.com" }, RequestMailer.OwnerRecipients(null, new[] { "a@example.com" }));
            Assert.Equal(new[] { "a@example.com", "b@example.com" }, RequestMailer.OwnerRecipients("Two People", new[] { "a@example.com", "b@example.com" }));
        }

        private static EngineDef Owned(string name, string? emails)
            => new() { Name = name, Kind = "seatapi", System = "SAYC", Url = "http://h:1", OwnerEmail = emails };

        /// <summary>A robot with two owners' addresses got a result mail for each, besides the other robot's (2026-12-17).</summary>
        [Fact]
        public void Each_robot_gets_one_result_mail_to_all_its_owners()
        {
            var mails = RequestMailer.OwnerMails(new[] { Owned("Two", "a@example.com, b@example.com"), Owned("One", "c@example.com") });
            Assert.Equal(2, mails.Count);
            Assert.Equal(new[] { "a@example.com", "b@example.com" }, mails.Single(m => m.Owned.Single().Name == "Two").Addresses);
            Assert.Equal(new[] { "c@example.com" }, mails.Single(m => m.Owned.Single().Name == "One").Addresses);
        }

        [Fact]
        public void An_address_that_owns_both_robots_gets_one_mail()
        {
            var mails = RequestMailer.OwnerMails(new[] { Owned("Home", "a@example.com"), Owned("Away", "a@example.com"), Owned("None", null) });
            var mail = Assert.Single(mails);
            Assert.Equal(new[] { "Home", "Away" }, mail.Owned.Select(e => e.Name));
        }

        [Fact]
        public void The_mail_waits_until_the_run_of_pauses_has_lasted_the_grace()
        {
            var since = new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);
            var job = new MatchJob
            {
                State = MatchState.Running,
                Paused = true,
                // the third pause of a run that began at 10:00
                Technical = new TechnicalPause { Board = "3", AtUtc = since.AddMinutes(4), SinceUtc = since, Streak = 3 },
            };
            Assert.False(MatchRunner.TechnicalMailDue(job, since.AddMinutes(1)));    // a passing 502: back at the first resume
            Assert.True(MatchRunner.TechnicalMailDue(job, since + MatchRunner.TechnicalMailGrace));

            job.Paused = false;   // resumed meanwhile: nothing to mail
            Assert.False(MatchRunner.TechnicalMailDue(job, since.AddHours(1)));

            // a pause saved before SinceUtc existed counts from its own time
            var old = new TechnicalPause { AtUtc = since };
            Assert.Equal(since, old.RunSinceUtc);
        }
    }
}
