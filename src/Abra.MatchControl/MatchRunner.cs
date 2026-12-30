using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Abra.MatchControl
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum MatchState { Queued, Running, Finished, Failed, Cancelled, Interrupted }

    /// <summary>The review that follows a finished match (MatchRunner.Analysis.cs). By name in jobs.json and the API, as the page compares it.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AnalysisState { Running, Done, Failed }

    /// <summary><c>engine.For(job)</c>: the engine as the job plays it (EngineDef.For, which takes only the flag).</summary>
    public static class EngineDefJobExtensions
    {
        public static EngineDef For(this EngineDef engine, MatchJob job) => engine.For(job.UseBackup);
    }

    /// <summary>One match: what was asked for, and what became of it.</summary>
    public sealed class MatchJob
    {
        public string Id { get; set; } = "";
        public string Home { get; set; } = "";
        public string Away { get; set; } = "";
        /// <summary>
        /// The card each team is entered with: one of its cards (<see cref="EngineCards"/>), chosen on the
        /// request form, the Accept dialog or the One match form. Null = its default card, as before.
        /// </summary>
        public string? HomeCard { get; set; }
        public string? AwayCard { get; set; }
        public int Boards { get; set; }
        /// <summary>
        /// The first Brill deal number (SeatMatch --first) of a match from before the BigDeal seeds; a seeded
        /// match (<see cref="Seed"/>) plays boards 1..N and leaves this 1.
        /// </summary>
        public int First { get; set; } = 1;
        /// <summary>
        /// The BigDeal seed its boards were dealt from: the same seed deals the same boards, so a rerun, a
        /// replay or another pairing re-deals them. Dealt into the match folder's boards.pbn when queued (or the
        /// event's file, <see cref="BoardsFile"/>). Null = an upload, or a match from before the seeds (<see
        /// cref="First"/>).
        /// </summary>
        public string? Seed { get; set; }
        /// <summary>SquareDeal's session (<c>ses&lt;n&gt;</c>) the boards were dealt with: a round robin's round when every round has its own boards; null otherwise.</summary>
        public int? Session { get; set; }
        /// <summary>An uploaded PBN's name (stored as boards.pbn in the match folder); null = generated boards.</summary>
        public string? PbnName { get; set; }
        /// <summary>
        /// One table against a field (SeatMatch --entrant-seat): the seat <see cref="Away"/> sits in ("S"), with
        /// <see cref="Home"/> in the other three, one room, on the boards of <see cref="PbnName"/>, a field file whose
        /// results the table is scored against (--field-scoring). Null = a team match.
        /// </summary>
        public string? EntrantSeat { get; set; }
        /// <summary>
        /// A field table's standing against the field, from SeatMatch's FIELD lines: the running figure while it plays
        /// ("+3.10 IMPs against the field over 3 of 8 boards so far"), the final one when it ends ("+12.40 IMPs against
        /// the field, 5th of 37"). Null for a team match.
        /// </summary>
        public string? FieldResult { get; set; }
        public int Start { get; set; } = 1;
        public string Title { get; set; } = "";
        public int Pace { get; set; }
        public bool ParallelRooms { get; set; } = true;
        /// <summary>SeatMatch --independent-rooms: each room goes on to its next board without waiting for the other.</summary>
        public bool IndependentRooms { get; set; }
        public int TimePerBoard { get; set; } = 120;
        public bool Stream { get; set; } = true;
        /// <summary>
        /// Plays in the parallel pool rather than a lane: unstreamed, beside any number of other parallel
        /// matches (up to <see cref="MatchRunnerOptions.MaxParallel"/>), as long as its engines are free
        /// (<see cref="EngineDef.MaxMatches"/>). A teams tournament's 'parallel' play mode.
        /// </summary>
        public bool Parallel { get; set; }
        /// <summary>
        /// Mail each engine's owner (engines.json ownerEmail) the result, the PBN and the engine's logs when the
        /// match finishes (RequestMail.cs). Chosen when the match is started: the One match form's checkbox, or
        /// the Accept dialog of a request.
        /// </summary>
        public bool MailOwners { get; set; }
        /// <summary>
        /// Asked for on the live page's request form: its start and result are posted on Discord also when it plays
        /// off the live page (<see cref="DiscordPosts"/>), as the form tells the requester.
        /// </summary>
        public bool Requested { get; set; }
        /// <summary>
        /// Double dummy on the live page's tables while this match is streamed: the declarer's result after each
        /// card of the hand to play, solved in each viewer's browser. Posted to the live host when the match starts
        /// and whenever it is switched (the row's DD button); a viewer can still hide it.
        /// </summary>
        public bool LiveDd { get; set; }
        /// <summary>
        /// The operator's override of engines.json "hours" for this match: it may start with an engine that is
        /// closed ("closed" included) or outside its hours, and is never held or paused for them.
        /// </summary>
        public bool IgnoreHours { get; set; }
        /// <summary>Put off by the operator while it waits in the queue: it starts only when they put it back (<see cref="MatchRunner.SetPostponed"/>).</summary>
        public bool Postponed { get; set; }
        /// <summary>
        /// Started with "Use backup servers" (One match form): plays each engine at its <see cref="EngineDef.BackupUrl"/>
        /// when it has one -- BBAZBridge on zbridge.club instead of our container.
        /// </summary>
        public bool UseBackup { get; set; }

        public MatchState State { get; set; }
        public bool Paused { get; set; }
        /// <summary>
        /// Paused by Match Control because an engine's hours (engines.json "hours") closed, not by the
        /// operator: it is resumed on its own when they open again. An operator's pause is never undone here.
        /// </summary>
        public bool HoursPaused { get; set; }
        /// <summary>Why a queued or hours-paused match is waiting ("DownTwo closed until Tue 06:00 ..."); null otherwise. Shown on its row.</summary>
        public string? Waiting { get; set; }
        /// <summary>
        /// Paused for a technical problem: a board failed (SeatMatch <c>--pause-on-failure</c>), and it is played
        /// again when the match goes on. Resumed by Match Control when the engine at fault answers again
        /// (<see cref="MatchRunner"/>.ResumeTechnicalAsync), or by the operator's Resume. Null otherwise.
        /// </summary>
        public TechnicalPause? Technical { get; set; }
        /// <summary>
        /// Technical pauses in a row with no board played between them: each waits twice as long as the last
        /// before it is resumed (1, 2, 4 ... 30 min), and a run is mailed once, if it lasts <see cref="MatchRunner.TechnicalMailGrace"/>. A played board resets it.
        /// </summary>
        public int TechnicalStreak { get; set; }
        /// <summary>When the current run of technical pauses (<see cref="TechnicalStreak"/>) began; null when none has.</summary>
        public DateTime? TechnicalSinceUtc { get; set; }
        /// <summary>
        /// For a queued match: how many queued matches are ahead of it in its lane (streamed, off stream or the
        /// parallel pool). Filled in by <see cref="MatchRunner.Snapshot"/> for the page's "Play next" button;
        /// always 0 in jobs.json, where the queue order is the list order.
        /// </summary>
        public int Ahead { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime? StartedUtc { get; set; }
        public DateTime? EndedUtc { get; set; }
        public int? ExitCode { get; set; }
        public int? HomeImps { get; set; }
        public int? AwayImps { get; set; }
        public int? Played { get; set; }
        public int? Total { get; set; }
        public int Void { get; set; }
        public string? Wall { get; set; }
        /// <summary>
        /// The running result while the match plays: SeatMatch's --report-live line after each board
        /// (carried boards included, no carry-over). Null until the first board; replaced by the final
        /// HomeImps/AwayImps/Played when it ends. What the teams tournament shows as a live score.
        /// </summary>
        public LiveScore? Live { get; set; }
        /// <summary>
        /// Which build each engine played (<see cref="EngineVersions"/>): engine name -> what it reported on
        /// <c>GET /</c> when the match started and again when it ended, one entry per DISTINCT build -- two when
        /// it was updated mid-match (the 06:15 image update while the closing hours paused the match). Null for
        /// matches before 2026-12-03 and engines that report no version.
        /// </summary>
        public Dictionary<string, List<string>>? EngineVersions { get; set; }
        public List<string> Warnings { get; set; } = new();
        /// <summary>
        /// Why the latest run FAILED, shown on the match's row: SeatMatch's last "Error:" line (or an
        /// unhandled exception), else its exit code. Null unless the state is Failed; a Continue clears it.
        /// </summary>
        public string? Error { get; set; }
        /// <summary>The match folder's name under &lt;data&gt;/matches.</summary>
        public string Folder { get; set; } = "";

        /// <summary>
        /// The review of a finished match (Cadabra, MatchRunner.Analysis.cs): Running from the
        /// moment the match finishes until its summary and the audited PBN are written; null for a match that did
        /// not finish, or finished before the review existed. The result mails wait while it runs, so the PBN
        /// they carry has the audit in it. A Continue clears it.
        /// </summary>
        public AnalysisState? Analysis { get; set; }
        /// <summary>The summary's file name in the match folder (<c>&lt;pbn&gt;_analysis.json</c>) once Done.</summary>
        public string? AnalysisFile { get; set; }
        /// <summary>Why the review failed; null otherwise.</summary>
        public string? AnalysisError { get; set; }

        /// <summary>
        /// The match PBN the latest run writes (a file name in the folder). Each Continue writes a new one
        /// (SeatMatch's --out may not be the file --resume reads), so this is the one holding the whole match.
        /// Null on a job from before Continue existed: the first run's name then.
        /// </summary>
        public string? Pbn { get; set; }
        /// <summary>The PBN this run carries on from (--resume); null for a fresh match.</summary>
        public string? ResumeFrom { get; set; }
        /// <summary>How many times the match was continued.</summary>
        public int Continued { get; set; }
        /// <summary>
        /// Closed by the operator: a stopped match that is NOT to be carried on (started from the wrong
        /// file, superseded by a fresh run). Continue refuses it, so it cannot be restarted by accident.
        /// Final -- there is no reopen; start a new match instead.
        /// </summary>
        public bool Closed { get; set; }
        /// <summary>
        /// Taken off the page's main list (it shows under "Show archived"). Display only: the files, the
        /// result, a round robin's standings and a tournament's sync are untouched, and it can be undone.
        /// Only a match nothing more is to happen to can be archived (<see cref="MatchRunner.CanArchive"/>).
        /// </summary>
        public bool Archived { get; set; }

        /// <summary>Deleted from the live page's past matches, so it has no page there to link to.</summary>
        public bool PastDeleted { get; set; }

        /// <summary>
        /// Played before, somewhere else, and shown on the live page from its file (PlayedMatches.cs). No robot plays, so
        /// <see cref="Home"/> and <see cref="Away"/> are team names that may happen to be a robot's.
        /// </summary>
        public bool Recorded { get; set; }
        /// <summary>The robots this match uses: none when it is shown from a file.</summary>
        [JsonIgnore]
        public IEnumerable<string> Robots => Recorded ? Array.Empty<string>() : new[] { Home, Away };

        /// <summary>The round robin this match belongs to; null for a single match.</summary>
        public string? EventId { get; set; }
        public int Round { get; set; }
        /// <summary>Its place in the event's order (1-based), for "match n of m" on the stream.</summary>
        public int MatchNo { get; set; }
        /// <summary>The boards file, relative to the data folder, when it is not the match folder's boards.pbn (an event's upload).</summary>
        public string? BoardsFile { get; set; }

        // The tournament a match is part of, as the form or another program said (TournamentDetails); with Round,
        // TournamentStage and the two team names below.
        /// <summary>
        /// What another program calls the match: asked for twice, it is made once (<see cref="MatchRunner.EnqueueOnceAsync"/>),
        /// and its changes are told to the tournament site (<see cref="SiteUpdates"/>). Null = the operator's own.
        /// </summary>
        public string? Reference { get; set; }
        /// <summary>The tournament's name; null for a match of its own.</summary>
        public string? Tournament { get; set; }
        /// <summary>The tournament's own page, linked from the live page while this match is on it.</summary>
        public string? TournamentUrl { get; set; }
        /// <summary>IMPs each team brings into the match. Not in <see cref="HomeImps"/>/<see cref="AwayImps"/>, which are this match's boards.</summary>
        public decimal CarryHome { get; set; }
        public decimal CarryAway { get; set; }
        /// <summary>The BridgeRez event the match is sent to (BRIDGEREZ_TOKEN opens it); null = it is not sent.</summary>
        public string? BridgerezEvent { get; set; }
        /// <summary>The tournament's last match: BridgeRez is told that the event is over when it ends.</summary>
        public bool LastMatch { get; set; }
        /// <summary>What BridgeRez took of the last run, as SeatMatch sums it up.</summary>
        public string? BridgerezResult { get; set; }

        public string? TournamentId { get; set; }
        /// <summary>Its tournament_matches row.</summary>
        public string? TournamentMatchId { get; set; }
        /// <summary>
        /// Its round's tournament_rounds.stage: "round_robin", or a knockout stage ("quarterfinal", "semifinal",
        /// "final", ...). Picks what the live page links to (<see cref="MatchRunner.TournamentLink"/>); null on a
        /// job queued before it was recorded, which links to the tournament's standings.
        /// </summary>
        public string? TournamentStage { get; set; }
        /// <summary>
        /// The two teams as the tournament names them (tournament_players.display_name, e.g. "MortyAI (MortyAI-Sayc)"),
        /// which BridgeRez knows them by. SeatMatch's own team names drop the card when the two robots differ, so a
        /// robot entered on several cards would be one team playing several matches of a round, which BridgeRez
        /// refuses (422). Sent only to BridgeRez (<c>--bridgerez-home-name</c>/<c>-away-name</c>); null on a job
        /// queued before they were recorded, which reads them from its <see cref="Title"/>.
        /// </summary>
        public string? TournamentHomeName { get; set; }
        /// <inheritdoc cref="TournamentHomeName"/>
        public string? TournamentAwayName { get; set; }
        /// <summary>The state last written to that row, so an unchanged one is not written every 30 s.</summary>
        public string? TournamentStateSent { get; set; }
        /// <summary>The result is on the site (or the row is gone): nothing more to report -- for the run <see cref="TournamentDoneRun"/>.</summary>
        public bool TournamentDone { get; set; }
        /// <summary>
        /// The run (<see cref="Continued"/>) whose result <see cref="TournamentDone"/> is about; null on a job marked
        /// before it was recorded, which means run 0. Continue starts a new run, so its result is reported afresh:
        /// before this, a match whose every board went void was marked done, and the Continue that replayed all of
        /// them never reached the site (BBAZBridge v Meadowlark, 2026-11-30).
        /// </summary>
        public int? TournamentDoneRun { get; set; }
        /// <summary>This run's result is on the site (or never will be): the sync leaves the job alone.</summary>
        [JsonIgnore]
        public bool TournamentReported => TournamentDone && (TournamentDoneRun ?? 0) == Continued;
        /// <summary>
        /// Taken off the queue because the site made the match offline (<see cref="MatchRunner.ApplyPlayMode"/>):
        /// the sync hands the row back (no job, pending) and then marks it done.
        /// </summary>
        public bool TournamentWithdrawn { get; set; }

        /// <summary>
        /// An unstreamed match that may be put on the live page while it plays: a teams tournament's parallel match
        /// with "stream the best-placed match" (<c>robot_teams.stream_best</c>), or a Replay queued with "on the live
        /// page when it is idle" (quiet lane). When the streamed lane falls idle -- its match finished, or there was
        /// none -- <see cref="MatchRunner.PutOnAir"/> picks one of these.
        /// </summary>
        public bool StreamFallback { get; set; }
        /// <summary>On the live page now (its <c>on-air</c> file exists; SeatMatch <c>--on-air-file</c>).</summary>
        public bool OnAir { get; set; }
        /// <summary>Live now beside the page's own match: the viewer switches to it (MatchRunner.Screens.cs).</summary>
        public bool Beside { get; set; }
        /// <summary>Whether the match can be watched on the live page now.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public bool Watchable => OnAir || Beside || (Stream && !Parallel && State == MatchState.Running);
        /// <summary>Was on the live page at some point: the site's row is set back to Parallel when it goes off.</summary>
        public bool WasOnAir { get; set; }
        /// <summary>
        /// Plays the rest offline: never (again) put on the live page. Set when the match pauses for a technical
        /// problem, so a stuck match does not hold the page and the next match takes it, or by hand
        /// (<c>POST /api/matches/{id}/off-air</c>).
        /// </summary>
        public bool OffAir { get; set; }
        /// <summary>
        /// A failed board is voided and the match goes on, instead of pausing until the engine answers: for an engine
        /// nobody maintains that fails on one position every time (GIB on board 15, 13 Dec). Set by
        /// <c>POST /api/matches/{id}/void-failures</c> (<see cref="MatchRunner.VoidFailures"/>); also plays it offline.
        /// </summary>
        public bool VoidFailures { get; set; }
        /// <summary>
        /// The team whose engine made a board void under <see cref="VoidFailures"/>: it loses
        /// <see cref="MatchRunner.VoidPenaltyImps"/> IMPs per void board (the organiser's rule, 13 Dec 2026), in
        /// Match Control's standings and on the site. Null: no penalty.
        /// </summary>
        public string? VoidPenaltyTeam { get; set; }
    }

    /// <summary>
    /// A teams tournament's BridgeRez event: its key (robot_teams.bridgerez.event) and push token
    /// (tournament_secrets). The token goes to SeatMatch in its environment only -- never on the command line
    /// run.log records, nor in jobs.json.
    /// </summary>
    public sealed record BridgerezLink(string Event, string Token);

    /// <summary>A match's score so far: IMPs each way over the boards with a result in both rooms.</summary>
    public sealed record LiveScore(int HomeImps, int AwayImps, int Played, int Total, int Void);

    /// <summary>
    /// Why a match is paused for a technical problem (<see cref="MatchJob.Technical"/>): the board that failed, the
    /// reason SeatMatch gave, the engine whose server it names (null when it names none: then only the operator
    /// resumes it), when it paused, which pause of a <see cref="MatchJob.TechnicalStreak"/> it is, and when Match
    /// Control may next try to resume it.
    /// </summary>
    public sealed class TechnicalPause
    {
        public string Board { get; set; } = "";
        public string Reason { get; set; } = "";
        public string? Engine { get; set; }
        /// <summary>
        /// The failed requests in full, query included (<see cref="MatchRunner.RequestUrls"/>): <see cref="Reason"/> drops
        /// the query to stay readable, but the engine's owner needs the exact URL to repeat the request and debug it.
        /// </summary>
        public List<string> Requests { get; set; } = new();
        public DateTime AtUtc { get; set; }
        /// <summary>
        /// When the run of pauses this one belongs to began (the first pause's <see cref="AtUtc"/>): the mail waits
        /// <see cref="MatchRunner.TechnicalMailGrace"/> from here, and one mail goes out per run. Default (a pause
        /// saved before 2026-12-13) = <see cref="AtUtc"/>.
        /// </summary>
        public DateTime SinceUtc { get; set; }
        public DateTime RunSinceUtc => SinceUtc == default ? AtUtc : SinceUtc;
        public int Streak { get; set; }
        public DateTime ResumeAfterUtc { get; set; }
    }

    /// <summary>What <see cref="MatchRunner.ApplyPlayMode"/> did.</summary>
    public enum PlayModeChange { Unchanged, Moved, Withdrawn, TooLate }

    public sealed class MatchRunnerOptions
    {
        public string DataDir { get; init; } = "/data";
        public string SeatMatch { get; init; } = "/app/seatmatch/Abra.SeatMatch.dll";
        /// <summary>The BigDeal dealer, bigdealx (BIGDEAL_EXE), built into the image from Hans van Staveren's repository: <see cref="MatchControl.BigDeal"/>.</summary>
        public string BigDeal { get; init; } = "/usr/local/bin/bigdealx";
        /// <summary>Where Cadabra analyses finished matches (CADABRA_URL, e.g. http://cadabra:8095/); null or empty = no analysis.</summary>
        public string? CadabraUrl { get; init; }
        /// <summary>Where SeatMatch posts the live view; empty = no stream.</summary>
        public string? PublishUrl { get; init; }
        public string? PublicUrl { get; init; }
        /// <summary>
        /// The match's own address on the live page, from its start: live while it is shown there, then among the past matches.
        /// Null without a live page.
        /// </summary>
        public string? MatchUrl(string id) => string.IsNullOrWhiteSpace(PublicUrl) ? null : $"{PublicUrl.TrimEnd('/')}/past/{Uri.EscapeDataString(id)}/";
        /// <summary>
        /// The site a streamed tournament match links to (SITE_URL). Empty = no link.
        /// </summary>
        public string? SiteUrl { get; init; }
        /// <summary>
        /// BridgeRez's push address (BRIDGEREZ_PUSH_URL), to which a teams tournament's event key is added
        /// (<see cref="MatchRunner.BridgerezLookup"/>). Empty = no tournament is sent to BridgeRez.
        /// </summary>
        public string? BridgerezPushUrl { get; init; }
        /// <summary>
        /// Where a teams tournament's schedule is POSTed (BRIDGEREZ_SCHEDULE_URL; <c>{event}</c> = the event key),
        /// before its first board and again when it changes (<see cref="BridgerezScheduleSender"/>). Empty = not sent.
        /// </summary>
        public string? BridgerezScheduleUrl { get; init; }
        /// <summary>
        /// Brill's own BridgeRez token (BRIDGEREZ_TOKEN): the one BridgeRez issued for the Lia Invitational,
        /// which since 2026-12-11 also opens any event whose key starts with <see cref="BrillEventPrefix"/>.
        /// Used for such an event when the organiser saved no token of their own. Empty = every event needs its own.
        /// </summary>
        public string? BridgerezToken { get; init; }
        /// <summary>The event keys Brill may open on BridgeRez by itself with <see cref="BridgerezToken"/>.</summary>
        public const string BrillEventPrefix = "robots-brill-";
        /// <summary>How many parallel matches may run at once (MAX_PARALLEL_MATCHES; the lanes come on top).</summary>
        public int MaxParallel { get; init; } = 4;
        /// <summary>
        /// The load budget (MAX_PARALLEL_LOAD, in cores): the pool starts a match only while every running
        /// match's load -- the lanes' included -- plus its own stays within it (<see cref="MatchRunner.FitsLoad"/>).
        /// </summary>
        public double MaxLoad { get; init; } = 20;
    }

    /// <summary>
    /// The queue, in two lanes: one STREAMED match at a time (the live page shows one) and, beside it, one
    /// match that is not streamed, so a long match can carry on off the page while a request plays on it.
    /// Within a lane the rest wait in order. Each runs as a
    /// Abra.SeatMatch child process in its own folder under &lt;data&gt;/matches, where SeatMatch leaves
    /// its PBN and package. The queue is kept in &lt;data&gt;/jobs.json, so a restart keeps the history;
    /// a match that was running when the controller stopped is marked Interrupted. Its PBN holds every
    /// board it finished (SeatMatch writes it after each board), which SeatMatch's --resume can carry on.
    /// </summary>
    public sealed partial class MatchRunner : BackgroundService
    {
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
        private static readonly Regex ResultLine = new(@"RESULT\s+.+?\s(\d+(?:\.\d+)?)\s+-\s+(\d+(?:\.\d+)?)\s.+over\s+(\d+)\s+of\s+(\d+)\s+boards", RegexOptions.CultureInvariant);
        private static readonly Regex BridgerezLine = new(@"^\s*BridgeRez: (\d+ request\(s\) taken.*?)(?:\. Log: .*)?$", RegexOptions.CultureInvariant);
        private static readonly Regex VoidLine = new(@"^\s+(\d+) VOID board", RegexOptions.CultureInvariant);
        private static readonly Regex VoidReasonLine = new(@"^\s+board (\d+): (.*\S)", RegexOptions.CultureInvariant);
        private static readonly Regex LiveLine = new(@"^\s*LIVE (\d+) - (\d+) over (\d+) of (\d+) boards, (\d+) void", RegexOptions.CultureInvariant);

        private static readonly Regex TechnicalLine = new(@"^\s*PAUSED \(technical problem\) on board (\S+): (.*\S)", RegexOptions.CultureInvariant);

        /// <summary>SeatMatch's --pause-on-failure line ("PAUSED (technical problem) on board 247: Open room: HTTP 502 from ..."): the board and why; null for any other line.</summary>
        public static (string Board, string Reason)? ParseTechnicalPause(string line)
        {
            var m = TechnicalLine.Match(line);
            return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
        }

        /// <summary>A failure reason made readable: request URLs without their query, a server's {"error": "..."} unwrapped.</summary>
        public static string Readable(string reason)
        {
            string text = UrlQuery.Replace(reason, "$1");
            return JsonError.Replace(text, m => System.Text.RegularExpressions.Regex.Unescape(m.Groups[1].Value).Replace("An error occurred: ", ""));
        }

        /// <summary>
        /// The engine whose server a failure names: the one of <paramref name="engines"/> (as the match plays them) one
        /// of whose URLs is in <paramref name="reason"/>. Null when none is -- a failure inside SeatMatch, or a robot
        /// whose errors do not name its address -- and then nothing is asked to see it come back.
        /// </summary>
        public static string? EngineAtFault(string reason, IEnumerable<EngineDef> engines)
        {
            foreach (var engine in engines)
                foreach (string url in EngineHealth.UrlsOf(engine))
                    if (reason.Contains(url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) return engine.Name;
            return null;
        }

        /// <summary>
        /// The request URLs in <paramref name="reason"/> with their query, each once, in order: only those of
        /// <paramref name="engine"/> when one is given, so its owner is never sent a request to another engine (each
        /// carries a seat's hand).
        /// </summary>
        public static List<string> RequestUrls(string reason, EngineDef? engine)
        {
            var bases = engine == null ? null : EngineHealth.UrlsOf(engine).Select(u => u.TrimEnd('/')).ToList();
            return FullUrl.Matches(reason).Select(m => m.Value)
                .Where(u => bases == null || bases.Any(b => u.StartsWith(b, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.Ordinal).ToList();
        }

        /// <summary>How long the <paramref name="streak"/>-th technical pause in a row waits before it may be resumed: 1, 2, 4 ... 30 min.</summary>
        public static TimeSpan TechnicalWait(int streak) => TimeSpan.FromMinutes(Math.Min(30, 1 << Math.Clamp(streak - 1, 0, 5)));

        /// <summary>
        /// How long a run of technical pauses lasts before its mail goes out. A server that is back at the first
        /// resume (a passing 502) is not worth a mail: GIB v Meadowlark, 2026-12-13, mailed a 502 that answered again
        /// a minute later. With waits of 1, 2, 4 min, a server that keeps failing is still paused 5 min in.
        /// </summary>
        public static readonly TimeSpan TechnicalMailGrace = TimeSpan.FromMinutes(5);

        /// <summary>True when <paramref name="job"/>'s technical pause is due its mail at <paramref name="utc"/>: still paused, and the run has lasted <see cref="TechnicalMailGrace"/>.</summary>
        public static bool TechnicalMailDue(MatchJob job, DateTime utc) =>
            job.State == MatchState.Running && job.Paused && job.Technical is { } t && utc - t.RunSinceUtc >= TechnicalMailGrace;

        private static readonly Regex FieldLine = new(@"^\s*FIELD (RESULT )?(.*?\S)(?: \(board [^)]*\))?\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex FieldPlayedLine = new(@" over (\d+) of (\d+) boards", RegexOptions.CultureInvariant);

        /// <summary>
        /// SeatMatch's --field-scoring line: "FIELD +3.10 IMPs against the field over 3 of 8 boards so far (board 3: +1.25 IMPs)"
        /// after each board, "FIELD RESULT +12.40 IMPs against the field, 5th of 37" at the end (Final). The text without
        /// the board's own figure; null for any other line.
        /// </summary>
        public static (string Text, bool Final)? ParseField(string line)
        {
            var m = FieldLine.Match(line);
            return m.Success ? (m.Groups[2].Value, m.Groups[1].Success) : null;
        }

        /// <summary>SeatMatch's --report-live line ("LIVE 12 - 5 over 9 of 16 boards, 0 void"), or null.</summary>
        public static LiveScore? ParseLive(string line)
        {
            var m = LiveLine.Match(line);
            return m.Success
                ? new LiveScore(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value),
                                int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value))
                : null;
        }
        private static readonly Regex WallLine = new(@"Wall clock\s+(\S+)", RegexOptions.CultureInvariant);
        private static readonly Regex ErrorLine = new(@"^\s*((?:Error:|Unhandled exception\.).*\S)", RegexOptions.CultureInvariant);
        private const string ContinuedMarker = "===== Continued (";

        private static readonly Regex UrlQuery = new(@"(https?://[^\s?]+)\?\S*", RegexOptions.CultureInvariant);
        private static readonly Regex FullUrl = new(@"https?://[^\s?]+\?\S+", RegexOptions.CultureInvariant);
        private static readonly Regex JsonError = new(@"\{\s*""error""\s*:\s*""((?:[^""\\]|\\.)*)""\s*\}", RegexOptions.CultureInvariant);

        /// <summary>
        /// The match's error line for its void boards: the first board's reason, readable (a request URL without its
        /// query, a server's {"error": "..."} unwrapped, "An error occurred: " dropped), and how many more went void.
        /// </summary>
        public static string VoidSummary(IReadOnlyList<string> reasons)
        {
            string first = Readable(reasons[0]);
            int more = reasons.Count - 1;
            return $"Void: {first}" + (more > 0 ? $" (and {more} more void board{(more == 1 ? "" : "s")} -- see run.log)" : "");
        }

        /// <summary>The error a SeatMatch output line reports ("Error: ...", "Unhandled exception. ..."), or null.</summary>
        public static string? ParseError(string line)
        {
            var m = ErrorLine.Match(line);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>
        /// The last error in a run.log's LATEST run (after its last Continue marker), or null -- for a job
        /// that failed before <see cref="MatchJob.Error"/> was recorded.
        /// </summary>
        public static string? LastErrorInLog(IEnumerable<string> lines)
        {
            string? error = null;
            foreach (var line in lines)
            {
                if (line.StartsWith(ContinuedMarker, StringComparison.Ordinal)) error = null;
                else if (ParseError(line) is { } e) error = e;
            }
            return error;
        }

        private readonly MatchRunnerOptions _options;
        private readonly ILogger<MatchRunner> _log;
        private readonly object _gate = new();
        private readonly List<MatchJob> _jobs;
        private readonly SemaphoreSlim _wake = new(0);
        /// <summary>Whether each engine's server is up; a queued match waits while one of its engines is down.</summary>
        private readonly EngineHealth _health = new();
        private readonly string _jobsFile;
        private readonly List<RoundRobinEvent> _events;
        private readonly string _eventsFile;
        /// <summary>
        /// Matches picked up to play, until their run ends. A picked-up job still says Queued while its command line
        /// is built (the engines' versions and the BridgeRez event are asked first), and its lane may not change
        /// then: see <see cref="ApplyPlayMode"/>. Under the gate.
        /// </summary>
        private readonly HashSet<string> _pickedUp = new();

        /// <summary>The job is being started: its lane is settled (<see cref="_pickedUp"/>).</summary>
        internal void MarkPickedUp(string id) { lock (_gate) _pickedUp.Add(id); }

        private static readonly HttpClient LiveHost = new() { Timeout = TimeSpan.FromSeconds(30) };
        /// <summary>The SeatMatch process of each running match, by job id (at most one per lane).</summary>
        private readonly Dictionary<string, Process> _processes = new();
        /// <summary>IMPs a team loses per board voided by its engine (<see cref="MatchJob.VoidPenaltyTeam"/>).</summary>
        public const int VoidPenaltyImps = 3;

        /// <summary>The (home, away) IMPs taken off a match for its void boards (<see cref="MatchJob.VoidPenaltyTeam"/>).</summary>
        public static (int Home, int Away) VoidPenalty(MatchJob job, int voidBoards)
        {
            if (job.VoidPenaltyTeam == null || voidBoards <= 0) return (0, 0);
            int p = VoidPenaltyImps * voidBoards;
            return job.VoidPenaltyTeam.Equals(job.Home, StringComparison.OrdinalIgnoreCase) ? (p, 0) : (0, p);
        }

        /// <summary>Running matches stopped to be queued again at once (<see cref="VoidFailures"/>): their exit is not a result.</summary>
        private readonly HashSet<string> _requeue = new();

        /// <summary>
        /// The BridgeRez event of a teams tournament, by its id; null = it is not sent there.
        /// </summary>
        public Func<string, CancellationToken, Task<BridgerezLink?>>? BridgerezLookup { get; set; }

        /// <summary>What each engine reads (its GET /), for the card alignment (CardAlignment.cs).</summary>
        private readonly EngineCards _cards;

        public MatchRunner(MatchRunnerOptions options, ILogger<MatchRunner> log, EngineCards? cards = null)
        {
            _options = options;
            _log = log;
            _cards = cards ?? new EngineCards();
            Directory.CreateDirectory(MatchesDir);
            Directory.CreateDirectory(EventsDir);
            _eventsFile = Path.Combine(options.DataDir, "events.json");
            _events = File.Exists(_eventsFile) ? JsonSerializer.Deserialize<List<RoundRobinEvent>>(File.ReadAllText(_eventsFile)) ?? new() : new();
            _jobsFile = Path.Combine(options.DataDir, "jobs.json");
            _jobs = File.Exists(_jobsFile) ? JsonSerializer.Deserialize<List<MatchJob>>(File.ReadAllText(_jobsFile)) ?? new() : new();
            foreach (var j in _jobs.Where(j => j.State == MatchState.Running))
            {
                // A PAUSED match was stopped on purpose -- Pause is how a match is held for a redeploy --
                // so it comes back paused: queued as a Continue with its pause file in place, and
                // SeatMatch waits on that file before its first board. Resume then carries it on. One paused
                // before it finished a board (no PBN yet) comes back paused too, to start over: marked Interrupted,
                // it kept its pause file, and a later Continue ran with the file there and the flag off -- "Running",
                // on air and waiting for ever (Creole v Pidgin, technical pause on board 1, 2026-12-13).
                if (j.Paused)
                {
                    string? from = ResumablePbn(j);
                    bool hours = j.HoursPaused;
                    var technical = j.Technical;
                    int streak = j.TechnicalStreak;
                    var since = j.TechnicalSinceUtc;
                    string? waiting = j.Waiting;
                    PrepareContinue(j, from);
                    j.Paused = true;
                    j.HoursPaused = hours;   // paused for engine hours: resumed on its own when they open
                    // Paused for a technical problem: still resumed when its engine answers again.
                    j.Technical = technical;
                    j.TechnicalStreak = streak;
                    j.TechnicalSinceUtc = since;
                    if (technical != null) j.Waiting = waiting;
                    File.WriteAllText(Path.Combine(FolderOf(j), "pause"), "delete this file to resume");
                    continue;
                }
                j.State = MatchState.Interrupted;
                j.EndedUtc ??= DateTime.UtcNow;
            }
            // A match that failed before the error was recorded gets it from its run.log.
            foreach (var j in _jobs.Where(j => j.State == MatchState.Failed && j.Error == null))
            {
                try { if (File.Exists(LogOf(j))) j.Error = LastErrorInLog(File.ReadLines(LogOf(j))); }
                catch (IOException) { }
            }
            // Before the pool existed a teams tournament's 'parallel' match was queued unstreamed and waited
            // in the quiet lane; such a job still queued joins the pool (an unstreamed tournament job is
            // only ever a parallel one).
            foreach (var j in _jobs.Where(j => j.State == MatchState.Queued && j.TournamentMatchId != null && !j.Stream))
                j.Parallel = true;
            Save();
        }

        public string MatchesDir => Path.Combine(_options.DataDir, "matches");
        public string EventsDir => Path.Combine(_options.DataDir, "events");
        public string FolderOf(RoundRobinEvent evt) => Path.Combine(EventsDir, evt.Folder);
        public string FolderOf(MatchJob job) => Path.Combine(MatchesDir, job.Folder);
        public string LogOf(MatchJob job) => Path.Combine(FolderOf(job), "run.log");

        public List<MatchJob> Snapshot()
        {
            lock (_gate)
            {
                var copies = _jobs.Select(Clone).ToList();
                for (int i = 0; i < _jobs.Count; i++)
                    if (_jobs[i].State == MatchState.Queued)
                        copies[i].Ahead = _jobs.Take(i).Count(j => j.State == MatchState.Queued && !j.Postponed && SameLane(j, _jobs[i]));
                return copies;
            }
        }

        /// <summary>Whether two matches wait in the same lane: the streamed one, the one off the stream, or the parallel pool.</summary>
        private bool SameLane(MatchJob a, MatchJob b) =>
            a.Parallel == b.Parallel && (a.Parallel || OnStream(a) == OnStream(b));

        /// <summary>
        /// Moves a queued match to the front of its lane, so it starts next (when its engines are free and
        /// open, like any other). Only the queue order changes. Returns null when moved, else why not.
        /// </summary>
        public string? PlayNext(string id)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return "No such match.";
                if (job.State != MatchState.Queued) return $"A {job.State.ToString().ToLowerInvariant()} match is not in the queue.";
                job.Postponed = false;
                int front = _jobs.FindIndex(j => j.State == MatchState.Queued && SameLane(j, job));
                if (_jobs[front] == job) { Save(); _wake.Release(); return null; }   // already next
                _jobs.Remove(job);
                _jobs.Insert(front, job);
                Save();
            }
            _wake.Release();
            return null;
        }

        /// <summary>
        /// Puts a queued match off, or back in the queue: a postponed one is passed over, keeps its place, and holds no
        /// other. Returns null when done, else why not.
        /// </summary>
        public string? SetPostponed(string id, bool postponed)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return "No such match.";
                if (job.State != MatchState.Queued || _pickedUp.Contains(id)) return "Only a match that waits in the queue can be postponed. Pause one that is playing.";
                if (job.Postponed == postponed) return null;
                job.Postponed = postponed;
                job.Waiting = postponed ? PostponedText : null;
                _log.LogInformation("Match {Id} ({Title}) {What} by the operator.", job.Id, job.Title, postponed ? "postponed" : "put back in the queue");
                Save();
            }
            _wake.Release();
            return null;
        }
        private const string PostponedText = "Postponed: it starts only when you put it back in the queue";

        /// <summary>
        /// "Start now" on a match held by engine hours: sets <see cref="MatchJob.IgnoreHours"/> on it, so a queued
        /// match starts when its lane and engines are free, and one the hours paused resumes. Returns null when done,
        /// else why not.
        /// </summary>
        public string? StartNow(string id)
        {
            bool resume;
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return "No such match.";
                if (job.State is not (MatchState.Queued or MatchState.Running)) return $"A {job.State.ToString().ToLowerInvariant()} match cannot be started.";
                job.IgnoreHours = true;
                resume = job.State == MatchState.Running && job.HoursPaused;
                if (job.State == MatchState.Queued || resume) job.Waiting = null;
                _log.LogInformation("Match {Id} ({Title}): engine hours ignored by the operator (Start now).", job.Id, job.Title);
                Save();
            }
            if (resume) SetPaused(id, false);
            _wake.Release();
            return null;
        }

        public MatchJob? Find(string id)
        {
            lock (_gate) return _jobs.FirstOrDefault(j => j.Id == id) is { } j ? Clone(j) : null;
        }

        /// <summary>Deals boards 1..<paramref name="boards"/> from <paramref name="seed"/> with bigdealx into <paramref name="path"/>.</summary>
        private async Task DealAsync(string seed, int boards, int? session, string path)
        {
            string work = Path.Combine(_options.DataDir, "tmp");
            Directory.CreateDirectory(work);
            string pbn = await BigDeal.DealAsync(_options.BigDeal, work, seed, boards, session).ConfigureAwait(false);
            await File.WriteAllTextAsync(path, pbn).ConfigureAwait(false);
            _log.LogInformation("Dealt {Boards} boards from seed {Seed}{Session} -> {Path}", boards, seed,
                session != null ? $" (session {session})" : "", path);
        }

        /// <summary>
        /// Adds a match to the queue; <paramref name="pbn"/> (an upload) is stored in its folder first, and a
        /// seeded match (<see cref="MatchJob.Seed"/>) is dealt there.
        /// </summary>
        /// <summary>
        /// Queues a match that another program has a name for (<see cref="MatchJob.Reference"/>), or returns the one it made
        /// before under that name: a program that got no answer can ask again.
        /// </summary>
        public async Task<MatchJob> EnqueueOnceAsync(MatchJob job, Stream? pbn)
        {
            if (job.Reference == null) return await EnqueueAsync(job, pbn).ConfigureAwait(false);
            await _once.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_gate)
                    if (_jobs.FirstOrDefault(j => j.Reference == job.Reference) is { } made) return Clone(made);
                return await EnqueueAsync(job, pbn).ConfigureAwait(false);
            }
            finally { _once.Release(); }
        }
        private readonly SemaphoreSlim _once = new(1, 1);

        public async Task<MatchJob> EnqueueAsync(MatchJob job, Stream? pbn)
        {
            job.Id = Guid.NewGuid().ToString("N")[..12];
            job.CreatedUtc = DateTime.UtcNow;
            job.State = MatchState.Queued;
            job.Folder = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Safe(job.Home)}-vs-{Safe(job.Away)}-{job.Id[..4]}";
            Directory.CreateDirectory(FolderOf(job));
            if (pbn != null)
            {
                await using var file = File.Create(Path.Combine(FolderOf(job), "boards.pbn"));
                await pbn.CopyToAsync(file).ConfigureAwait(false);
            }
            else if (job.Seed != null && job.BoardsFile == null)
            {
                // Dealt now, not when it starts: a bad seed or a missing dealer shows at once, and the
                // boards are on disk (and in the rerun) whatever happens to the dealer later.
                await DealAsync(job.Seed, job.Boards, job.Session, Path.Combine(FolderOf(job), "boards.pbn")).ConfigureAwait(false);
                job.First = 1;
            }
            lock (_gate)
            {
                _jobs.Add(job);
                Save();
            }
            _wake.Release();
            return Clone(job);
        }

        /// <summary>
        /// Queues a round robin: every planned match goes on the queue now, in round order, so the matches
        /// that come after it wait for it to finish. <paramref name="pbn"/> (an upload) is kept once, in the
        /// event's folder, and every match reads it from there.
        /// </summary>
        public async Task<RoundRobinEvent> EnqueueEventAsync(RoundRobinEvent evt, IReadOnlyList<PlannedMatch> plan, Stream? pbn)
        {
            evt.Id = Guid.NewGuid().ToString("N")[..12];
            evt.CreatedUtc = DateTime.UtcNow;
            evt.Folder = $"{DateTime.Now:yyyyMMdd-HHmmss}-rr-{evt.Engines.Count}-{evt.Id[..4]}";
            Directory.CreateDirectory(FolderOf(evt));
            string? boardsFile = null;
            if (pbn != null)
            {
                await using (var file = File.Create(Path.Combine(FolderOf(evt), "boards.pbn")))
                    await pbn.CopyToAsync(file).ConfigureAwait(false);
                boardsFile = Path.Combine("events", evt.Folder, "boards.pbn");
            }
            // A seeded event deals its boards into its folder once: one file for all, or one per round
            // (SquareDeal's session = the round) when every round has its own boards.
            var roundFiles = new Dictionary<int, string>();
            if (pbn == null && evt.Seed != null)
            {
                foreach (int round in plan.Select(p => evt.NewBoardsEachRound ? p.Round : 0).Distinct())
                {
                    string name = round == 0 ? "boards.pbn" : $"boards-r{round}.pbn";
                    await DealAsync(evt.Seed, evt.Boards, round == 0 ? null : round, Path.Combine(FolderOf(evt), name)).ConfigureAwait(false);
                    roundFiles[round] = Path.Combine("events", evt.Folder, name);
                }
            }
            var jobs = new List<MatchJob>();
            int no = 0;
            foreach (var p in plan)
            {
                int dealt = evt.NewBoardsEachRound ? p.Round : 0;
                bool seeded = roundFiles.ContainsKey(dealt);
                var job = new MatchJob
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    CreatedUtc = DateTime.UtcNow,
                    State = MatchState.Queued,
                    // The plan pairs entries ("BBA=BBA-Sayc"); the job plays the engine on the entry's card.
                    Home = RoundRobinEvent.EngineOf(p.Home),
                    Away = RoundRobinEvent.EngineOf(p.Away),
                    HomeCard = evt.CardOf(p.Home),
                    AwayCard = evt.CardOf(p.Away),
                    Boards = evt.Boards,
                    First = seeded ? 1 : p.First,
                    Start = seeded ? 1 : p.Start,
                    Seed = seeded ? evt.Seed : null,
                    Session = seeded && dealt != 0 ? dealt : null,
                    PbnName = evt.PbnName,
                    BoardsFile = seeded ? roundFiles[dealt] : boardsFile,
                    Title = evt.Title,
                    Pace = evt.Pace,
                    ParallelRooms = evt.ParallelRooms,
                    IndependentRooms = evt.IndependentRooms,
                    TimePerBoard = evt.TimePerBoard,
                    Stream = evt.Stream,
                    EventId = evt.Id,
                    Round = p.Round,
                    MatchNo = ++no,
                    BridgerezEvent = evt.BridgerezEvent,
                    TournamentStage = evt.BridgerezEvent != null ? "round_robin" : null,
                    // A robot entered on two cards is two teams.
                    TournamentHomeName = evt.BridgerezEvent != null ? evt.Label(p.Home) : null,
                    TournamentAwayName = evt.BridgerezEvent != null ? evt.Label(p.Away) : null,
                };
                if (evt.Parallel) ToPool(job, evt);
                job.Folder = $"{evt.Folder}-r{p.Round}-{Safe(p.Home)}-vs-{Safe(p.Away)}";
                Directory.CreateDirectory(FolderOf(job));
                jobs.Add(job);
            }
            lock (_gate)
            {
                _events.Add(evt);
                _jobs.AddRange(jobs);
                SaveEvents();
                Save();
            }
            _wake.Release();
            return Clone(evt);
        }

        /// <summary>
        /// A parallel round robin's match (<see cref="RoundRobinEvent.Parallel"/>): in the pool, unstreamed, and -- when the
        /// event streams -- free to go on the live page while the streamed lane is idle.
        /// </summary>
        internal static void ToPool(MatchJob job, RoundRobinEvent evt)
        {
            job.Parallel = true;
            job.Stream = false;
            job.StreamFallback = evt.Stream;
        }

        /// <summary>
        /// Turns a round robin that plays one match after another into a parallel one: its QUEUED matches join the
        /// pool (<see cref="ToPool"/>); a match already playing carries on where it is. False when there is no such event.
        /// </summary>
        public bool MakeEventParallel(string id)
        {
            lock (_gate)
            {
                var evt = _events.FirstOrDefault(e => e.Id == id);
                if (evt == null) return false;
                evt.Parallel = true;
                foreach (var job in _jobs.Where(j => j.EventId == id && j.State == MatchState.Queued))
                    ToPool(job, evt);
                SaveEvents();
                Save();
            }
            _wake.Release();
            return true;
        }

        public List<RoundRobinEvent> Events()
        {
            lock (_gate) return _events.Select(Clone).ToList();
        }

        public RoundRobinEvent? FindEvent(string id)
        {
            lock (_gate) return _events.FirstOrDefault(e => e.Id == id) is { } e ? Clone(e) : null;
        }

        /// <summary>An event's matches in their order.</summary>
        public List<MatchJob> MatchesOf(string eventId)
        {
            lock (_gate) return _jobs.Where(j => j.EventId == eventId).OrderBy(j => j.MatchNo).Select(Clone).ToList();
        }

        /// <summary>
        /// Stops a round robin: its queued matches come off the queue and the one playing is stopped (its
        /// finished boards stay in its PBN, and Continue carries a single match on). The results so far stay.
        /// </summary>
        public bool CancelEvent(string id)
        {
            MatchJob? running = null;
            lock (_gate)
            {
                var evt = _events.FirstOrDefault(e => e.Id == id);
                if (evt == null) return false;
                evt.Cancelled = true;
                foreach (var j in _jobs.Where(j => j.EventId == id && j.State == MatchState.Queued))
                {
                    j.State = MatchState.Cancelled;
                    j.EndedUtc = DateTime.UtcNow;
                }
                running = _jobs.FirstOrDefault(j => j.EventId == id && j.State == MatchState.Running);
                SaveEvents();
                Save();
            }
            if (running != null) Cancel(running.Id);
            return true;
        }

        /// <summary>Stops a running match (the board in play is lost; the PBN keeps the finished ones) or takes a queued one off the queue.</summary>
        public bool Cancel(string id)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return false;
                if (job.State == MatchState.Queued)
                {
                    job.State = MatchState.Cancelled;
                    job.Postponed = false;
                    job.Waiting = null;
                    job.EndedUtc = DateTime.UtcNow;
                    Save();
                    return true;
                }
                if (job.State == MatchState.Running && _processes.TryGetValue(job.Id, out var process))
                {
                    job.State = MatchState.Cancelled;   // the exit handler keeps this state
                    Save();
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    return true;
                }
                return false;
            }
        }

        /// <summary>
        /// From now on a failed board of this match is voided and the match goes on (<see cref="MatchJob.VoidFailures"/>),
        /// and it plays the rest offline. A running match is stopped and queued at once to carry on from its PBN: the
        /// boards played to the end are kept, the board in play is played again -- and, failing again, voided.
        /// Returns null when done, else why not.
        /// </summary>
        public string? VoidFailures(string id, string? team = null)
        {
            MatchJob? job;
            lock (_gate)
            {
                job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return "No such match.";
                if (job.State is not (MatchState.Running or MatchState.Queued))
                    return $"A {job.State.ToString().ToLowerInvariant()} match is not playing: set this when you Continue it.";
                // The team penalised for the void boards: named, or the engine of the technical pause.
                team ??= job.Technical?.Engine;
                if (team == null || !(team.Equals(job.Home, StringComparison.OrdinalIgnoreCase) || team.Equals(job.Away, StringComparison.OrdinalIgnoreCase)))
                    return $"Name the team whose robot fails (?team={job.Home} or ?team={job.Away}): it gets the void-board penalty.";
                job.VoidPenaltyTeam = team.Equals(job.Home, StringComparison.OrdinalIgnoreCase) ? job.Home : job.Away;
                job.VoidFailures = true;
                job.OffAir = true;
                if (job.State == MatchState.Queued)
                {
                    // Queued (also one restored paused after a restart): it starts with the new switch.
                    if (job.Paused && job.Technical != null) { job.Paused = false; job.Technical = null; job.Waiting = null; }
                    try { File.Delete(Path.Combine(FolderOf(job), "pause")); } catch (IOException) { }
                }
                else if (_processes.TryGetValue(job.Id, out var process))
                {
                    _requeue.Add(job.Id);
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                }
                Save();
            }
            LeavePage(job);
            _log.LogWarning("Match {Id} ({Title}): failed boards are voided from now on; it plays the rest offline.", job.Id, job.Title);
            _wake.Release();
            return null;
        }

        /// <summary>Closes a stopped, interrupted or failed match for good, so Continue cannot restart it. Returns null when closed, else why not.</summary>
        public string? Close(string id)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return "No such match.";
                if (job.State is not (MatchState.Cancelled or MatchState.Interrupted or MatchState.Failed))
                    return $"A {job.State.ToString().ToLowerInvariant()} match cannot be closed (only a stopped one: Stop it first).";
                job.Closed = true;
                Save();
                return null;
            }
        }

        /// <summary>
        /// Whether a match is done with, so archiving it hides nothing that wants action: finished, closed,
        /// or removed from the queue before it started. A stopped, interrupted or failed match still offers
        /// Continue / Close, so it is Closed first; a running or queued one is never archived.
        /// </summary>
        public static bool CanArchive(MatchJob job) =>
            job.State is not (MatchState.Running or MatchState.Queued)
            && (job.State == MatchState.Finished || job.Closed || job.StartedUtc == null);

        /// <summary>Archives a match (or, with <paramref name="archived"/> false, brings it back). Returns null when done, else why not.</summary>
        public string? SetArchived(string id, bool archived)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return "No such match.";
                if (archived && !CanArchive(job))
                    return $"A {job.State.ToString().ToLowerInvariant()} match that is not closed cannot be archived (Continue or Close it first).";
                job.Archived = archived;
                Save();
                return null;
            }
        }

        /// <summary>
        /// Archives every match <see cref="CanArchive"/> allows that ended (or, never started, was created)
        /// more than <paramref name="days"/> days ago -- except a finished match with void boards, which still
        /// offers its replay. Returns how many it archived.
        /// </summary>
        public int ArchiveOlderThan(int days)
        {
            var cutoff = DateTime.UtcNow.AddDays(-days);
            lock (_gate)
            {
                int n = 0;
                foreach (var job in _jobs.Where(j => !j.Archived && CanArchive(j) && !(j.State == MatchState.Finished && j.Void > 0)
                                                     && (j.EndedUtc ?? j.CreatedUtc) < cutoff))
                {
                    job.Archived = true;
                    n++;
                }
                if (n > 0) Save();
                return n;
            }
        }

        /// <summary>
        /// Puts a stopped, interrupted or failed match back on the queue to carry on where it stopped:
        /// the next run gets SeatMatch's --resume with the match's PBN, keeps every board played to the
        /// end, plays the rest (and the void ones), and writes the joined match to a new PBN. A match
        /// stopped before it finished a board has no PBN to resume, so it starts over. Returns null when
        /// queued, else why not.
        /// </summary>
        /// <param name="offStream">Carry it on without streaming it, so it plays beside the streamed match
        /// rather than queueing behind it.</param>
        public string? Continue(string id, bool offStream = false)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return "No such match.";
                // A FINISHED match is continued only to replay its void boards (a knockout match gets no result until it has).
                bool replayVoid = job.State == MatchState.Finished && job.Void > 0;
                if (job.State is not (MatchState.Cancelled or MatchState.Interrupted or MatchState.Failed) && !replayVoid)
                    return $"A {job.State.ToString().ToLowerInvariant()} match cannot be continued.";
                if (job.Closed)
                    return "This match was closed, so it is not carried on. Start a new match instead.";
                // Stopped before it finished a board, there is nothing to keep: the run starts the match over.
                PrepareContinue(job, ResumablePbn(job));
                // A Continue plays: a pause file left by the stopped run would hold SeatMatch while the row says Running.
                try { File.Delete(Path.Combine(FolderOf(job), "pause")); } catch (IOException) { }
                if (offStream) job.Stream = false;
                // Continuing a match of a stopped round robin takes the event up again (its standings stream).
                if (job.EventId != null && _events.FirstOrDefault(e => e.Id == job.EventId) is { Cancelled: true } evt)
                {
                    evt.Cancelled = false;
                    SaveEvents();
                }
                Save();
            }
            _wake.Release();
            return null;
        }

        /// <summary>
        /// Plays an ended match again as a NEW match: the same engines, the same boards (the same generated deals,
        /// or a copy of the same boards file from the same board) and the same settings, titled "Home v Away (rerun)".
        /// The original is left as it is. A replay is always a single match: a round robin's or a teams
        /// tournament's match is replayed outside its event, so the standings and the site are untouched.
        /// <paramref name="stream"/> null keeps the original's choice (a parallel match was not streamed).
        /// Returns the new job, or why not.
        /// </summary>
        /// <param name="onAir">Off the stream, but put on the live page whenever the streamed lane is idle (<see cref="MatchJob.StreamFallback"/>).</param>
        public async Task<(MatchJob? Job, string? Error)> ReplayAsync(string id, bool? stream = null, bool onAir = false)
        {
            MatchJob src;
            string? boardsPath = null;
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return (null, "No such match.");
                if (job.State is MatchState.Queued or MatchState.Running)
                    return (null, $"A {job.State.ToString().ToLowerInvariant()} match cannot be replayed until it has ended.");
                src = Clone(job);
                if (job.PbnName != null)
                    boardsPath = job.BoardsFile != null ? Path.Combine(_options.DataDir, job.BoardsFile) : Path.Combine(FolderOf(job), "boards.pbn");
            }
            if (boardsPath != null && !File.Exists(boardsPath))
                return (null, $"The match's boards file is gone ({boardsPath}), so it cannot be replayed.");
            var replay = new MatchJob
            {
                Home = src.Home,
                Away = src.Away,
                // The same cards as the match it repeats.
                HomeCard = src.HomeCard,
                AwayCard = src.AwayCard,
                Boards = src.Boards,
                First = src.First,
                Start = src.Start,
                // A seeded match is dealt again from its seed (the same boards).
                Seed = src.PbnName == null ? src.Seed : null,
                Session = src.PbnName == null ? src.Session : null,
                PbnName = src.PbnName,
                // A field table is played again as a field table, on the same field.
                EntrantSeat = src.EntrantSeat,
                // A match from a file is shown again, as it was.
                Recorded = src.Recorded,
                CarryHome = src.Recorded ? src.CarryHome : 0,
                CarryAway = src.Recorded ? src.CarryAway : 0,
                Title = src.Recorded ? src.Title : src.EntrantSeat != null ? $"{src.Away} against the field (rerun)" : $"{src.Home} v {src.Away} (rerun)",
                Pace = src.Pace,
                ParallelRooms = src.ParallelRooms,
                IndependentRooms = src.IndependentRooms,
                TimePerBoard = src.TimePerBoard,
                Stream = src.Recorded || (!onAir && (stream ?? (src.Stream && !src.Parallel))),
                StreamFallback = onAir && !src.Recorded,
                MailOwners = src.MailOwners,
                LiveDd = src.LiveDd,
                IgnoreHours = src.IgnoreHours,
                // A rerun plays the same servers as the match it repeats.
                UseBackup = src.UseBackup,
            };
            await using var pbn = boardsPath != null ? File.OpenRead(boardsPath) : null;
            var queued = await EnqueueAsync(replay, pbn).ConfigureAwait(false);
            _log.LogInformation("Replay of {Id} ({Home} v {Away}) queued as {New}", id, src.Home, src.Away, queued.Id);
            return (queued, null);
        }

        /// <summary>Queues <paramref name="job"/> to carry on from <paramref name="from"/> (a PBN in its folder), or, null, to start over.</summary>
        private static void PrepareContinue(MatchJob job, string? from)
        {
            job.ResumeFrom = from;
            job.Continued++;
            job.State = MatchState.Queued;
            job.Paused = false;
            job.HoursPaused = false;
            job.Waiting = null;
            job.Technical = null;
            job.TechnicalStreak = 0;
            job.TechnicalSinceUtc = null;
            job.EndedUtc = null;
            job.ExitCode = null;
            job.Error = null;
            job.HomeImps = job.AwayImps = job.Played = job.Total = null;
            job.FieldResult = null;
            job.Live = null;
            job.Void = 0;
            job.Wall = null;
            // A new run: the site gets its state and result afresh (TournamentReported compares the run).
            job.TournamentStateSent = null;
            // ... and a new review once it finishes; one still running for the old run is dropped when it ends.
            job.Analysis = null;
            job.AnalysisFile = null;
            job.AnalysisError = null;
        }

        /// <summary>
        /// The newest PBN of the match that holds at least one board: the latest run's, or -- when that
        /// run was stopped before it finished a board, so its file was never written -- the one it resumed.
        /// </summary>
        private string? ResumablePbn(MatchJob job)
        {
            foreach (string? name in new[] { job.Pbn ?? FirstPbnName(job), job.ResumeFrom })
            {
                if (name == null) continue;
                var file = new FileInfo(Path.Combine(FolderOf(job), name));
                if (file.Exists && file.Length > 0) return name;
            }
            return null;
        }

        private static string FirstPbnName(MatchJob job) => $"{Safe(job.Home)}-vs-{Safe(job.Away)}.pbn";

        /// <summary>The PBN holding the whole match (the latest continuation's), or null for a job never started.</summary>
        public string? MatchPbnPath(MatchJob job)
        {
            lock (_gate)
            {
                var j = _jobs.FirstOrDefault(x => x.Id == job.Id) ?? job;
                return j.Pbn == null && j.StartedUtc == null ? null : Path.Combine(FolderOf(j), j.Pbn ?? FirstPbnName(j));
            }
        }

        /// <summary>Records what the teams tournament sync has written for a job.</summary>
        public void MarkTournament(string id, Action<MatchJob> change)
        {
            lock (_gate)
            {
                if (_jobs.FirstOrDefault(j => j.Id == id) is not { } job) return;
                change(job);
                Save();
            }
        }

        /// <summary>
        /// Applies the play mode the site now gives a teams tournament match to its job, as long as the job
        /// is still QUEUED and not picked up to play: 'live' moves it to the streamed lane, 'parallel' to the pool, 'offline' takes it
        /// off the queue (closed, nothing more reported) -- only if it never started, since a continued match
        /// already has boards played here. Returns what happened, so the sync can answer the site.
        /// </summary>
        public PlayModeChange ApplyPlayMode(string id, string mode)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                // Picked up: it starts with the lane it had. Changed now, a pool match would be started off the live
                // page and yet count as streamed, so neither side filed it in the past matches (Brill v MortyAINovel,
                // December round robin).
                if (job == null || job.State != MatchState.Queued || _pickedUp.Contains(id)) return PlayModeChange.TooLate;
                if (mode == ModeOf(job)) return PlayModeChange.Unchanged;
                switch (mode)
                {
                    case "live": job.Stream = true; job.Parallel = false; break;
                    case "parallel": job.Stream = false; job.Parallel = true; break;
                    case "offline" when job.StartedUtc == null:
                        job.State = MatchState.Cancelled;
                        job.Closed = true;
                        job.TournamentWithdrawn = true;
                        job.EndedUtc = DateTime.UtcNow;
                        break;
                    default: return PlayModeChange.TooLate;
                }
                Save();
            }
            _wake.Release();
            return mode == "offline" ? PlayModeChange.Withdrawn : PlayModeChange.Moved;
        }

        /// <summary>The tournament play mode a job plays under: 'parallel' in the pool, else 'live' (a lane).</summary>
        public static string ModeOf(MatchJob job) => job.Parallel ? "parallel" : "live";

        /// <summary>
        /// What a streamed teams-tournament match's live page links to (SeatMatch --watch-link): the tournament
        /// on the site -- in the knockout its Matches tab, where the stages are, else its Standings -- as the
        /// 'Full results' button does for a round robin of our own. Null for a match of no tournament, or with
        /// no site configured. The address is the site's own deep link (<c>#tournament?tournamentId=..&amp;tab=..</c>).
        /// </summary>
        public static (string Url, string Text)? TournamentLink(MatchJob job, string? siteUrl)
        {
            if (job.TournamentUrl != null) return (job.TournamentUrl, "Event standings");
            if (string.IsNullOrEmpty(job.TournamentId) || string.IsNullOrWhiteSpace(siteUrl)) return null;
            string root = siteUrl.TrimEnd('/') + "/#tournament?tournamentId=" + Uri.EscapeDataString(job.TournamentId);
            bool knockout = job.TournamentStage is { Length: > 0 } stage && stage != "round_robin";
            return knockout ? (root + "&tab=matches", "Knockout standings") : (root, "Tournament standings");
        }

        /// <summary>
        /// Pauses between boards (SeatMatch's --pause-file: the current board finishes first) or resumes.
        /// </summary>
        /// <summary>Double dummy on the live tables for this match; told to the live host at once if it is on the stream now.</summary>
        public bool SetLiveDd(string id, bool on)
        {
            bool now;
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null) return false;
                job.LiveDd = on;
                Save();
                now = job.State == MatchState.Running && OnStream(job);
            }
            if (now) _ = PublishLiveDdAsync(on, CancellationToken.None);
            return true;
        }

        /// <summary>The live host's host.dd (<c>POST /publish-dd</c>). Never fatal: a host that is down shows no DD.</summary>
        private async Task PublishLiveDdAsync(bool on, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return;
            string root = _options.PublishUrl.EndsWith('/') ? _options.PublishUrl : _options.PublishUrl + "/";
            try
            {
                using var r = await LiveHost.PostAsync($"{root}publish-dd?on={(on ? 1 : 0)}", null, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _log.LogWarning("Live host: double dummy not set: {Message}", ex.Message);
            }
        }

        /// <summary>
        /// The pace (ms between decisions on the live page), changed while the match plays or waits in the queue. A
        /// running match is told through its folder's <c>pace</c> file, which SeatMatch re-reads (<c>--pace-file</c>) --
        /// the next decision already plays at the new pace. Kept on the job, so Continue and Replay play it too.
        /// </summary>
        public bool SetPace(string id, int pace)
        {
            pace = Math.Clamp(pace, 0, 10000);
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null || job.State is not (MatchState.Running or MatchState.Queued)) return false;
                job.Pace = pace;
                if (job.State == MatchState.Running)
                {
                    string file = Path.Combine(FolderOf(job), "pace");
                    try { File.WriteAllText(file + ".tmp", pace.ToString(System.Globalization.CultureInfo.InvariantCulture)); File.Move(file + ".tmp", file, overwrite: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning("Pace not changed for {Id}: {Message}", id, ex.Message); return false; }
                }
                _log.LogInformation("Pace of {Title}: {Pace} ms", job.Title, pace);
                Save();
                return true;
            }
        }

        /// <summary>
        /// SeatMatch paused <paramref name="job"/> for a technical problem on <paramref name="board"/> (it wrote the
        /// pause file itself): the row says why, the mailer tells the operator and the engine's owner
        /// (RequestMail.cs), and <see cref="ResumeTechnicalAsync"/> carries it on when the engine answers again.
        /// </summary>
        private void OnTechnicalPause(MatchJob job, string board, string reason, IEnumerable<EngineDef> engines)
        {
            string readable = Readable(reason);
            string? engine = EngineAtFault(reason, engines);
            var requests = RequestUrls(reason, engines.FirstOrDefault(e => e.Name == engine));
            var now = DateTime.UtcNow;
            lock (_gate)
            {
                if (job.Paused && job.Technical != null) return;   // the other room, in the same pause
                job.TechnicalStreak++;
                if (job.TechnicalStreak == 1 || job.TechnicalSinceUtc == null) job.TechnicalSinceUtc = now;
                job.Technical = new TechnicalPause
                {
                    Board = board,
                    Reason = readable,
                    Engine = engine,
                    Requests = requests,
                    AtUtc = now,
                    SinceUtc = job.TechnicalSinceUtc.Value,
                    Streak = job.TechnicalStreak,
                    ResumeAfterUtc = now + TechnicalWait(job.TechnicalStreak),
                };
                job.Paused = true;
                job.HoursPaused = false;
                job.OffAir = true;   // the rest is played offline; PutOnAir gives the page to the next match
                job.Waiting = $"Paused: technical problem on board {board} -- {readable}. "
                    + (engine != null ? $"Resumes by itself when {engine} answers again (board {board} is played again)."
                                      : $"Press Resume when it is fixed (board {board} is played again).");
                Save();
            }
            LeavePage(job);
            _log.LogWarning("Match {Id} paused for a technical problem on board {Board}: {Reason}", job.Id, board, readable);
        }

        /// <summary>
        /// Carries on the matches paused for a technical problem whose engine answers again: once its wait is over
        /// (<see cref="TechnicalWait"/>), a <c>GET</c> of the engine's URLs (<see cref="EngineHealth.ProbeAsync"/>,
        /// not its cache: the pause is newer than any result there). Down: asked again a minute later. An engine
        /// that is not checked (<c>"healthCheck": false</c>) is resumed when the wait is over. An engine whose hours
        /// have closed meanwhile is handed to the hours, which resume it when they open.
        /// </summary>
        private async Task ResumeTechnicalAsync(IReadOnlyList<EngineDef> engines, DateTime utc, CancellationToken token)
        {
            List<(MatchJob Job, EngineDef? Engine)> due;
            lock (_gate)
                due = _jobs.Where(j => j.State == MatchState.Running && j.Paused && j.Technical is { Engine: not null } t && utc >= t.ResumeAfterUtc)
                           .Select(j => (j, engines.FirstOrDefault(e => e.Name.Equals(j.Technical!.Engine, StringComparison.OrdinalIgnoreCase))?.For(j)))
                           .ToList();
            foreach (var (job, engine) in due)
            {
                if (engine == null) continue;   // no longer in engines.json: the operator's to resume
                if (!job.IgnoreHours && ClosedEngines(job, engines, utc) is { } closed)
                {
                    lock (_gate)
                    {
                        job.Technical = null;
                        job.HoursPaused = true;
                        job.Waiting = $"Paused for opening hours: {closed}";
                        Save();
                    }
                    _log.LogInformation("Match {Id}: technical pause handed to the engine hours ({Closed}).", job.Id, closed);
                    continue;
                }
                string? problem = engine.HealthCheck ? await _health.ProbeAsync(engine, token).ConfigureAwait(false) : null;
                if (problem != null)
                {
                    lock (_gate) if (job.Technical != null) job.Technical.ResumeAfterUtc = utc + TimeSpan.FromMinutes(1);
                    continue;
                }
                if (SetPaused(job.Id, false))
                    _log.LogInformation("Match {Id} resumed: {Engine} answers again after its technical problem.", job.Id, engine.Name);
            }
        }

        public bool SetPaused(string id, bool paused)
        {
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null || job.State != MatchState.Running) return false;
                string file = Path.Combine(FolderOf(job), "pause");
                if (paused) File.WriteAllText(file, "delete this file to resume");
                else if (File.Exists(file)) File.Delete(file);
                job.Paused = paused;
                // The operator's own Pause or Resume takes the match out of the hours' hands.
                job.HoursPaused = false;
                if (!paused)
                {
                    job.Waiting = null;
                    job.Technical = null;   // resumed: the failed board is played again
                }
                Save();
                return true;
            }
        }

        /// <summary>
        /// The engines of <paramref name="job"/> that are outside their hours at <paramref name="utc"/>, with when
        /// they open, as one line ("DownTwo closed until Tue 06:00 (open 06:00-12:00, arena time)"); null when every
        /// engine may play. An engine missing from the catalog does not block (RunAsync reports it).
        /// </summary>
        internal static string? ClosedEngines(MatchJob job, IReadOnlyList<EngineDef> engines, DateTime utc)
        {
            if (job.IgnoreHours) return null;
            var closed = job.Robots.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(n => engines.FirstOrDefault(e => e.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                .Where(e => e?.OpeningHours != null && !e.IsOpen(utc))
                .Select(e => $"{e!.Name} {e.OpeningHours!.Describe(utc)}")
                .ToList();
            return closed.Count == 0 ? null : string.Join("; ", closed);
        }

        /// <summary>
        /// The engines of <paramref name="job"/> whose server was down at its last check, with why, as one line
        /// ("Meadowlark is down: HTTP 502 from https://..."); null when none is. A match waits for them rather than
        /// voiding every board (<see cref="EngineHealth"/>).
        /// </summary>
        internal static string? DownEngines(MatchJob job, Func<string, string?> problem)
        {
            var down = job.Robots.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(n => (Name: n, Problem: problem(n)))
                .Where(x => x.Problem != null)
                .Select(x => $"{x.Name} is down: {x.Problem}")
                .ToList();
            return down.Count == 0 ? null : string.Join("; ", down) + " (checked every minute; starts when it answers)";
        }

        /// <summary>Why a queued match cannot start now: an engine outside its hours, or down; null when it can.</summary>
        private string? Blocked(MatchJob job, IReadOnlyList<EngineDef> engines, DateTime utc)
            => job.Postponed ? PostponedText : ClosedEngines(job, engines, utc) ?? DownEngines(job, _health.Problem);

        /// <summary>
        /// Checks the servers of the engines that queued matches wait for -- not those of a match now playing,
        /// whose engines are evidently answering and which a container pair must not be asked anything beside.
        /// Logs each engine that goes down or comes back.
        /// </summary>
        private async Task CheckEnginesAsync(IReadOnlyList<EngineDef> engines, IEnumerable<MatchJob> playing, DateTime utc, CancellationToken token)
        {
            HashSet<string> wanted, busy;
            lock (_gate)
            {
                wanted = new(_jobs.Where(j => j.State == MatchState.Queued && !j.Postponed).SelectMany(j => j.Robots), StringComparer.OrdinalIgnoreCase);
                busy = new(playing.SelectMany(j => j.Robots), StringComparer.OrdinalIgnoreCase);
            }
            var due = engines.Where(e => wanted.Contains(e.Name) && !busy.Contains(e.Name)).ToList();
            if (due.Count == 0) return;
            try
            {
                foreach (var (engine, problem) in await _health.RefreshAsync(due, utc, token).ConfigureAwait(false))
                {
                    if (problem != null) _log.LogWarning("Engine {Engine} is down ({Problem}): its queued matches wait.", engine, problem);
                    else _log.LogInformation("Engine {Engine} answers again: its queued matches may start.", engine);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        /// <summary>
        /// Engine hours, once a pass: a running match whose engine has closed is paused after the board in play,
        /// and one this paused is resumed when every engine is open again. Queued matches get their reason to wait.
        /// </summary>
        private void ApplyHours(IReadOnlyList<EngineDef> engines, DateTime utc)
        {
            var toPause = new List<MatchJob>();
            var toResume = new List<MatchJob>();
            lock (_gate)
            {
                bool changed = false;
                var first = _jobs.Where(j => j.State == MatchState.Running).Concat(TournamentWaiting(engines, utc)).ToList();
                foreach (var job in _jobs.Where(j => j.State is MatchState.Queued or MatchState.Running))
                {
                    if (job.State == MatchState.Queued && job.Postponed)
                    {
                        if (job.Waiting != PostponedText) { job.Waiting = PostponedText; changed = true; }
                        continue;
                    }
                    // Paused for a technical problem: its row keeps saying so; ResumeTechnicalAsync decides.
                    if (job.State == MatchState.Running && job.Technical != null) continue;
                    string? closed = ClosedEngines(job, engines, utc);
                    string? down = job.State == MatchState.Queued ? DownEngines(job, _health.Problem) : null;
                    if (job.State == MatchState.Running)
                    {
                        if (closed != null && !job.Paused) toPause.Add(job);
                        else if (closed == null && job.HoursPaused) toResume.Add(job);
                    }
                    var holder = job.State == MatchState.Queued ? HeldBy(job, first) : null;
                    string? held = holder == null ? null : $"Waiting for the live page: the tournament match {holder.Home} v {holder.Away} {(holder.State == MatchState.Queued ? "comes first" : "is playing")}";
                    string? waiting = closed == null ? (down == null ? held : $"Waiting: {down}")
                        : job.State == MatchState.Queued ? $"Waiting: {closed}"
                        : job.Paused && !job.HoursPaused && !toPause.Contains(job) ? null      // the operator's pause; theirs to resume
                        : $"Paused for opening hours: {closed}";
                    if (waiting != job.Waiting) { job.Waiting = waiting; changed = true; }
                }
                if (changed) Save();
            }
            foreach (var job in toPause)
            {
                if (!SetPaused(job.Id, true)) continue;
                lock (_gate) { job.HoursPaused = true; job.Waiting = $"Paused for opening hours: {ClosedEngines(job, engines, utc)}"; Save(); }
                _log.LogInformation("Match {Id} paused: {Why}", job.Id, job.Waiting);
            }
            foreach (var job in toResume)
            {
                if (SetPaused(job.Id, false)) _log.LogInformation("Match {Id} resumed: its engines' hours are open.", job.Id);
            }
        }

        /// <summary>
        /// The lane a match runs in: the streamed lane (the live page shows one match) or the quiet one.
        /// With no live host configured nothing streams, so everything shares the quiet lane.
        /// </summary>
        private bool OnStream(MatchJob job) => job.Stream && !string.IsNullOrEmpty(_options.PublishUrl);

        /// <summary>
        /// An unstreamed match that may go on the live page while it plays (<see cref="MatchJob.StreamFallback"/>): a
        /// teams tournament's pool match, or a Replay queued with "on the live page when it is idle" -- that one plays
        /// in the quiet lane, which PutOnAir counts like the pool.
        /// </summary>
        private bool OnAirCapable(MatchJob job) => OnAirCapable(job, _options.PublishUrl);
        internal static bool OnAirCapable(MatchJob job, string? publishUrl) => job.StreamFallback && !job.Stream && !job.OffAir && !string.IsNullOrEmpty(publishUrl);

        /// <summary>A tournament's match. Not by its id alone: one that another program asked for has only the name.</summary>
        internal static bool OfTournament(MatchJob job) => !string.IsNullOrEmpty(job.Tournament) || job.TournamentId != null;

        /// <summary>
        /// The tournament match that keeps the live page from <paramref name="job"/>, a queued streamed match of its own; null
        /// when it may start. A tournament's parallel matches take turns on the page while the streamed lane is idle, and a
        /// request accepted then took it from them (2026 Brill Cup, 2026-12-29). Nor may one queued earlier start before a
        /// tournament match that waits for the page (its final, 2026-12-30). A tournament's own streamed match is never
        /// held, and a match that is paused or plays the rest offline holds nothing. <paramref name="first"/>: the matches
        /// playing or starting, and <see cref="TournamentWaiting"/>.
        /// </summary>
        internal static MatchJob? HeldBy(MatchJob job, IEnumerable<MatchJob> first, string? publishUrl)
            => !job.Stream || job.Parallel || OfTournament(job) || string.IsNullOrEmpty(publishUrl) ? null
             : first.Where(j => OfTournament(j) && !j.Paused && !j.Postponed && (OnAirCapable(j, publishUrl) || j.Stream && !j.Parallel && !j.OffAir))
                    .OrderByDescending(j => j.OnAir).ThenBy(j => j.State == MatchState.Queued).FirstOrDefault();

        private MatchJob? HeldBy(MatchJob job, IEnumerable<MatchJob> first) => HeldBy(job, first, _options.PublishUrl);

        /// <summary>The tournament matches in the queue that could start: not postponed, and their robots open and answering. Under the gate.</summary>
        private IEnumerable<MatchJob> TournamentWaiting(IReadOnlyList<EngineDef> engines, DateTime utc)
            => _jobs.Where(j => j.State == MatchState.Queued && OfTournament(j) && Blocked(j, engines, utc) == null);

        /// <summary>
        /// Takes a match off the live page for good: it plays the rest offline, and the next pass of
        /// <see cref="PutOnAir"/> puts another running match there. A streamed match goes on beside the others without being
        /// stopped, and the next streamed one starts. False when there is no such job, or it has no lane to leave: a
        /// recording, which is only there to be shown.
        /// </summary>
        public bool TakeOffAir(string id)
        {
            MatchJob? job;
            bool hadPage;
            lock (_gate)
            {
                job = _jobs.FirstOrDefault(j => j.Id == id);
                if (job == null || job.Recorded) return false;
                bool streamed = OnStream(job) && LeaveLane(job);
                hadPage = streamed || job.OnAir;
                job.OffAir = true;
                if (streamed) WriteOnAirFile(job, false);
                Save();
            }
            LeavePage(job);
            // Else the page went on showing where it was. The next match, if one waits, takes the page from there.
            if (hadPage) _ = PostLiveHostAsync("publish-idle?left=" + job.Id, null, CancellationToken.None);
            _wake.Release();
            _log.LogInformation("Match {Id} ({Title}) plays the rest offline.", job.Id, job.Title);
            return true;
        }

        /// <summary>
        /// A playing streamed match moves to the parallel pool: it counts against the pool's limits from now on, and the lane
        /// loop lets go of its lane. False when it is not one.
        /// </summary>
        internal static bool LeaveLane(MatchJob job)
        {
            if (job.State != MatchState.Running || !job.Stream || job.Parallel) return false;
            job.Stream = false;
            job.Parallel = job.OffAir = job.WasOnAir = true;
            return true;
        }

        private string OnAirFileOf(MatchJob job) => Path.Combine(FolderOf(job), "on-air");

        private void WriteOnAirFile(MatchJob job, bool on)
        {
            string file = OnAirFileOf(job);
            try
            {
                if (on) File.WriteAllText(file, DateTime.UtcNow.ToString("O"));
                else File.Delete(file);
            }
            catch (IOException ex) { _log.LogWarning("Match {Id}: on-air file: {Message}", job.Id, ex.Message); }
        }

        /// <summary>Puts a match on the live page or takes it off (its on-air file), and records it on the job.</summary>
        private void SetOnAir(MatchJob job, bool on)
        {
            WriteOnAirFile(job, on);
            lock (_gate)
            {
                if (job.OnAir == on) return;
                job.OnAir = on;
                if (on) job.WasOnAir = true;
                Save();
            }
            _log.LogInformation(on ? "Match {Id} ({Title}) is on the live page: the streamed lane is idle."
                                   : "Match {Id} ({Title}) is off the live page.", job.Id, job.Title);
        }

        /// <summary>
        /// The match to put on the live page when the streamed lane is idle: among the running matches that may go
        /// on air, a tournament's before any other, then the one with the most boards still to play (the longest left to watch); a tie to the earlier
        /// round, then the one that started first. Null when there is none.
        /// </summary>
        internal static MatchJob? PickOnAir(IEnumerable<MatchJob> running)
            => running.OrderByDescending(OfTournament)
                      .ThenByDescending(j => j.Boards - (j.Live?.Played ?? 0))
                      .ThenBy(j => j.Round)
                      .ThenBy(j => j.StartedUtc ?? DateTime.MaxValue)
                      .FirstOrDefault();

        /// <summary>
        /// Keeps the live page busy: when the streamed lane has nothing running, a running match that may go on
        /// air (<see cref="OnAirCapable"/>) is put there -- one at a time; when the streamed lane starts a
        /// match, whatever is on air comes off first, so the page never shows two. A match that ends or stops is
        /// taken off. Called by the lane loop every pass.
        /// </summary>
        private void PutOnAir(bool streamLaneBusy, bool streamLaneStarting, IEnumerable<MatchJob> active, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return;
            List<MatchJob> onAir;
            lock (_gate) onAir = _jobs.Where(j => j.OnAir).ToList();
            foreach (var j in onAir.Where(j => streamLaneBusy || streamLaneStarting || j.State != MatchState.Running || j.OffAir))
                SetOnAir(j, false);
            if (streamLaneBusy || streamLaneStarting || onAir.Any(j => j.OnAir && !j.OffAir)) return;
            List<MatchJob> candidates;
            lock (_gate) candidates = active.Where(j => j.State == MatchState.Running && !j.Paused && OnAirCapable(j)).ToList();
            if (PickOnAir(candidates) is { } pick)
            {
                SetOnAir(pick, true);
                // A parallel round robin's match on the page: the event's standings name it as playing (the live host
                // sets the event aside for a match it does not name). Not awaited; PublishEventAsync is never fatal.
                if (pick.EventId is { } eventId)
                    _ = Task.Run(async () =>
                    {
                        try { await PublishEventAsync(eventId, pick, token).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is IOException or OperationCanceledException)
                        { _log.LogWarning("Event {Id} not published: {Message}", eventId, ex.Message); }
                    }, CancellationToken.None);
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // One runner per lane: [0] the streamed match, [1] the one off the stream. Beside them the
            // parallel pool, up to MaxParallel. `active` is every runner not yet finished and its job --
            // what the engine limits are counted against. A job's State turns Running only once its process
            // is up, a few awaits into RunAsync, so counting Running jobs could start one twice or put two
            // matches on one container pair.
            var lanes = new Task?[2];
            var active = new Dictionary<Task, MatchJob>();
            Task? wake = null;
            ResumeAnalyses(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                foreach (var done in active.Keys.Where(t => t.IsCompleted).ToList()) active.Remove(done);
                // Taken off the live page while it plays (TakeOffAir): it plays on, and its lane is free for the next.
                if (lanes[0] is { } leaving && active.TryGetValue(leaving, out var left) && !OnStream(left)) lanes[0] = null;
                List<EngineDef> engines;
                try { engines = EngineCatalog.Load(_options.DataDir); }
                catch (InvalidOperationException) { engines = new(); }   // RunAsync reports the broken file on the job

                var now = DateTime.UtcNow;
                await CheckEnginesAsync(engines, active.Values, now, stoppingToken).ConfigureAwait(false);
                ApplyHours(engines, now);
                await ResumeTechnicalAsync(engines, now, stoppingToken).ConfigureAwait(false);

                // Decide under the lock (the picks of this pass count against each other), start outside it.
                var starts = new List<(int Lane, MatchJob Job)>();
                lock (_gate)
                {
                    var busy = active.Values.ToList();
                    var first = busy.Concat(TournamentWaiting(engines, now)).ToList();
                    for (int lane = 0; lane < lanes.Length; lane++)
                    {
                        if (lanes[lane] is { IsCompleted: false }) continue;
                        lanes[lane] = null;
                        bool streamed = lane == 0;
                        // A lane keeps its order: when its next match's engine is busy, the lane waits
                        // rather than starting a later one (a round robin's matches are in round order).
                        // A match whose engine is outside its hours is passed over, not waited for: DownTwo's
                        // request at 13:00 must not hold the live page until 06:00 (engines.json "hours").
                        var next = _jobs.FirstOrDefault(j => j.State == MatchState.Queued && !j.Parallel && OnStream(j) == streamed
                                                            && Blocked(j, engines, now) == null
                                                            && (!streamed || HeldBy(j, first) == null));
                        if (next != null && EnginesFree(next, busy, engines))
                        {
                            starts.Add((lane, next));
                            busy.Add(next);
                        }
                    }
                    // The pool takes queued parallel matches whose engines are free, a round's slowest first
                    // (PoolOrder), while they fit the load budget (FitsLoad). One that does not fit may be
                    // passed only by lighter matches of its own round, so a later round cannot starve it.
                    // A PAUSED match uses no place and no CPU (by hand, for its engine's hours or a technical
                    // problem), so it counts against neither -- seven DownTwo matches held by hand kept the whole round
                    // robin from starting (2026-12-13). It keeps its engines (EnginesFree), so resuming it never finds
                    // a one-table robot double-booked; a resume may take the pool over its limits for a while.
                    int pool = busy.Count(j => j.Parallel && !j.Paused);
                    var queuedPool = _jobs.Where(j => j.State == MatchState.Queued && j.Parallel).ToList();
                    string? heldBatch = null;
                    foreach (var next in queuedPool.Count > 1 ? PoolOrder(queuedPool, EngineRates(_jobs)) : queuedPool)
                    {
                        if (pool >= Math.Max(1, _options.MaxParallel)) break;
                        if (heldBatch != null && BatchOf(next) != heldBatch) break;
                        if (busy.Contains(next) || !EnginesFree(next, busy, engines) || Blocked(next, engines, now) != null) continue;
                        if (pool > 0 && !FitsLoad(next, busy.Where(j => !j.Paused), engines, _options.MaxLoad))
                        {
                            heldBatch ??= BatchOf(next);
                            continue;
                        }
                        starts.Add((-1, next));
                        busy.Add(next);
                        pool++;
                    }
                    foreach (var (_, job) in starts) _pickedUp.Add(job.Id);
                }
                // A match starting on the streamed lane takes the page: anything on air comes off first.
                bool streamStarting = starts.Any(s => s.Lane == 0);
                if (streamStarting) PutOnAir(streamLaneBusy: true, streamLaneStarting: true, active.Values, stoppingToken);
                foreach (var (lane, job) in starts)
                {
                    var task = RunGuardedAsync(job, stoppingToken);
                    active[task] = job;
                    if (lane >= 0) lanes[lane] = task;
                }
                if (!streamStarting) PutOnAir(lanes[0] is { IsCompleted: false }, false, active.Values, stoppingToken);
                PublishScreens(lanes[0] is { IsCompleted: false } streamedTask && active.TryGetValue(streamedTask, out var streamedJob) && OnStream(streamedJob) ? streamedJob : null, now, stoppingToken);
                PublishNext(engines, now, stoppingToken);   // the live page's "Streaming next" (MatchRunner.Next.cs)
                PublishIdle(stoppingToken);                 // and its idle page once nothing is left (MatchRunner.Idle.cs)
                // One wait on the wake signal at a time: a fresh WaitAsync every pass would leave the old ones
                // pending, each swallowing a later Release.
                wake ??= _wake.WaitAsync(TimeSpan.FromSeconds(30), stoppingToken);
                var waits = active.Keys.Append(wake).ToArray();
                try { await Task.WhenAny(waits).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                if (wake.IsCompleted) wake = null;
            }
            // Shutting down: each runner kills its process; wait for them so the job states are saved.
            try { await Task.WhenAll(active.Keys).ConfigureAwait(false); }
            catch (Exception) { }
        }

        /// <summary>
        /// Whether <paramref name="job"/> can start beside <paramref name="active"/>: each of its engines is
        /// below its <see cref="EngineDef.MatchLimit"/>. An engine missing from the catalog does not block --
        /// RunAsync fails the job with the reason.
        /// </summary>
        internal static bool EnginesFree(MatchJob job, IEnumerable<MatchJob> active, IReadOnlyList<EngineDef> engines)
        {
            var running = active.ToList();
            foreach (var name in job.Robots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var engine = engines.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (engine == null || engine.MatchLimit == 0) continue;
                int inUse = running.Count(j => j.Robots.Contains(name, StringComparer.OrdinalIgnoreCase));
                if (inUse >= engine.MatchLimit) return false;
            }
            return true;
        }

        /// <summary>
        /// A match's load on the match PC: its two seats' <see cref="EngineDef.CpuLoad"/> (an engine on both
        /// sides counts twice). An engine missing from the catalog counts 0 -- RunAsync fails it anyway.
        /// </summary>
        internal static double MatchLoad(MatchJob job, IReadOnlyList<EngineDef> engines)
            => job.Robots.Sum(name =>
                engines.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.CpuLoad ?? 0);

        /// <summary>
        /// Whether <paramref name="job"/> fits the load budget beside <paramref name="active"/> (lanes and pool
        /// alike). The pool always lets one match run (it asks only when another pool match is running), so a
        /// match heavier than the whole budget still plays -- alone.
        /// </summary>
        internal static bool FitsLoad(MatchJob job, IEnumerable<MatchJob> active, IReadOnlyList<EngineDef> engines, double budget)
            => active.Sum(j => MatchLoad(j, engines)) + MatchLoad(job, engines) <= budget + 1e-9;

        /// <summary>
        /// The group a queued match is started with: a tournament round (tournament, stage, round), an event
        /// round, or the match alone. The pool finishes taking from one group before the next.
        /// </summary>
        internal static string BatchOf(MatchJob job)
            => job.TournamentId != null ? $"t:{job.TournamentId}:{job.TournamentStage}:{job.Round}"
             : job.EventId != null ? $"e:{job.EventId}:{job.Round}"
             : $"j:{job.Id}";

        /// <summary>Minutes a board, for an engine Match Control has no finished match of.</summary>
        internal const double DefaultMinutesPerBoard = 1.5;

        /// <summary>
        /// The order the pool tries queued parallel matches in: groups (<see cref="BatchOf"/>) in queue order;
        /// within one, the longest expected match first (<see cref="ExpectedMinutes"/>), so a round's slow match
        /// is not the one left running alone at its end; equal ones in queue order.
        /// </summary>
        internal static List<MatchJob> PoolOrder(IReadOnlyList<MatchJob> queued, IReadOnlyDictionary<string, double> rates)
        {
            var rank = new Dictionary<string, int>();
            foreach (var j in queued) rank.TryAdd(BatchOf(j), rank.Count);
            return queued.Select((j, i) => (j, i))
                         .OrderBy(x => rank[BatchOf(x.j)])
                         .ThenByDescending(x => ExpectedMinutes(x.j, rates))
                         .ThenBy(x => x.i)
                         .Select(x => x.j)
                         .ToList();
        }

        /// <summary>A match's expected length: its boards at the slower engine's minutes a board.</summary>
        internal static double ExpectedMinutes(MatchJob job, IReadOnlyDictionary<string, double> rates)
        {
            double Rate(string name) => rates.TryGetValue(name, out double r) ? r : DefaultMinutesPerBoard;
            return Math.Max(1, job.Boards - Math.Max(0, job.Start - 1)) * Math.Max(Rate(job.Home), Rate(job.Away));
        }

        /// <summary>
        /// Each engine's minutes a board: the median over its finished matches of at least four boards (both
        /// engines of a match get its rate; the median keeps one slow opponent from deciding it).
        /// </summary>
        internal static Dictionary<string, double> EngineRates(IEnumerable<MatchJob> jobs)
        {
            var seen = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
            foreach (var j in jobs)
            {
                if (j.State != MatchState.Finished || j.StartedUtc is not DateTime s || j.EndedUtc is not DateTime e
                    || j.Played is not int played || played < 4) continue;
                double rate = (e - s).TotalMinutes / played;
                if (rate <= 0) continue;
                foreach (var name in j.Robots.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!seen.TryGetValue(name, out var list)) seen[name] = list = new List<double>();
                    list.Add(rate);
                }
            }
            return seen.ToDictionary(kv => kv.Key, kv =>
            {
                var r = kv.Value.OrderBy(x => x).ToList();
                return r.Count % 2 == 1 ? r[r.Count / 2] : (r[r.Count / 2 - 1] + r[r.Count / 2]) / 2;
            }, StringComparer.OrdinalIgnoreCase);
        }

        private async Task RunGuardedAsync(MatchJob job, CancellationToken stoppingToken)
        {
            try { await RunAsync(job, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _log.LogError(ex, "Match {Id} failed to run", job.Id);
                lock (_gate)
                {
                    job.State = MatchState.Failed;
                    job.EndedUtc = DateTime.UtcNow;
                    job.Error = ex.Message;
                    job.Warnings.Add(ex.Message);
                    Save();
                }
            }
            finally { lock (_gate) _pickedUp.Remove(job.Id); }
        }

        /// <summary>
        /// A teams tournament linked to a BridgeRez event: adds SeatMatch's <c>--bridgerez</c> so each room is
        /// pushed as it is played, with <c>[Round]</c>/<c>[Stage]</c> on every record (BridgeRez places a game
        /// in the tournament's one event by its round and the robots seated) and no <c>final=1</c> at the
        /// match's end (the event is the whole tournament). Returns the link, whose token the caller puts in
        /// SeatMatch's environment; null = not sent. A lookup that fails is written to run.log and the match
        /// plays without BridgeRez -- a results display never holds up a tournament match.
        /// </summary>
        private async Task<BridgerezLink?> BridgerezArgumentsAsync(MatchJob job, List<string> args, StreamWriter log, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.BridgerezPushUrl)) return null;
            if (job.BridgerezEvent != null)
            {
                // The token may have been taken out of .env since the match was queued: it is played all the same.
                if (string.IsNullOrEmpty(_options.BridgerezToken))
                {
                    await log.WriteLineAsync("BridgeRez: not sent -- there is no BRIDGEREZ_TOKEN.").ConfigureAwait(false);
                    return null;
                }
                var own = new BridgerezLink(job.BridgerezEvent, _options.BridgerezToken);
                AddBridgerez(job, own.Event, args);
                return own;
            }
            if (job.TournamentId == null || BridgerezLookup == null) return null;
            BridgerezLink? link;
            try { link = await BridgerezLookup(job.TournamentId, token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
            {
                if (token.IsCancellationRequested) throw;
                await log.WriteLineAsync($"BridgeRez: not sent -- the tournament's event could not be read ({ex.Message}).").ConfigureAwait(false);
                return null;
            }
            if (link != null) AddBridgerez(job, link.Event, args);
            return link;
        }

        /// <summary>
        /// SeatMatch's arguments for what the PBN says of the tournament, whether or not it is sent to BridgeRez:
        /// its name, the round, the stage and the carry-over.
        /// </summary>
        internal static IEnumerable<string> TournamentArguments(MatchJob job)
        {
            var args = new List<string>();
            if (!string.IsNullOrEmpty(job.Tournament)) args.AddRange(new[] { "--tournament", job.Tournament });
            if (job.Round > 0) args.AddRange(new[] { "--round", job.Round.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            if (!string.IsNullOrEmpty(job.TournamentStage)) args.AddRange(new[] { "--stage", job.TournamentStage });
            args.AddRange(CarryOverArguments(job));
            return args;
        }

        private static string[] CarryOverArguments(MatchJob job) => job.CarryHome == 0 && job.CarryAway == 0 ? Array.Empty<string>()
            : new[] { "--carry-over", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{job.CarryHome:0.##}:{job.CarryAway:0.##}") };

        private void AddBridgerez(MatchJob job, string eventKey, List<string> args)
        {
            args.AddRange(new[] { "--bridgerez", _options.BridgerezPushUrl!.TrimEnd('/') + "/" + Uri.EscapeDataString(eventKey)
                // Said here too: SeatMatch knows the title only of a match on the live page.
                + (job.EventId == null && !string.IsNullOrWhiteSpace(job.Title) ? "?label=" + Uri.EscapeDataString(job.Title) : "") });
            if (!job.LastMatch) args.Add("--bridgerez-no-final");
            var (home, away) = TournamentTeamNames(job);
            // Only names a PBN tag can hold (SeatMatch refuses the rest, which would fail the match) and two different ones.
            static bool Tag(string? s) => !string.IsNullOrWhiteSpace(s) && s.IndexOfAny(new[] { '"', '\r', '\n', '[', ']' }) < 0;
            if (Tag(home) && Tag(away) && home != away) args.AddRange(new[] { "--bridgerez-home-name", home, "--bridgerez-away-name", away });
        }

        /// <summary>
        /// (null, null) when neither says.
        /// </summary>
        internal static (string? Home, string? Away) TournamentTeamNames(MatchJob job)
        {
            if (!string.IsNullOrWhiteSpace(job.TournamentHomeName) && !string.IsNullOrWhiteSpace(job.TournamentAwayName))
                return (job.TournamentHomeName, job.TournamentAwayName);
            string? title = job.Title;
            int colon = title?.IndexOf(": ", StringComparison.Ordinal) ?? -1;
            if (title == null || colon < 0) return (null, null);
            string teams = title[(colon + 2)..];
            int v = teams.IndexOf(" v ", StringComparison.Ordinal);
            if (v <= 0 || v + 3 >= teams.Length) return (null, null);
            return (teams[..v].Trim(), teams[(v + 3)..].Trim());
        }

        /// <summary>
        /// Asks both engines which build they are (<see cref="EngineVersions"/>), adds what is new to
        /// <see cref="MatchJob.EngineVersions"/> (saved), and returns the line for run.log.
        /// </summary>
        private async Task<string> RecordVersionsAsync(MatchJob job, EngineDef home, EngineDef away, CancellationToken token)
        {
            var asked = await Task.WhenAll(EngineVersions.ProbeAsync(home, token), EngineVersions.ProbeAsync(away, token)).ConfigureAwait(false);
            lock (_gate)
            {
                bool changed = EngineVersions.Add(job, job.Home, asked[0]) | EngineVersions.Add(job, job.Away, asked[1]);
                if (changed) Save();
            }
            return $"{job.Home} {asked[0] ?? "(none reported)"}, {job.Away} {asked[1] ?? "(none reported)"}";
        }

        private async Task RunAsync(MatchJob job, CancellationToken stoppingToken)
        {
            string dir = FolderOf(job);
            // A continued run writes a new file: --out may not be the PBN --resume reads, and the earlier
            // file stays as it was until the new one holds the whole match.
            string outName = job.Continued == 0 ? FirstPbnName(job) : $"{Path.GetFileNameWithoutExtension(FirstPbnName(job))}-cont{job.Continued}.pbn";
            string outFile = Path.Combine(dir, outName);
            if (job.Recorded)
            {
                await using var shown = new StreamWriter(LogOf(job), append: true, Encoding.UTF8) { AutoFlush = true };
                await RunSeatMatchAsync(job, dir, outName, outFile, await RecordedArgumentsAsync(job, dir, outFile, shown).ConfigureAwait(false), shown, null, null, null, stoppingToken).ConfigureAwait(false);
                return;
            }
            var engines = EngineCatalog.Load(_options.DataDir);
            var home = (engines.FirstOrDefault(e => e.Name.Equals(job.Home, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"'{job.Home}' is no longer on the list of robots.")).For(job);
            var away = (engines.FirstOrDefault(e => e.Name.Equals(job.Away, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"'{job.Away}' is no longer on the list of robots.")).For(job);

            await using var log = new StreamWriter(LogOf(job), append: true, Encoding.UTF8) { AutoFlush = true };

            // Which card each team reads the other with -- the first thing to check when a result looks wrong.
            await log.WriteLineAsync(TeamArguments.Describe(home, away, job.HomeCard, job.AwayCard)).ConfigureAwait(false);
            await log.WriteLineAsync(TeamArguments.Describe(away, home, job.AwayCard, job.HomeCard)).ConfigureAwait(false);
            // How each side reads the other's card: exact, nearest, generic or nothing.
            await log.WriteLineAsync("Cards: " + CardAlignment.For(home, away, job.AwayCard, _cards.ReadsOf(home))).ConfigureAwait(false);
            await log.WriteLineAsync("Cards: " + CardAlignment.For(away, home, job.HomeCard, _cards.ReadsOf(away))).ConfigureAwait(false);
            // Which build each engine plays (job.EngineVersions): asked again when the match ends, so an
            // update while the closing hours paused it (06:00-06:30) shows as a second build.
            await log.WriteLineAsync("Robot versions at start: " + await RecordVersionsAsync(job, home, away, stoppingToken).ConfigureAwait(false)).ConfigureAwait(false);

            var args = new List<string>();
            string boardsPbn = job.BoardsFile != null ? Path.Combine(_options.DataDir, job.BoardsFile) : Path.Combine(dir, "boards.pbn");
            if (job.PbnName != null || job.Seed != null) args.AddRange(new[] { "--pbn", boardsPbn, "--start", job.Start.ToString() });
            else args.AddRange(new[] { "--first", job.First.ToString() });
            if (job.ResumeFrom != null)
            {
                await log.WriteLineAsync($"===== Continued ({job.Continued}) at {DateTime.Now:yyyy-MM-dd HH:mm:ss}: carrying on from {job.ResumeFrom} =====").ConfigureAwait(false);
                args.AddRange(new[] { "--resume", Path.Combine(dir, job.ResumeFrom) });
            }
            args.AddRange(new[] { "--boards", job.Boards.ToString(), "--out", outFile, "--pause-file", Path.Combine(dir, "pause"),
                                  "--no-pause-key", "--no-replay-prompt", "--no-audit", "--report-live", "--time-per-board", job.TimePerBoard.ToString(),
                                  });
            // A failed board pauses the match and is played again on resume, never voided (OnTechnicalPause) --
            // unless the match was told to void them (VoidFailures): SeatMatch then voids it, as nobody is asked.
            if (!job.VoidFailures) args.Add("--pause-on-failure");
            // A field table is one room: no room flags; its boards are the field, which it is scored against.
            if (job.EntrantSeat != null) args.AddRange(new[] { "--entrant-seat", job.EntrantSeat, "--field-scoring" });
            else if (job.ParallelRooms) args.Add(job.IndependentRooms ? "--independent-rooms" : "--parallel-rooms");
            // The admin token fetches the Brill.Service decision logs; without one the fetch would only fail.
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BRILL_ADMIN_TOKEN"))) args.Add("--no-service-logs");
            if (job.Stream && !string.IsNullOrEmpty(_options.PublishUrl))
            {
                int ofMatches;
                lock (_gate) ofMatches = job.EventId == null ? 0 : _jobs.Count(j => j.EventId == job.EventId);
                string title = job.EventId != null ? $"{job.Title} - match {job.MatchNo} of {ofMatches}" : job.Title;
                // The job id as the live host's match id, as FilePastAsync files an unstreamed match: the past match is
                // then /past/<job id>/, which the request list links to.
                // The on-air file is there from the start; TakeOffAir deletes it, and the match plays on off the page.
                args.AddRange(new[] { "--publish", _options.PublishUrl, "--watch-title", title, "--watch-board-from", "1", "--match-id", job.Id,
                                      "--on-air-file", OnAirFileOf(job) });
                WriteOnAirFile(job, true);
                if (job.Pace > 0) args.AddRange(new[] { "--watch-pace", job.Pace.ToString() });
                // The Pace box on a running match writes this file; SeatMatch re-reads it (SetPace). Written here
                // first, so a stale file from an earlier run of this folder cannot override the job's pace.
                string paceFile = Path.Combine(dir, "pace");
                File.WriteAllText(paceFile, job.Pace.ToString(System.Globalization.CultureInfo.InvariantCulture));
                args.AddRange(new[] { "--pace-file", paceFile });
                if (TournamentLink(job, _options.SiteUrl) is { } link)
                    args.AddRange(new[] { "--watch-link", link.Url, "--watch-link-text", link.Text });
            }
            else if (OnAirCapable(job))
            {
                // Published, but only while its on-air file exists: off the page (and unpaced) until the streamed
                // lane falls idle and PutOnAir picks it. The file reflects job.OnAir, so a continued match keeps it.
                args.AddRange(new[] { "--publish", _options.PublishUrl!, "--watch-title", job.Title, "--watch-board-from", "1",
                                      "--match-id", job.Id, "--on-air-file", OnAirFileOf(job) });
                if (job.Pace > 0) args.AddRange(new[] { "--watch-pace", job.Pace.ToString() });
                if (TournamentLink(job, _options.SiteUrl) is { } link)
                    args.AddRange(new[] { "--watch-link", link.Url, "--watch-link-text", link.Text });
                job.Beside = false;   // PublishScreens puts it there again
                WriteOnAirFile(job, job.OnAir);
            }
            args.AddRange(TournamentArguments(job));
            var bridgerez = await BridgerezArgumentsAsync(job, args, log, stoppingToken).ConfigureAwait(false);
            args.AddRange(TeamArguments.For("home", home, away, job.HomeCard, job.AwayCard, _cards.ReadsOf(home)));
            args.AddRange(TeamArguments.For("away", away, home, job.AwayCard, job.HomeCard, _cards.ReadsOf(away)));
            await RunSeatMatchAsync(job, dir, outName, outFile, args, log, home, away, bridgerez, stoppingToken).ConfigureAwait(false);
        }

        /// <summary>SeatMatch's arguments for a match that is shown from its file (<see cref="MatchJob.Recorded"/>).</summary>
        private async Task<List<string>> RecordedArgumentsAsync(MatchJob job, string dir, string outFile, StreamWriter log)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) throw new InvalidOperationException("There is no live page to show the match on (LIVEHOST_PUBLISH_URL).");
            string pace = job.Pace.ToString(System.Globalization.CultureInfo.InvariantCulture), paceFile = Path.Combine(dir, "pace");
            await File.WriteAllTextAsync(paceFile, pace).ConfigureAwait(false);
            var args = new List<string>
            {
                "--replay", Path.Combine(dir, "boards.pbn"), "--out", outFile, "--publish", _options.PublishUrl, "--watch-title", job.Title, "--match-id", job.Id,
                "--watch-pace", pace, "--pace-file", paceFile, "--pause-file", Path.Combine(dir, "pause"),
            };
            args.AddRange(CarryOverArguments(job));
            if (job.IndependentRooms) args.Add("--independent-rooms");
            if (job.ResumeFrom != null)
            {
                await log.WriteLineAsync($"===== Continued ({job.Continued}) at {DateTime.Now:yyyy-MM-dd HH:mm:ss}: carrying on from {job.ResumeFrom} =====").ConfigureAwait(false);
                args.AddRange(new[] { "--resume", Path.Combine(dir, job.ResumeFrom) });
            }
            return args;
        }

        /// <summary>Runs SeatMatch for the match and follows it to its end. <paramref name="home"/>, <paramref name="away"/>: null when no robots play.</summary>
        private async Task RunSeatMatchAsync(MatchJob job, string dir, string outName, string outFile, List<string> args, StreamWriter log,
                                             EngineDef? home, EngineDef? away, BridgerezLink? bridgerez, CancellationToken stoppingToken)
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            psi.ArgumentList.Add(_options.SeatMatch);
            foreach (var a in args) psi.ArgumentList.Add(a);
            // The push token in SeatMatch's environment (its default BRIDGEREZ_TOKEN), never on the command line.
            if (bridgerez != null) psi.Environment["BRIDGEREZ_TOKEN"] = bridgerez.Token;
            await log.WriteLineAsync("Abra.SeatMatch " + string.Join(' ', args.Select(Quote))).ConfigureAwait(false);
            await log.WriteLineAsync("").ConfigureAwait(false);

            // The round robin's standings, naming this match as the one playing, before it starts.
            // A parallel event's match is not the one on the page as it starts: PutOnAir names the one it puts there.
            if (job.EventId != null && !job.Parallel) await PublishEventAsync(job.EventId, job, stoppingToken).ConfigureAwait(false);
            // The live tables' double dummy follows the match on the stream.
            if (OnStream(job)) await PublishLiveDdAsync(job.LiveDd, stoppingToken).ConfigureAwait(false);

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var result = new ParsedResult(job.CarryHome, job.CarryAway);
            object logGate = new();
            DataReceivedEventHandler onLine = (_, e) =>
            {
                if (e.Data == null) return;
                lock (logGate)
                {
                    log.WriteLine(e.Data);
                    result.Read(e.Data);
                }
                // The running score, for the teams tournament's live result. Taken AFTER logGate is let
                // go: the end of the run holds _gate and then logGate, so nesting them the other way
                // round here could deadlock. Not saved to jobs.json per board -- the next Save carries it.
                if (ParseField(e.Data) is { } fieldLine)
                    lock (_gate) job.FieldResult = fieldLine.Text;
                if (ParseLive(e.Data) is { } live)
                    lock (_gate)
                    {
                        // A board played: the next technical pause starts a new run (mailed, short wait).
                        if (job.Live is { } before && live.Played > before.Played) job.TechnicalStreak = 0;
                        job.Live = live;
                    }
                if (home != null && away != null && ParseTechnicalPause(e.Data) is { } failed)
                    OnTechnicalPause(job, failed.Board, failed.Reason, new[] { home, away });
            };
            process.OutputDataReceived += onLine;
            process.ErrorDataReceived += onLine;

            DateTime runStartedUtc = DateTime.UtcNow;
            lock (_gate)
            {
                process.Start();
                process.StandardInput.Close();   // nobody at the keyboard
                _processes[job.Id] = process;
                job.State = MatchState.Running;
                job.StartedUtc ??= DateTime.UtcNow;   // a continued match keeps its start
                job.Pbn = outName;
                Save();
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _log.LogInformation("Match {Id} started: {Home} vs {Away}, {Boards} boards", job.Id, job.Home, job.Away, job.Boards);

            try { await process.WaitForExitAsync(stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw;
            }
            process.WaitForExit();   // drains the output events
            bool requeue;
            lock (_gate) requeue = _requeue.Remove(job.Id);
            if (requeue)
            {
                // Stopped by VoidFailures to start again with the new switch: carried on from its PBN, not a result.
                lock (_gate)
                {
                    _processes.Remove(job.Id);
                    PrepareContinue(job, ResumablePbn(job));
                    Save();
                }
                try { File.Delete(Path.Combine(dir, "pause")); } catch (IOException) { }
                process.Dispose();
                await log.WriteLineAsync($"===== Stopped at {DateTime.Now:yyyy-MM-dd HH:mm:ss} to carry on voiding failed boards =====").ConfigureAwait(false);
                _log.LogInformation("Match {Id} queued again to carry on, voiding failed boards", job.Id);
                _wake.Release();
                return;
            }
            if (home != null && away != null) await log.WriteLineAsync("Robot versions at end: " + await RecordVersionsAsync(job, home, away, stoppingToken).ConfigureAwait(false)).ConfigureAwait(false);

            lock (_gate)
            {
                job.ExitCode = process.ExitCode;
                job.EndedUtc = DateTime.UtcNow;
                job.Paused = false;
                job.HoursPaused = false;
                job.Waiting = null;
                job.Technical = null;
                lock (logGate)
                {
                    job.BridgerezResult = result.Bridgerez;
                    job.HomeImps = result.HomeImps;
                    job.AwayImps = result.AwayImps;
                    job.Played = result.Played;
                    job.Total = result.Total;
                    job.Void = result.Void;
                    job.Wall = result.Wall;
                    // The team whose engine voided boards loses the penalty (VoidPenaltyTeam).
                    var (hp, ap) = VoidPenalty(job, result.Void);
                    if (job.HomeImps != null) job.HomeImps -= hp;
                    if (job.AwayImps != null) job.AwayImps -= ap;
                    // A field table scores no IMPs: its result is its standing against the field.
                    if (job.EntrantSeat != null && result.Field != null)
                    {
                        job.FieldResult = result.Field;
                        job.Played = result.FieldPlayed ?? job.Boards;
                        job.Total = result.FieldBoards ?? job.Boards;
                    }
                    if (job.State != MatchState.Cancelled)
                        job.State = job.HomeImps != null || (job.EntrantSeat != null && result.Field != null) ? MatchState.Finished : MatchState.Failed;
                    if (job.State == MatchState.Failed)
                        job.Error = result.Error ?? $"SeatMatch ended (exit code {process.ExitCode}) without a result -- see run.log.";
                    // A finished match with void boards says why, under its state: otherwise a match where no board
                    // played (an engine refusing every request) shows as Finished with no reason at all.
                    else if (job.State == MatchState.Finished && result.VoidReasons.Count > 0)
                        job.Error = VoidSummary(result.VoidReasons);
                }
                _processes.Remove(job.Id);
                Save();
            }
            try { File.Delete(Path.Combine(dir, "pause")); } catch (IOException) { }
            if (OnStream(job)) WriteOnAirFile(job, false);   // LeavePage does it for the others
            process.Dispose();
            _log.LogInformation("Match {Id} ended: {State}, exit {Exit}", job.Id, job.State, job.ExitCode);

            // Played on after it was deleted from the past matches: it is filed there again.
            lock (_gate) if (job.PastDeleted) { job.PastDeleted = false; Save(); }
            // A completed match goes into the live host's past matches. The host files one it saw finish, so for a
            // match on the page it is asked first: a final state that never reached it must not cost the list the match.
            if (job.State == MatchState.Finished && job.Played is int played && played > 0 && played == job.Total
                && !((OnStream(job) || job.OnAir || job.Beside) && await FiledByHostAsync(job, runStartedUtc, stoppingToken).ConfigureAwait(false)))
                await FilePastAsync(job, outFile, stoppingToken).ConfigureAwait(false);

            // The review runs beside whatever plays next; the result is already on the page and in jobs.json.
            if (job.State == MatchState.Finished && job.Played is > 0) StartAnalysis(job.Id, stoppingToken);

            if (job.EventId != null)
            {
                WriteStandings(job.EventId);
                // In a parallel event another of its matches may be on the page now: the standings keep naming it.
                MatchJob? stillOnAir = null;
                if (job.Parallel)
                    lock (_gate) stillOnAir = _jobs.FirstOrDefault(j => j.EventId == job.EventId && j.Id != job.Id && j.OnAir && j.State == MatchState.Running) is { } o ? Clone(o) : null;
                await PublishEventAsync(job.EventId, stillOnAir, stoppingToken).ConfigureAwait(false);
                // The break keeps the result and the standings on the stream before the event's next match
                // (a lane's; a pool match's break would only hold a pool place).
                int pause;
                lock (_gate)
                {
                    var evt = _events.FirstOrDefault(e => e.Id == job.EventId);
                    bool more = !job.Parallel && _jobs.FirstOrDefault(j => j.State == MatchState.Queued && !j.Postponed && !j.Parallel && OnStream(j) == OnStream(job))?.EventId == job.EventId;
                    pause = evt != null && more ? evt.BreakSeconds : 0;
                }
                if (pause > 0) await Task.Delay(TimeSpan.FromSeconds(pause), stoppingToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Whether the live host has filed this run of a streamed match. False, with a warning, when it has not or
        /// does not answer: <see cref="FilePastAsync"/> then files it (the same id, so a double costs nothing).
        /// </summary>
        private async Task<bool> FiledByHostAsync(MatchJob job, DateTime runStartedUtc, CancellationToken token)
        {
            try
            {
                string index = await LiveHost.GetStringAsync(LiveRoot + "past/index.json", token).ConfigureAwait(false);
                if (FiledSince(index, job.Id, runStartedUtc)) return true;
                _log.LogWarning("Match {Id} ({Title}) was streamed, but the live host has not filed it; filing it from here.", job.Id, job.Title);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !token.IsCancellationRequested))
            {
                _log.LogWarning("Match {Id}: the past matches could not be read ({Message}); filing it from here.", job.Id, ex.Message);
            }
            return false;
        }

        /// <summary>
        /// Whether the host's <c>past/index.json</c> has the match, finished no earlier than <paramref name="sinceUtc"/>:
        /// a finished match continued to replay its void boards is already there with its earlier result.
        /// </summary>
        internal static bool FiledSince(string indexJson, string id, DateTime sinceUtc)
        {
            using var index = JsonDocument.Parse(indexJson);
            long since = new DateTimeOffset(sinceUtc).ToUnixTimeMilliseconds();
            return index.RootElement.ValueKind == JsonValueKind.Array && index.RootElement.EnumerateArray().Any(p =>
                p.TryGetProperty("id", out var i) && i.ValueEquals(id)
                && p.TryGetProperty("finishedAt", out var f) && f.TryGetInt64(out long at) && at >= since);
        }

        /// <summary>
        /// Files a completed match the live host has not filed itself in its past matches: SeatMatch
        /// <c>--past-state</c> turns its PBN into the final state the page would have shown (the job id as the
        /// match id, so a refile replaces it), posted to <c>/publish-past</c>. A streamed match normally needs
        /// none of this -- the host files it when its final state arrives (<see cref="FiledByHostAsync"/>).
        /// Never fatal: a host that is down costs the list this match.
        /// </summary>
        private async Task FilePastAsync(MatchJob job, string pbn, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl) || !File.Exists(pbn)) return;
            string state = Path.Combine(FolderOf(job), "past-state.json");
            try
            {
                var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                var args = new List<string> { _options.SeatMatch, "--past-state", pbn, "--out", state, "--match-id", job.Id };
                if (!string.IsNullOrEmpty(job.Title)) args.AddRange(new[] { "--watch-title", job.Title });
                args.AddRange(CarryOverArguments(job));
                foreach (var a in args) psi.ArgumentList.Add(a);
                using (var p = Process.Start(psi) ?? throw new InvalidOperationException("SeatMatch did not start."))
                {
                    string output = await p.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false) + await p.StandardError.ReadToEndAsync(token).ConfigureAwait(false);
                    await p.WaitForExitAsync(token).ConfigureAwait(false);
                    if (p.ExitCode != 0 || !File.Exists(state)) throw new InvalidOperationException($"SeatMatch --past-state failed ({p.ExitCode}): {output.Trim()}");
                }
                string root = _options.PublishUrl.EndsWith('/') ? _options.PublishUrl : _options.PublishUrl + "/";
                long finishedAt = new DateTimeOffset(job.EndedUtc ?? DateTime.UtcNow).ToUnixTimeMilliseconds();
                using var content = new ByteArrayContent(await File.ReadAllBytesAsync(state, token).ConfigureAwait(false));
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                using var r = await LiveHost.PostAsync($"{root}publish-past?finishedAt={finishedAt}", content, token).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"the live host answered {(int)r.StatusCode}");
                _log.LogInformation("Match {Id} filed in the past matches.", job.Id);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException or TaskCanceledException
                                       or System.ComponentModel.Win32Exception)
            {
                _log.LogWarning("Match {Id} not filed in the past matches: {Message}", job.Id, ex.Message);
            }
            finally
            {
                try { File.Delete(state); } catch (IOException) { }
            }
        }

        internal sealed class ParsedResult(decimal carryHome = 0, decimal carryAway = 0)
        {
            public int? HomeImps, AwayImps, Played, Total;
            public int Void;
            public string? Wall;
            public string? Bridgerez;
            /// <summary>A field table's final standing (FIELD RESULT), and the boards it played of the field's.</summary>
            public string? Field;
            public int? FieldPlayed, FieldBoards;
            /// <summary>The last error line of the run, for a run that fails.</summary>
            public string? Error;
            /// <summary>Why each board went void ("Board 1, Open room: HTTP 400 from ..."), from the list under "N VOID board(s)".</summary>
            public readonly List<string> VoidReasons = [];
            private bool _inVoidList;

            public void Read(string line)
            {
                if (ParseError(line) is { } error) { Error = error; return; }
                if (_inVoidList)
                {
                    if (VoidReasonLine.Match(line) is { Success: true } v) { VoidReasons.Add(v.Groups[2].Value); return; }
                    if (!line.StartsWith(' ') || line.Trim().Length == 0) _inVoidList = false;   // a continuation line ("(retried once; ...") is skipped
                }
                if (ParseField(line) is { Final: true } field)
                {
                    Field = field.Text;
                    if (FieldPlayedLine.Match(field.Text) is { Success: true } p)
                    {
                        FieldPlayed = int.Parse(p.Groups[1].Value);
                        FieldBoards = int.Parse(p.Groups[2].Value);
                    }
                    return;
                }
                var m = ResultLine.Match(line);
                if (m.Success)
                {
                    // SeatMatch's result includes the carry-over, which may hold half IMPs; the boards' own never do.
                    HomeImps = (int)(decimal.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) - carryHome);
                    AwayImps = (int)(decimal.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) - carryAway);
                    Played = int.Parse(m.Groups[3].Value);
                    Total = int.Parse(m.Groups[4].Value);
                    return;
                }
                if ((m = VoidLine.Match(line)).Success) { Void = int.Parse(m.Groups[1].Value); _inVoidList = true; }
                else if ((m = WallLine.Match(line)).Success) Wall = m.Groups[1].Value;
                else if ((m = BridgerezLine.Match(line)).Success) Bridgerez = m.Groups[1].Value;
            }
        }

        private void Save()
        {
            string tmp = _jobsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_jobs, Json));
            File.Move(tmp, _jobsFile, overwrite: true);
        }

        private void SaveEvents()
        {
            string tmp = _eventsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_events, Json));
            File.Move(tmp, _eventsFile, overwrite: true);
        }

        private static T Clone<T>(T o) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(o))!;

        // ------------------------------------------------------------------ The event on the live page
        //
        // Before a match it names that match as "playing" -- the live host sets the event aside for a match it
        // does not name -- and after it "playing" is null, with "final" once every match of the event has a
        // result. Never fatal: a live host that is down costs the stream its standings, not the round robin.

        private async Task PublishEventAsync(string eventId, MatchJob? playing, CancellationToken token)
        {
            if (string.IsNullOrEmpty(_options.PublishUrl)) return;
            RoundRobinEvent? evt;
            List<MatchJob> matches;
            lock (_gate)
            {
                evt = _events.FirstOrDefault(e => e.Id == eventId);
                if (evt == null || !evt.Stream) return;
                evt = Clone(evt);
                matches = _jobs.Where(j => j.EventId == eventId).OrderBy(j => j.MatchNo).Select(Clone).ToList();
            }
            string root = _options.PublishUrl.EndsWith('/') ? _options.PublishUrl : _options.PublishUrl + "/";
            var done = matches.Where(RoundRobinPlan.Scored).ToList();

            // Each finished match's PBN, so the page's robot view can offer it. Small files, re-sent each time:
            // the host overwrites, and a restarted controller needs no record of what it sent.
            var uploaded = new HashSet<string>();
            foreach (var m in done)
            {
                string? pbn = m.Pbn ?? FirstPbnName(m);
                string path = Path.Combine(FolderOf(m), pbn);
                if (!File.Exists(path)) continue;
                string name = RoundRobinPlan.EventFileName(m);
                try
                {
                    using var content = new ByteArrayContent(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
                    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
                    using var r = await LiveHost.PostAsync(root + "publish-event-file?name=" + Uri.EscapeDataString(name), content, token).ConfigureAwait(false);
                    if (r.IsSuccessStatusCode) uploaded.Add(name);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { _log.LogWarning("The live host did not take {Name}: {Message}", name, ex.Message); }
            }

            var next = matches.FirstOrDefault(m => m.State == MatchState.Queued && m.Id != playing?.Id);
            bool final = playing == null && matches.Count > 0 && done.Count == matches.Count;
            var body = new Dictionary<string, object?>
            {
                ["title"] = evt.Title,
                ["total"] = matches.Count,
                ["done"] = done.Count,
                ["final"] = final,
                // Every team is named by its entry's label ("BBA (BBA-Sayc)" on a card of its choice, else the
                // plain name), unique in the event even with one robot on two cards. The playing match also says
                // what SeatMatch calls its teams (homeTeam / awayTeam), which is what the live scoresheet shows,
                // so the page can find their rows.
                ["playing"] = playing == null ? null : TeamNames(playing) is var (homeTeam, awayTeam) ? new
                {
                    home = evt.Label(evt.HomeOf(playing)), away = evt.Label(evt.AwayOf(playing)), index = playing.MatchNo,
                    homeTeam, awayTeam,
                } : null,
                ["next"] = next == null ? null : new { home = evt.Label(evt.HomeOf(next)), away = evt.Label(evt.AwayOf(next)) },
                // robot / card: the engine and its chosen card, for the page to draw the card beside the name.
                ["standings"] = RoundRobinPlan.Standings(evt, matches).Select(s => new
                {
                    engine = evt.Label(s.Engine), robot = RoundRobinEvent.EngineOf(s.Engine), card = evt.CardOf(s.Engine),
                    vp = s.Vp, net = s.Net, matches = s.Matches,
                }),
                ["results"] = done.Select(m =>
                {
                    string name = RoundRobinPlan.EventFileName(m);
                    return new { home = evt.Label(evt.HomeOf(m)), away = evt.Label(evt.AwayOf(m)), homeImps = m.HomeImps, awayImps = m.AwayImps, played = m.Played, file = uploaded.Contains(name) ? name : null };
                }),
            };
            try
            {
                using var content = JsonContent.Create(body, options: new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
                using var r = await LiveHost.PostAsync(root + "publish-event", content, token).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) _log.LogWarning("The live host refused the event: HTTP {Status}", (int)r.StatusCode);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { _log.LogWarning("The live host did not take the event: {Message}", ex.Message); }
        }

        /// <summary>What SeatMatch names a match's two teams (TeamArguments.TeamName): the names on the live scoresheet.</summary>
        private (string Home, string Away) TeamNames(MatchJob job)
        {
            try
            {
                var engines = EngineCatalog.Load(_options.DataDir);
                if (engines.FirstOrDefault(e => e.Name == job.Home) is { } h && engines.FirstOrDefault(e => e.Name == job.Away) is { } a)
                    return (TeamArguments.TeamName("home", h, a, job.HomeCard, job.AwayCard), TeamArguments.TeamName("away", a, h, job.AwayCard, job.HomeCard));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException) { }
            return (job.Home, job.Away);
        }

        /// <summary>The standings as text in the event's folder (standings.txt), rewritten after every match.</summary>
        private void WriteStandings(string eventId)
        {
            RoundRobinEvent evt;
            List<MatchJob> matches;
            lock (_gate)
            {
                if (_events.FirstOrDefault(e => e.Id == eventId) is not { } e) return;
                evt = Clone(e);
                matches = _jobs.Where(j => j.EventId == eventId).OrderBy(j => j.MatchNo).Select(Clone).ToList();
            }
            var sb = new StringBuilder();
            sb.AppendLine($"{evt.Title} -- {matches.Count(RoundRobinPlan.Scored)} of {matches.Count} matches, {evt.Boards} boards each"
                          + (evt.NewBoardsEachRound ? ", new boards each round" : ", the same boards in every match"));
            sb.AppendLine();
            sb.AppendLine("Standings (WBF VP, 20-point scale, over the boards each match played)");
            int w = Math.Max(8, evt.Engines.Max(e => evt.Label(e).Length) + 3);
            sb.AppendLine($"{"#",3}  {"Robot".PadRight(w)}{"VP",8} {"Net IMPs",9} {"Matches",8}");
            int pos = 0;
            foreach (var s in RoundRobinPlan.Standings(evt, matches))
                sb.AppendLine($"{(s.Matches > 0 ? (++pos).ToString() : ""),3}  {evt.Label(s.Engine).PadRight(w)}{s.Vp,8:0.00} {s.Net,9:+#;-#;0} {s.Matches,8}");
            sb.AppendLine();
            sb.AppendLine("Matches");
            foreach (var m in matches)
            {
                string boards = m.Seed != null ? $"seed {m.Seed}{(m.Session != null ? $", set {m.Session}" : "")}"
                    : m.BoardsFile != null ? $"boards {m.Start}-{m.Start + m.Boards - 1} of the file" : $"deals {m.First}-{m.First + m.Boards - 1}";
                string result = RoundRobinPlan.Scored(m) ? $"{m.HomeImps} - {m.AwayImps} over {m.Played}{(m.Void > 0 ? $" ({m.Void} void)" : "")}" : m.State.ToString();
                sb.AppendLine($"  R{m.Round,-3} {evt.Label(evt.HomeOf(m))} v {evt.Label(evt.AwayOf(m))}  ({boards})  {result}");
            }
            try { File.WriteAllText(Path.Combine(FolderOf(evt), "standings.txt"), sb.ToString()); }
            catch (IOException ex) { _log.LogWarning("standings.txt not written: {Message}", ex.Message); }
        }

        private static string Safe(string s) => new string(s.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());

        private static string Quote(string s) => s.Contains(' ') || s.Length == 0 ? "\"" + s + "\"" : s;
    }
}
