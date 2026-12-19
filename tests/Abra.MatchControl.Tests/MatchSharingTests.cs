using System.IO.Compression;
using System.Net;
using Abra.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>What leaves ABRA when a match is shared, and when it is sent by itself.</summary>
    public sealed class MatchSharingTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-sharing").FullName;
        private readonly Server _server = new();
        private readonly List<MatchJob> _jobs = new();

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        private static string Room(string room, string note) => $"""
            [Event "Secret cup"]
            [Site "http://192.168.1.2:9101 / https://robot.example.org"]
            [Date "2026.12.17"]
            [Tournament "Secret cup"]
            [Stage "Final"]
            [Board "1"]
            [Room "{room}"]
            [HomeTeam "Robot X"]
            [VisitTeam "Other"]
            [North "Robot X"]
            [East "Other"]
            [South "Robot X"]
            [West "Other"]
            [Dealer "N"]
            [Vulnerable "None"]
            [Deal "N:97.AQT2.J8742.T5 AKJ86.643.AQ.QJ6 Q42.K5.T95.K9832 T53.J987.K63.A74"]
            [Declarer "E"]
            [Contract "1S"]
            [Result "7"]
            [Score "NS -80"]
            [Auction "N"]
            Pass =1= 1S Pass Pass
            Pass
            [Note "1:{note}"]
            [Play "S"]
            DT D3 D8 DQ
            - - - -
            *
            % Times v2 (seconds with tenths; dummy's cards are declarer's time)
            % TimeUsed NS 0.5; EW 12.0
            [AuctionTimeTable "Time"]
            0.1
            """;

        private static string Pbn(string note = "0-11 HCP", string extra = "") => $"""
            % PBN 2.1
            % EXPORT
            % Written by ABRA 1.0.0 - Aagaard's Bridge Robot Arena. Results are PLAYED at the table, not double-dummy.
            %
            % Home team: Robot X
            %   Robot:   Robot X at http://192.168.1.2:9101; answered as X 2.1.0.0 (12 answers)
            %   Build:   X 2.1.0.0 (abc123)
            %   Plays:   GIB-BBO
            %   Session: GET /?event=x&secret=S3CRET -> no preferred
            %   Sent:    matchtype=IMP ourSystem=GIB-BBO apikey=S3CRET   (to http://192.168.1.2:9101)
            %
            % Away team: Other
            %   Robot:   Other at https://robot.example.org; no answer named its model
            %   Something new: at 10.0.0.7
            {Room("Open", note)}

            {Room("Closed", note)}
            {extra}
            """;

        [Fact]
        public void Addresses_keys_and_the_event_are_left_out_and_the_rest_is_kept()
        {
            var (match, why) = SharedMatch.From(Pbn("strong, ask me@example.com or http://10.1.2.3/x or 192.168.1.9:80"));
            Assert.Null(why);
            foreach (var secret in new[] { "192.168", "example", "S3CRET", "Secret", "Final", "10.0.0.7", "10.1.2.3", "://" })
                Assert.DoesNotContain(secret, match!.Text);
            foreach (var kept in new[]
                     {
                         "Robot:   Robot X; answered as X 2.1.0.0 (12 answers)", "Build:   X 2.1.0.0 (abc123)", "Sent:    matchtype=IMP ourSystem=GIB-BBO\n",
                         "[Note \"1:strong, ask (address) or (address) or (address)\"]", "[Contract \"1S\"]", "- - - -\n*\n", "% TimeUsed NS 0.5; EW 12.0", "CC0",
                     })
                Assert.Contains(kept, match!.Text);
            Assert.Equal(("Robot X", "Other", 1), (match!.Home, match.Away, match.Boards));
            Assert.Matches("^Robot_X-vs-Other-[0-9a-f]{12}$", SharedMatch.FileName(match));
        }

        [Fact]
        public void A_shared_match_shared_again_is_the_same()
        {
            var first = SharedMatch.From(Pbn()).Match!;
            Assert.Equal(first, SharedMatch.From(first.Text).Match);
            Assert.Equal(first, SharedMatch.From(Pbn().ReplaceLineEndings("\r\n")).Match);
        }

        [Theory]
        [InlineData("{a comment}")]
        [InlineData("<script>")]
        [InlineData("[Annotator \"me\"]")]
        [InlineData("[Broken")]
        public void A_file_with_anything_else_in_a_board_is_refused(string line)
            => Assert.NotNull(SharedMatch.From(Pbn(extra: line)).Why);

        [Fact]
        public void A_file_ABRA_did_not_write_or_with_one_room_is_refused()
        {
            Assert.Null(SharedMatch.From("").Match);
            Assert.Null(SharedMatch.From(Pbn().Replace("Written by ABRA", "Written by")).Match);
            Assert.Null(SharedMatch.From(Pbn().Replace("\"Closed\"", "\"Open\"")).Match);
        }

        // ---- Sending

        private sealed class Server : HttpMessageHandler
        {
            public HttpStatusCode Answer = HttpStatusCode.Created;
            public string Text = "No, thank you.";
            public readonly List<(string Url, string Body)> Got = new();
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Got.Add((request.RequestUri!.ToString(), await request.Content!.ReadAsStringAsync(ct)));
                return new(Answer) { Content = new StringContent(Text) };
            }
        }

        private MatchJob Job(string id, MatchState state = MatchState.Finished, string? seed = "1", string? pbnName = null)
        {
            var job = new MatchJob { Id = id, Home = "Robot X", Away = "Other", State = state, Played = state == MatchState.Finished ? 1 : null, Seed = seed, PbnName = pbnName, EndedUtc = DateTime.UtcNow };
            _jobs.Add(job);
            return job;
        }

        private MatchSharing Sharing(string? url = "https://live.example.org/", string? auto = "yes")
        {
            string file = Path.Combine(_dir, "match.pbn");
            File.WriteAllText(file, Pbn());
            var sharing = new MatchSharing(url, auto, _dir, () => _jobs.ToList(), _ => file, NullLogger.Instance, _server);
            return sharing;
        }

        private static MatchSharing From(MatchSharing sharing, DateTime since) { sharing.Since(since); return sharing; }

        [Fact]
        public async Task A_finished_match_is_sent_once_also_after_a_restart()
        {
            Job("a");
            await From(Sharing(), DateTime.UtcNow.AddHours(-1)).SendDueAsync(default);
            var sent = Assert.Single(_server.Got);
            Assert.Equal("https://live.example.org/api/shared-matches", sent.Url);
            Assert.DoesNotContain("192.168", sent.Body);
            var again = Sharing();
            await again.SendDueAsync(default);
            Assert.Single(_server.Got);
            Assert.Null(again.Done()["a"].Refused);
            // Continued: more boards, so it is another file.
            _jobs[0].Continued++;
            await again.SendDueAsync(default);
            Assert.Equal(2, _server.Got.Count);
        }

        [Fact]
        public async Task A_match_from_before_it_was_turned_on_is_not_sent()
        {
            Job("a");
            await From(Sharing(), DateTime.UtcNow.AddHours(1)).SendDueAsync(default);
            Assert.Empty(_server.Got);
        }

        [Fact]
        public void A_match_waits_while_others_have_its_boards_to_play_and_own_boards_never_go_by_themselves()
        {
            var a = Job("a");
            Assert.True(MatchSharing.Due(a, _jobs));
            var b = Job("b", MatchState.Queued);
            Assert.False(MatchSharing.Due(a, _jobs));
            b.Seed = "2";
            Assert.True(MatchSharing.Due(a, _jobs));
            Assert.False(MatchSharing.Due(Job("c", pbnName: "mine.pbn", seed: null), _jobs));
        }

        [Fact]
        public async Task A_match_that_is_not_wanted_is_not_sent_again_but_one_that_was_not_received_is()
        {
            var a = Job("a");
            var sharing = From(Sharing(), DateTime.UtcNow.AddHours(-1));
            _server.Answer = HttpStatusCode.ServiceUnavailable;
            await sharing.SendDueAsync(default);
            Assert.NotNull(sharing.Error);
            Assert.Empty(sharing.Done());
            _server.Answer = HttpStatusCode.Forbidden;
            // A proxy's page, not an answer about the match.
            _server.Text = "<html>403</html>";
            Assert.True((await sharing.SendAsync(a, default)).Again);
            Assert.Empty(sharing.Done());
            _server.Text = "No, thank you.";
            Assert.Equal(("No, thank you.", false), await sharing.SendAsync(a, default));
            Assert.Equal("No, thank you.", sharing.Done()["a"].Refused);
        }

        [Fact]
        public void Nothing_is_sent_without_an_address_or_to_an_open_one()
        {
            Assert.False(Sharing(url: null, auto: null).Auto);
            Assert.Null(Sharing(url: null, auto: null).Error);
            Assert.NotNull(Sharing(url: null).Error);
            Assert.False(Sharing(url: "http://live.example.org").Auto);
            Assert.False(Sharing(auto: null).Auto);
        }

        [Fact]
        public void The_zip_has_the_match_and_what_it_is()
        {
            var (zip, name, why) = Sharing().Zip(Job("a"));
            Assert.Null(why);
            Assert.EndsWith(".zip", name);
            using var archive = new ZipArchive(new MemoryStream(zip!));
            Assert.Equal(2, archive.Entries.Count);
            using var reader = new StreamReader(archive.Entries.Single(e => e.Name.EndsWith(".pbn")).Open());
            Assert.DoesNotContain("192.168", reader.ReadToEnd());
            Assert.NotNull(Sharing().Zip(Job("b", MatchState.Running)).Why);
        }
    }
}
