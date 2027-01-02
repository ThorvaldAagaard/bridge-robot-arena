using System.Globalization;
using System.Text;
using System.Text.Json;
using Abra.Pbn;
using Abra.Cli;
using SeatApi;
using Abra.SeatMatch;

namespace Abra.SeatMatch
{
    /// <summary>
    /// A headless duplicate match between two engines that speak the Seat Robot API (the Seat Robot API). No
    /// Table Manager, no GUI, no tournament: two base URLs, a board count, and an IMP result.
    ///
    /// <para>Everything about the table -- whose turn it is, when the auction ends, who declares,
    /// what a trick is worth, and the validation that rejects an illegal call or a revoke -- is
    /// <see cref="RobotTableSession"/>, the Robot Table page's own session, linked as source.
    /// This program is the match around it: two rooms with the seats swapped, the IMP
    /// arithmetic, the timing, and the PBN.</para>
    /// </summary>
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            CliArgs.UsagePrinter = PrintUsage;
            if (args is ["--version"]) { Console.WriteLine(Abra.Shared.AbraInfo.Title); return 0; }

            if (args.Contains("--help") || args.Contains("-h") || args.Length == 0)
            {
                PrintUsage();
                return 0;
            }

            CliArgs.Validate(args, KnownFlags, FlagsTakingValue, maxPositionals: 0);
            if (args.Contains("--write-boards")) return WriteBoardsOnly(args);
            if (args.Contains("--past-state")) return PastStateOnly(args);
            if (args.Contains("--replay")) return await MatchReplay.RunAsync(args);
            var opts = ParseArgs(args);
            if (args.Contains("--show-cards"))
                return await ShowCards.RunAsync(opts.Home, opts.Away, "Abra.SeatMatch cards", Console.Out, CancellationToken.None);
            CarryOver = (opts.CarryHome, opts.CarryAway);

            IReadOnlyList<MatchBoard> boards;
            try
            {
                boards = LoadBoards(opts);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }

            if (boards.Count == 0)
            {
                Console.Error.WriteLine("Error: no boards to play.");
                return 1;
            }

            // --field-scoring: the board file is a field, and the table is scored against it as it plays.
            FieldScoring.FieldTable? field = null;
            if (opts.FieldScoring)
            {
                try { field = LoadField(opts.PbnPath!, opts.EntrantSeat!.Value); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException)
                {
                    Console.Error.WriteLine($"Error: {ex.Message}");
                    return 1;
                }
            }

            // --resume: the boards the earlier run finished are taken off the list, and their
            // records and scores carry into this run's PBN and result. What is left -- the boards
            // it never reached, and the ones it voided -- is played as usual.
            // The WHOLE match's list is kept for the live page: --watch-board-from numbers a board by
            // its place in the match, so a resumed run's board 187 must not be shown as board 1 of 582.
            var matchBoards = boards;
            ResumedMatch? resume = null;
            if (opts.ResumePath != null)
            {
                try
                {
                    resume = ResumedMatch.Load(opts.ResumePath, boards, opts.Home.Name, opts.Away.Name,
                        duplicate: !opts.SingleRoom && opts.EntrantSeat == null);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException)
                {
                    Console.Error.WriteLine($"Error: {ex.Message}");
                    return 1;
                }
                boards = boards.Where(b => !resume.IsCarried(b.Number)).ToList();
                if (boards.Count == 0)
                {
                    Console.WriteLine($"Nothing to resume: all {resume.Boards.Count} boards of this run are already played in {opts.ResumePath}.");
                    return 0;
                }
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);

            // The live viewer (--watch): both tables and the scoresheet in a browser, for following
            // a match or streaming it. Started before any engine, so a stream shows the match as
            // starting during the minutes a rule tree takes to load instead of a dead page.
            using var watch = opts.WatchPort != null || opts.PublishUrl != null
                ? new MatchWatchServer(opts.WatchPort, opts.PublishUrl, opts.Home.Name, opts.Away.Name, matchBoards.Count,
                    duplicate: !opts.SingleRoom && opts.EntrantSeat == null, matchId: opts.MatchId, onAirFile: opts.OnAirFile)
                {
                    PaceMs = opts.WatchPaceMs,
                    PaceFile = string.IsNullOrWhiteSpace(opts.PaceFile) ? null : opts.PaceFile,
                    Title = opts.WatchTitle,
                    Link = opts.WatchLink,
                    LinkText = opts.WatchLinkText,
                    BoardLabels = opts.WatchBoardFrom is int from
                        ? matchBoards.Select((b, i) => (b.Number, Label: (from + i).ToString(CultureInfo.InvariantCulture)))
                            .GroupBy(x => x.Number).ToDictionary(g => g.Key, g => g.First().Label)
                        : null,
                    CarryHome = opts.CarryHome,
                    CarryAway = opts.CarryAway,
                    TimePerBoard = opts.TimePerBoardSeconds > 0 ? TimeSpan.FromSeconds(opts.TimePerBoardSeconds) : null,
                    // Beside the PBN, so a --resume of this file finds the clocks of its boards.
                    ClockFile = string.IsNullOrWhiteSpace(opts.OutPath) ? null : ClockFileFor(opts.OutPath),
                    Field = field,
                    BoardDeals = field == null ? null
                        : matchBoards.GroupBy(b => b.Number).ToDictionary(g => g.Key, g => g.First().DealString),
                }
                : null;

            // The keyboard trigger is offered only on a real console: with stdin redirected
            // (a scripted run, output piped to a file) ReadKey THROWS rather than blocking, so
            // the watcher would spin. The file trigger works in every case, which is why it is
            // the one seat-match.cmd wires up by default.
            var pause = new PauseController(opts.PauseFile, watchKeyboard: !opts.NoPauseKey && !Console.IsInputRedirected);
            // Created here rather than at first use so the pause gate can stop it: a paused hour
            // must not be billed to the board that happens to follow it.
            var runClock = new System.Diagnostics.Stopwatch();

            string outPath = string.IsNullOrWhiteSpace(opts.OutPath) ? $"seatmatch_{stamp}.pbn" : opts.OutPath;
            // The file is only rewritten when the run ends, so an in-place resume would work --
            // until a crash, which would leave the earlier run's boards as the only copy of
            // themselves, half overwritten. The new file is the joined match and the old one is left alone.
            if (resume != null && string.Equals(Path.GetFullPath(outPath), Path.GetFullPath(resume.Path), StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"Error: --out {outPath} is the file --resume reads. Write the joined match to a new file; the earlier one is left untouched.");
                return 1;
            }

            // Only a Brill.Service seat leaves logs behind on a server; a Lia or Table Manager team
            // has nothing to fetch.
            using ServiceLogCollector? serviceLogs =
                !opts.NoServiceLogs && (opts.Home.Kind == SeatRobotKind.BrillService || opts.Away.Kind == SeatRobotKind.BrillService)
                    ? CreateServiceLogCollector(opts, outPath)
                    : null;

            // Started before anything prints, so the console log holds the whole run -- a started
            // service's wait included -- and disposed as Main unwinds, after the PBN and the summary
            // are written, on every exit path; that is when it builds the zip.
            using MatchPackage? package = opts.NoPackage ? null : MatchPackage.Start(outPath, serviceLogs?.Folder);

            if (opts.ReportDir != null)
                package?.SetReport(opts.ReportDir, opts.ReportLabel ?? "seatmatch", opts.Home.Name, opts.Away.Name);

            // --<side>-engine-config: once the services answer, turn the saved config into the patch each one
            // runs and check it runs exactly that. Not started on a mismatch.
            try
            {
                if (opts.HomeEngineConfig != null)
                    opts.Home = await EngineConfigPatch.ApplyAsync(opts.Home, opts.HomeEngineConfig, "home", Console.Out, CancellationToken.None);
                if (opts.AwayEngineConfig != null)
                    opts.Away = await EngineConfigPatch.ApplyAsync(opts.Away, opts.AwayEngineConfig, "away", Console.Out, CancellationToken.None);
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException or TaskCanceledException)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                Console.Error.WriteLine("The match was not started.");
                return 1;
            }

            // A void board asks whether to play it again -- but only where someone can answer. A
            // redirected run, a scheduled one, or one started with --no-pause-key (the round robin
            // and the daily entrant both pass it) has nobody at the keyboard, and a prompt there
            // would stop an unattended match at its first flaky board for good. Those runs keep
            // the old behaviour: void, named, carry on.
            bool askAboutVoids = !opts.NoReplayPrompt && pause.KeyboardWatched;
            object technicalPauseLock = new();
            string? technicalPause = null;   // whose robot failed, told to the viewers while the match is held for it
            int replays = 0;

            // Each Seat Robot API team's server is told the session (event, partner, opponents) in its GET / and
            // may answer with the cards it prefers: what its side plays, and what it reads the opponents with.
            // Applied where the other side can follow them, else ours are kept and the header says so (the Seat
            // Robot API section 4, "The session you are asked about").
            (opts.Home, opts.Away) = await SessionPreferences.ApplyAsync(opts.Home, opts.Away, RunEventName(stamp), Console.Out, CancellationToken.None);

            // BridgeRez (--bridgerez): each room is pushed to the event's live match page as soon as it
            // is played. Its record is the one this file holds, so what BridgeRez shows is the PBN.
            // The options are built below with the pusher in them; no room finishes before they are.
            MatchOptions? pushOptions = null;
            using var bridgerez = opts.BridgerezUrl == null ? null
                : new BridgerezPush(opts.BridgerezUrl, ReadBridgerezToken(opts),
                    (board, room) => { var sb = new StringBuilder(); AppendPbn(sb, board, room, pushOptions!, opts); return sb.ToString(); },
                    boards: (resume?.Boards.Count ?? 0) + boards.Count,
                    label: opts.WatchTitle ?? $"{opts.Home.Name} v {opts.Away.Name}",
                    reset: opts.BridgerezReset,
                    markFinal: !opts.BridgerezNoFinal,
                    logPath: Path.ChangeExtension(Path.GetFullPath(outPath), ".bridgerez.log"),
                    // A tournament's team names in place of the match's own (--bridgerez-home-name/-away-name).
                    teamNames: opts.BridgerezHomeName == null || opts.BridgerezAwayName == null || opts.Home.Name == opts.Away.Name ? null
                        : new Dictionary<string, string>(StringComparer.Ordinal) { [opts.Home.Name] = opts.BridgerezHomeName, [opts.Away.Name] = opts.BridgerezAwayName });

            var options = new MatchOptions
            {
                Watcher = MatchWatchers.Of(watch, bridgerez),
                ServiceLogs = serviceLogs,
                Home = opts.Home,
                Away = opts.Away,
                Boards = boards,
                Duplicate = !opts.SingleRoom && opts.EntrantSeat == null,
                EntrantSeat = opts.EntrantSeat,
                ParallelRooms = opts.ParallelRooms,
                IndependentRooms = opts.IndependentRooms,
                RequestTimeout = TimeSpan.FromMinutes(opts.TimeoutMinutes),
                SideTimePerBoard = opts.TimePerBoardSeconds > 0 ? TimeSpan.FromSeconds(opts.TimePerBoardSeconds) : null,
                // Two stems, one per room. The service groups its archive by filename with the
                // trailing "_b<N>" stripped, so without the room in the stem the Closed room's
                // board 5 would overwrite the Open room's. The EVENT names the run too: the service
                // records it as the tournament of every missing context this match turns up, which
                // is what lets the match take exactly its own gaps away at the end.
                OpenArchive = new RobotTableArchive($"SeatMatch_{stamp}_Open", RunEventName(stamp)),
                ClosedArchive = new RobotTableArchive($"SeatMatch_{stamp}_Closed", RunEventName(stamp)),
                Archive = opts.Archive,
                StopOnError = opts.StopOnError,
                // Independent rooms: PAUSED is printed only once BOTH rooms are between boards.
                PauseRequested = () => pause.IsPaused,
                PauseGate = async ct =>
                {
                    runClock.Stop();
                    // The live page pops up "match paused" for as long as we wait.
                    bool held = pause.IsPaused;
                    if (held) watch?.SetPaused(true, technicalPause);
                    try { await pause.WaitAsync(ct).ConfigureAwait(false); }
                    finally
                    {
                        runClock.Start();
                        if (held) { watch?.SetPaused(false); technicalPause = null; }
                    }
                },
                // A failed board pauses the match "for a technical problem" and is played again on resume. The
                // reason goes into the pause file and onto one output line, which Match Control reads to show
                // it, mail it, and resume when the engine answers again. With independent rooms both may fail at
                // once (one server down under both): the first asks for the pause and is the one reported; the
                // other finds it asked for and waits in it too.
                PauseOnFailure = !opts.PauseOnFailure ? null : (board, error) =>
                {
                    lock (technicalPauseLock)
                    {
                        if (File.Exists(opts.PauseFile!)) return true;
                        string reason = string.Join(' ', error.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
                        technicalPause = TeamSpec.AtFault(error, opts.Home, opts.Away);
                        File.WriteAllText(opts.PauseFile!, $"Technical problem on board {board.Number}: {reason}\nDelete this file to resume: board {board.Number} is played again.\n");
                        Console.WriteLine($"  PAUSED (technical problem) on board {board.Number}: {reason}");
                        return true;
                    }
                },
                VoidGate = !askAboutVoids ? null : async (outcome, ct) =>
                {
                    if (!askAboutVoids) return VoidDecision.Skip;
                    runClock.Stop();
                    try
                    {
                        var decision = await AskReplayAsync(outcome, pause, ct).ConfigureAwait(false);
                        switch (decision)
                        {
                            case ReplayAnswer.Replay: replays++; return VoidDecision.Replay;
                            // "Never ask again" is a decision about the REST of the run, so it
                            // takes effect here, on the very next void, with no prompt.
                            case ReplayAnswer.SkipAlways: askAboutVoids = false; return VoidDecision.Skip;
                            default: return VoidDecision.Skip;
                        }
                    }
                    finally { runClock.Start(); }
                },
            };
            pushOptions = options;
            if (bridgerez != null)
            {
                Console.WriteLine($"  BridgeRez: each room is sent to {bridgerez.Describe()}");
                // A resumed match's boards first, so the page holds the whole match so far.
                if (resume?.Records is { Length: > 0 } carriedRecords) bridgerez.SendCarried(carriedRecords);
            }

            if (package != null)
                await package.WriteContextAsync(args, options,
                    opts.PbnPath != null
                        ? $"{Path.GetFullPath(opts.PbnPath)} (from board {opts.Start})"
                        : $"the deal generator (first board {opts.First})",
                    CancellationToken.None);

            await DescribeServersAsync(options, CancellationToken.None);

            // Match start (Seat Robot API match hooks): every server that advertises them is told the match
            // starts -- Brill.Service loads the systems both teams play, releasing what no other match holds --
            // and that it has ended when Main returns, however the match ends. A server that cannot play the
            // match stops it here; before 2026-11-30 a Brill.Service without room read the opponents through
            // Brill's rules for the whole match.
            await using var matchHooks = new MatchHooks(RunEventName(stamp), options, boards.Count,
                title: opts.WatchTitle, round: opts.Round, stage: opts.Stage);
            if (await matchHooks.StartAsync(Console.Out, CancellationToken.None) is { } notReady)
            {
                Console.Error.WriteLine($"Error: {notReady}");
                Console.Error.WriteLine("The match was not started.");
                return 1;
            }
            HeaderTeams = options;
            // The page shows a build only when there is one: "not reported" is for the record, not the stream.
            static string? Shown(string? build) => build == "not reported" ? null : build;
            // Under each team's name: the model its answers name (engine, build AND system, e.g.
            // "BENCB 0.9.0.6 GIB-BBO"), else the model its server says it defaults to, else the build.
            // The build alone hid that two BEN teams of the same build bid different systems.
            static string? Label(TeamSpec team)
            {
                var urls = ServerIdentities.Where(s => ReferenceEquals(s.Team, team)).ToList();
                var answered = urls.SelectMany(s => SeatRobotModels.AnsweredBy(s.Url))
                    .GroupBy(m => m.Key, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(g => g.Sum(m => m.Value)).Select(g => g.Key).ToList();
                if (answered.Count > 0) return WithVersion(string.Join(" / ", answered), team);
                var defaults = urls.Select(s => s.DefaultModel).Where(m => !string.IsNullOrWhiteSpace(m))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return defaults.Count > 0 ? WithVersion(string.Join(" / ", defaults!), team) : Shown(BuildOf(team));
            }
            // A model named without a version ("BBA ZBridge", 2026-12-06) hid the version its GET / reports:
            // the build ("BBA ZBridge 1.0.0 (0.00.8744)") is shown instead when it starts with the model,
            // else after it.
            static string WithVersion(string model, TeamSpec team)
            {
                if (model.Any(char.IsDigit) || Shown(BuildOf(team)) is not { } build) return model;
                return build.StartsWith(model, StringComparison.OrdinalIgnoreCase) ? build : $"{model} ({build})";
            }
            void ShowLabels() => watch?.SetBuilds(Label(options.Home), Label(options.Away));
            ShowLabels();
            // The card each team plays, under its name: the PBN header's "Plays", so what its requests carry. Not
            // SharedSystem, which is what the OPPONENTS are told: CardBot on CardBot-RL showed as BEN-21GF.
            var (homeCards, awayCards) = (CardsNow(options.Home, options.Away), CardsNow(options.Away, options.Home));
            watch?.SetCards(homeCards.Plays.Card, awayCards.Plays.Card, homeCards.Reads.Card, awayCards.Reads.Card);
            if (watch != null)
            {
                string pace = opts.WatchPaceMs > 0 ? $", paced at {opts.WatchPaceMs}ms per decision" : "";
                if (watch.Url != null)
                    Console.WriteLine($"  Watch live: {watch.Url}"
                        + (watch.ListensOnNetwork ? $" (also http://{Environment.MachineName}:{opts.WatchPort}/ from other machines)" : " (this machine only)")
                        + pace);
                if (watch.PublishUrl != null)
                    Console.WriteLine($"  Publishing: {watch.PublishUrl}" + (watch.Url == null ? pace : ""));
                Console.WriteLine();
            }
            PrintHeader(options, boards, outPath, pause.Usage, resume, askAboutVoids,
                field == null ? null : () => PrintField(field, matchBoards, options.Home));

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                Console.Error.WriteLine("\nCtrl+C -- stopping after the current decision...");
                cts.Cancel();
            };

            // A resumed run's file starts with the boards already played, so it is the whole match
            // -- and is itself resumable -- however this run ends. The running IMP total picks up
            // from them; the progress and ETA count only what is played now, or the ETA would be
            // extrapolated from boards this run never timed.
            var pbn = new StringBuilder(resume?.Records ?? "");
            var resultRows = new List<BoardResultRow>();
            // Alerted calls by a foreign engine, checked against our model of its system at the end.
            var alertCheck = new AlertCheck();
            // Each team's IMP total, not just the difference: "45-73" says how the match is going
            // AND how much has been won and lost, which a net "-28" hides.
            int homeTotal = resume?.Boards.Sum(b => Math.Max(b.HomeImps ?? 0, 0)) ?? 0;
            int awayTotal = resume?.Boards.Sum(b => Math.Max(-(b.HomeImps ?? 0), 0)) ?? 0;
            int done = 0;
            // --report-live: boards with a result (both rooms) and void boards so far, carried ones included.
            int carried = resume?.Boards.Count ?? 0, livePlayed = carried, liveVoid = 0;
            if (resume != null && field != null)
                foreach (var b in resume.Boards)
                    if (matchBoards.FirstOrDefault(m => m.Number == b.Number) is { } board) field.Board(board.DealString, b.OpenNs);
            if (resume != null) watch?.CarriedOver(resume.Boards.Count, homeTotal, awayTotal, resume.Boards);
            if (resume != null && opts.ResumePath != null) watch?.CarryClocks(ClockFileFor(opts.ResumePath));
            runClock.Start();
            // NOT Progress<T>: it POSTS its callbacks, and a console app has no synchronization
            // context to post to, so the last board's row arrived on the thread pool after the
            // summary had already been printed -- the row landed in the middle of the timing
            // table. The runner already calls the reporter from the board loop, so reporting
            // synchronously is both correct and in order.
            var boardProgress = new SyncProgress<BoardOutcome>(outcome =>
            {
                int boardImps = outcome.HomeImps ?? 0;
                if (boardImps > 0) homeTotal += boardImps; else awayTotal -= boardImps;
                PrintBoardLine(outcome, options, homeTotal, awayTotal, ++done, boards.Count, runClock.Elapsed);
                ShowLabels(); // from the first board on: what the answers actually named
                if (opts.ReportLive && options.Duplicate)
                {
                    // One machine-readable line per board: the running result, so a controller can show
                    // the match as it goes without re-reading and re-scoring the PBN (a match may be
                    // hundreds of boards). Board totals only -- no carry-over, as the PBN scores it.
                    if (outcome.IsVoid || outcome.HomeImps == null) liveVoid++; else livePlayed++;
                    Console.WriteLine($"  LIVE {homeTotal} - {awayTotal} over {livePlayed} of {carried + boards.Count} boards, {liveVoid} void");
                }
                // The table against the field: the board's figure, and the running result for Match Control.
                string? fieldTag = null;
                if (field != null && !outcome.IsVoid && outcome.Open != null)
                {
                    double? points = field.Board(outcome.Board.DealString, outcome.Open.NsScore);
                    fieldTag = FieldTag(field.Field, points);
                    Console.WriteLine($"  FIELD {field.Standing().Describe()}"
                        + $" (board {outcome.Board.Number}: {(points is double p ? FieldPoints(field.Field.Method, p) : "nothing to compare with")})");
                }
                // A void board still gets whichever room DID finish written out -- that record
                // is the evidence for the failure, and throwing it away would make the defect
                // harder to reproduce, not easier.
                if (outcome.Open != null) AppendPbn(pbn, outcome.Board, outcome.Open, options, opts, outcome.HomeImps, fieldTag);
                if (outcome.Closed != null) AppendPbn(pbn, outcome.Board, outcome.Closed, options, opts, outcome.HomeImps);
                if (outcome.Open != null) alertCheck.Add(outcome.Open, options);
                if (outcome.Closed != null) alertCheck.Add(outcome.Closed, options);
                // Only a board that was played to the end is a result; a void board has none.
                if (!outcome.IsVoid && outcome.Open != null) resultRows.Add(BoardResultRow.From(outcome.Open));
                // The file on disk after EVERY board, not only at the end: a match that is killed
                // (a stopped task, a reboot, a crash) then still has its boards, and --resume carries
                // on from them. Before 2026-11-16 the PBN was written only when the match ended, and
                // stopping a 392-board match at board 16 lost all 16 -- there was nothing to resume.
                // Never fatal: a reader holding the file (a viewer) can refuse the rename, and the
                // next board simply tries again.
                try { WritePbn(outPath, pbn); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"  (the PBN could not be saved after this board: {ex.Message} -- retried after the next one)");
                }
            });

            // The room is only worth a column when there are two of them, and it is worth it
            // most under --parallel-rooms, where both report into this stream at once.
            bool showRoom = options.Duplicate;
            IProgress<MatchDecision>? decisionProgress = opts.Verbose
                ? new SyncProgress<MatchDecision>(m => Console.WriteLine(
                    $"      {(showRoom ? m.Room.PadRight(7) : "")}{m.Decision.Phase,-4} {m.Decision.Seat}"
                    + $" {m.Decision.Value,-5} {m.Decision.Elapsed.TotalMilliseconds,7:F0}ms  {m.Decision.RobotName}"))
                : null;

            // When the match ends -- however it ends -- take away the missing auction contexts it
            // recorded, while a started service is still running. Beside the PBN and in the package.
            async Task CollectMissingContexts()
            {
                if (serviceLogs == null) return;
                string basePath = Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(outPath)) ?? ".",
                    Path.GetFileNameWithoutExtension(outPath));
                // Every system either team plays: a Brill.Service seat records its own gaps in its
                // system and the opponents' unexplained calls in the model of THEIR system.
                var files = await serviceLogs.CollectMissingContextsAsync(basePath, RunEventName(stamp),
                    new[] { options.Home.SystemName, options.Away.SystemName }, CancellationToken.None);
                foreach (var file in files) package?.AddFile(file, Path.GetFileName(file));
            }

            MatchResult result;
            try
            {
                result = await MatchRunner.RunAsync(options, boardProgress, decisionProgress, cts.Token);
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Cancelled.");
                await CollectMissingContexts();
                WritePbn(outPath, pbn);
                watch?.MatchFinished("Match stopped", outPath);
                WriteResultsJson(opts.ResultsJsonPath, resultRows);
                return 1;
            }
            catch (Exception ex)
            {
                // A board that failed is a defect in a seat, not a score -- name it and stop,
                // rather than carrying on and reporting a match that was never played.
                Console.Error.WriteLine($"\nError: {ex.Message}");
                await CollectMissingContexts();
                WritePbn(outPath, pbn);
                watch?.MatchFinished("Match stopped by an error", outPath);
                WriteResultsJson(opts.ResultsJsonPath, resultRows);
                return 1;
            }

            await CollectMissingContexts();
            WritePbn(outPath, pbn);
            watch?.MatchFinished("Final", outPath);
            if (bridgerez != null)
            {
                // The whole match again, marked final: every room as the file holds it, so a push given
                // up during the match is caught up. Disposing waits for it to go out.
                string all;
                lock (PbnWriteLock) all = pbn.ToString();
                // The match result, standard PBN, on the last game: IMPs and the VPs the site shows (BridgeRez reads it).
                if (options.Duplicate && result.PlayedCount > 0)
                    all = all.TrimEnd() + "\n" + TotalScoreTable(options.Home.Name, options.Away.Name, result.HomeImps, result.AwayImps, opts.CarryHome, opts.CarryAway, result.PlayedCount) + "\n";
                bridgerez.SendFinal(all);
                bridgerez.Dispose();
                Console.WriteLine("  " + bridgerez.Summary());
            }
            WriteResultsJson(opts.ResultsJsonPath, resultRows);
            WriteTimingJson(outPath, result);
            package?.MarkComplete();
            PrintSummary(result, options, outPath, pause, resume, replays);
            // FIELD RESULT: the table's final standing, which Match Control keeps as the match's result.
            if (field != null) Console.WriteLine($"  FIELD RESULT {field.Standing().Describe(final: true)}");
            PrintModelsAnswered();
            await AuditMatch(opts, outPath, package, cts.Token);
            // Last, so the calls our model misreads are not scrolled away by the audit. The started
            // services are still running here; they stop when the match returns.
            string? alertReport = await alertCheck.ReportAsync(options, outPath, cts.Token);
            if (alertReport != null) package?.AddFile(alertReport, Path.GetFileName(alertReport));
            // Non-zero when any board was void, so an unattended run does not pass silently on a
            // match that lost boards to an engine defect.
            return result.VoidBoards.Count == 0 ? 0 : 1;
        }

        /// <summary>
        /// BridgeRez's push token, from the environment variable <c>--bridgerez-token-env</c> names
        /// (default BRIDGEREZ_TOKEN) -- never the command line, which lands in process listings, logs and
        /// the match package. Missing: the match is not started, rather than played with every push refused.
        /// </summary>
        private static string ReadBridgerezToken(Options opts)
        {
            string? token = Environment.GetEnvironmentVariable(opts.BridgerezTokenEnv);
            if (string.IsNullOrWhiteSpace(token))
                CliArgs.Fail($"--bridgerez: the environment variable {opts.BridgerezTokenEnv} (BridgeRez's push token) is not set or is empty.");
            return token!.Trim();
        }

        /// <summary>
        /// <c>[ScoreIMP]</c> (PBN 2.1 section 4.2.2): the board's IMPs for the pair seated North-South in this room, in
        /// the spec's labelled form, "NS 6" or "EW 6". The home team sits North-South in the Open room, so there NS gets
        /// the home team's IMPs and in the Closed room the away team's. A board with no IMPs (0) is "NS 0".
        /// </summary>
        /// <summary>
        /// Reads a field PBN (--field-scoring) for a table at <paramref name="seat"/>. Refused: a field played from a
        /// preset auction or contract (<c>[PlayMode]</c> declare_only / defend_only), which a table here cannot
        /// reproduce, and a field in which nobody played every board, which leaves nothing to compare with.
        /// </summary>
        internal static FieldScoring.FieldTable LoadField(string path, PbnPlayer seat)
        {
            var field = FieldScoring.Read(File.ReadAllText(path), seat);
            if (!field.FullPlay)
                throw new InvalidOperationException($"{Path.GetFileName(path)} is a {field.PlayMode!.Replace('_', ' ')} field ([PlayMode \"{field.PlayMode}\"]): "
                    + "its tables started from a given auction, which SeatMatch cannot preset yet. Only a field played in full can be scored.");
            if (field.Records.Count == 0)
                throw new InvalidOperationException($"{Path.GetFileName(path)} holds no results to score against: no record names an entrant in [{SeatTag(seat)}].");
            if (field.Complete.Count == 0)
                throw new InvalidOperationException($"{Path.GetFileName(path)}: none of its {field.Entrants.Count} entrants has a result on every board, so there is no field to score against.");
            return new FieldScoring.FieldTable(field);
        }

        private static string SeatTag(PbnPlayer seat) => seat switch { PbnPlayer.N => "North", PbnPlayer.E => "East", PbnPlayer.W => "West", _ => "South" };

        /// <summary>The field, under the header: what it is, how it is scored, and what this run plays of it.</summary>
        private static void PrintField(FieldScoring.FieldTable table, IReadOnlyList<MatchBoard> boards, TeamSpec? around = null)
        {
            var f = table.Field;
            Console.WriteLine($"  Field: {f.Event ?? "the board file"} -- {f.Entrants.Count} entrant{(f.Entrants.Count == 1 ? "" : "s")} at {SeatTag(f.EntrantSeat)}, "
                + $"{f.Complete.Count} with every board; scored {(f.Method == FieldScoring.Mp ? "by matchpoints" : "cross-IMP")}"
                + (f.MethodStated ? "" : " (the file has no [Scoring], so IMPs)")
                + (f.BiddingSystem != null ? $", bidding system {f.BiddingSystem}" : "")
                + (f.PlayMode == null ? "; the file does not say how it was played ([PlayMode]), so it is taken as played in full" : ""));
            int outside = boards.Count(b => !table.Contains(b.DealString));
            var played = boards.Select(b => FieldScoring.DealKey(b.DealString)).ToHashSet();
            int missing = f.Boards.Count(d => !played.Contains(d));
            if (outside > 0) Console.WriteLine($"  {outside} board{(outside == 1 ? "" : "s")} of this run {(outside == 1 ? "is" : "are")} not in the field and score nothing.");
            if (missing > 0) Console.WriteLine($"  {missing} board{(missing == 1 ? "" : "s")} of the field {(missing == 1 ? "is" : "are")} not played: the table gets board figures but no place in the field.");
            // The field's robots bid what [BiddingSystem] names; robots that bid another system do not replay the day.
            if (f.BiddingSystem is { } fieldSystem && around != null && !SameSystem(fieldSystem, around))
                Console.WriteLine($"  WARNING: the field's robots bid {fieldSystem} ([BiddingSystem]), but {around.Name} bids {around.SharedSystem ?? around.SystemName} here: "
                    + "the table is not the day as played, and its score against the field means less.");
        }

        /// <summary>Whether <paramref name="team"/> bids <paramref name="system"/>: its system (BBOGib) or its card's (GIB-BBO -> BBOGib).</summary>
        private static bool SameSystem(string system, TeamSpec team)
        {
            bool Same(string? s) => s != null && string.Equals(s, system, StringComparison.OrdinalIgnoreCase);
            return Same(team.SystemName) || Same(team.SharedSystem)
                || (team.SharedSystem != null && Same(SeatApi.SeatApiSystems.SystemFor(team.SharedSystem)));
        }

        /// <summary>A board figure for a person: "+1.25 IMPs" or "62.5%".</summary>
        internal static string FieldPoints(string method, double points) => method == FieldScoring.Mp
            ? points.ToString("0.0", CultureInfo.InvariantCulture) + "%"
            : points.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " IMPs";

        /// <summary>
        /// The board's figure against the field as a PBN tag on the table's record: <c>[ScoreIMP "NS 1.25"]</c> (labelled
        /// by the side that gains, as PBN 2.1 section 4.2.2 allows) or <c>[ScorePercentage "NS 62.5"]</c> (the entrant's
        /// side). Null when the board has no figure.
        /// </summary>
        internal static string? FieldTag(FieldScoring.Field field, double? points)
        {
            if (points is not double p) return null;
            string side = field.EntrantSeat.IsNorthSouth() ? "NS" : "EW", other = side == "NS" ? "EW" : "NS";
            if (field.Method == FieldScoring.Mp)
                return $"[ScorePercentage \"{side} {p.ToString("0.0", CultureInfo.InvariantCulture)}\"]";
            return $"[ScoreIMP \"{(p >= 0 ? side : other)} {Math.Abs(p).ToString("0.00", CultureInfo.InvariantCulture)}\"]";
        }

        internal static void AppendScoreImp(StringBuilder sb, string room, int? homeImps)
        {
            if (homeImps is not int home) return;
            int ns = room == "Closed" ? -home : home;
            sb.Append("[ScoreIMP \"").Append(ns >= 0 ? "NS " : "EW ").Append(Math.Abs(ns).ToString(CultureInfo.InvariantCulture)).AppendLine("\"]");
        }

        /// <summary>
        /// The match's result as a PBN <c>[TotalScoreTable]</c> (PBN 2.1 section 5.10), one row per team, best first:
        /// <list type="bullet">
        /// <item><c>Rank</c>, <c>Names</c>, <c>TotalIMP</c>, <c>NrBoards</c> -- standard columns. <c>TotalIMP</c> is the team's
        /// IMPs over the boards played PLUS its carry-over, as every total SeatMatch shows counts it; <c>NrBoards</c> the
        /// boards played (a void board is not one).</item>
        /// <item><c>CarryOver</c> -- user-defined (section 5.2 allows it): the IMPs the team brought into the match
        /// (<c>--carry-over</c>), 0 when there is none, so a reader can take it back out of <c>TotalIMP</c>.</item>
        /// <item><c>TotalVP</c> -- user-defined (PBN has no VP column): the WBF 20-point continuous scale over the boards
        /// played, on the <c>TotalIMP</c> difference (<see cref="WbfVp"/>, as Match Control scores it). The two rows add
        /// up to 20.</item>
        /// </list>
        /// IMPs with a fraction (a half-IMP carry-over) keep it: <c>12.5</c>. Level on VPs, both are ranked 1.
        /// Appended to the last game of the final BridgeRez send.
        /// </summary>
        internal static string TotalScoreTable(string home, string away, int homeImps, int awayImps, decimal carryHome, decimal carryAway, int played)
        {
            decimal homeTotal = homeImps + carryHome, awayTotal = awayImps + carryAway;
            double homeVp = WbfVp((double)(homeTotal - awayTotal), played), awayVp = WbfVp((double)(awayTotal - homeTotal), played);
            var rows = new[] { (Name: home, Imps: homeTotal, Carry: carryHome, Vp: homeVp), (Name: away, Imps: awayTotal, Carry: carryAway, Vp: awayVp) }
                .OrderByDescending(r => r.Vp).ToList();
            var sb = new StringBuilder();
            sb.AppendLine("[TotalScoreTable \"Rank\\2R;Names\\16L;TotalIMP\\6R;CarryOver\\5R;TotalVP\\6R;NrBoards\\3R\"]");
            for (int i = 0; i < rows.Count; i++)
            {
                int rank = i > 0 && rows[i].Vp == rows[i - 1].Vp ? 1 : i + 1;
                string name = "\"" + rows[i].Name.Replace("\"", "'") + "\"";
                sb.Append(rank.ToString(CultureInfo.InvariantCulture).PadLeft(2)).Append(' ')
                  .Append(name.PadRight(16)).Append(' ')
                  .Append(Imps(rows[i].Imps).PadLeft(6)).Append(' ')
                  .Append(Imps(rows[i].Carry).PadLeft(5)).Append(' ')
                  .Append(rows[i].Vp.ToString("0.00", CultureInfo.InvariantCulture).PadLeft(6)).Append(' ')
                  .AppendLine(played.ToString(CultureInfo.InvariantCulture).PadLeft(3));
            }
            return sb.ToString();
        }

        /// <summary>
        /// The WBF continuous VP scale (20 points), a copy of Match Control's <c>RoundRobinPlan.Vp</c> (SeatMatch does not
        /// reference Match Control; change the two together): blitz B = 15 sqrt(boards), winner
        /// 10 + 10 (1 - tau^(3M/B)) / (1 - tau^3), two decimals.
        /// </summary>
        internal static double WbfVp(double impDiff, int boards)
        {
            double tau = (Math.Sqrt(5) - 1) / 2;
            double m = Math.Abs(impDiff), b = 15 * Math.Sqrt(Math.Max(1, boards));
            double win = m >= b ? 20.0 : m == 0 ? 10.0 : 10 + 10 * (1 - Math.Pow(tau, 3 * m / b)) / (1 - Math.Pow(tau, 3));
            win = Math.Round(win, 2);
            return impDiff >= 0 ? win : Math.Round(20 - win, 2);
        }

        /// <summary>A value for a PBN tag (<c>--round</c>, <c>--stage</c>): one line, no double quote.</summary>
        private static string PbnTagValue(string flag, string value)
        {
            value = value.Trim();
            if (value.Length == 0 || value.IndexOfAny(new[] { '"', '\r', '\n', '[', ']' }) >= 0)
                CliArgs.Fail($"{flag} needs a value for a PBN tag (no quotes, brackets or line breaks), not '{value}'.");
            return value;
        }

        private static async Task AuditMatch(Options opts, string outPath, MatchPackage? package, CancellationToken cancellationToken)
        {
            if (opts.NoAudit) return;
            string? auditor = MatchAudit.Find(opts.AuditorPath);
            if (auditor == null)
            {
                Console.Error.WriteLine();
                Console.Error.WriteLine(opts.AuditorPath != null
                    ? $"Audit not run: --auditor {opts.AuditorPath} does not exist."
                    : $"Audit not run: Brill.Auditor.exe is neither beside {AppContext.BaseDirectory} nor built in the repo above it."
                      + " Build Brill.Auditor, name it with --auditor, or pass --no-audit.");
                return;
            }
            try
            {
                var files = await MatchAudit.RunAsync(auditor, outPath, opts.Home.Name, opts.Away.Name,
                    fieldTable: opts.EntrantSeat != null, cancellationToken);
                foreach (var file in files) package?.AddFile(file, Path.GetFileName(file));
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Audit cancelled -- the match PBN is complete; audit it with Brill.Auditor.");
            }
        }

        private const string EventName = "Abra.SeatMatch";

        /// <summary>Where BEN's gameapi listens when started without --port.</summary>
        private const string BenDefaultBaseUrl = "http://127.0.0.1:8085";

        /// <summary>Where BBO serves its hosted BEN ("BBO Ben").</summary>
        private const string BboBenDefaultBaseUrl = "http://ml01.bridgebase.com:8090";

        /// <summary>Where BBO serves Bridge Baron -- the same host as BBO Ben, the next port.</summary>
        private const string BridgeBaronDefaultBaseUrl = "http://ml01.bridgebase.com:8091";

        /// <summary>
        /// Where RoboBridge's client listens when started without <c>--urls</c>.
        /// </summary>
        private const string RoboBridgeDefaultBaseUrl = "http://127.0.0.1:5000";

        /// <summary>Lia's seat API when started without a port (<c>lia.exe --seat-api</c>).</summary>
        private const string LiaDefaultBaseUrl = "http://127.0.0.1:8090";

        /// <summary>
        /// The event every request of ONE run carries ("Abra.SeatMatch 20260915-1214"). The service
        /// records it as the tournament of each missing context the run turns up, so at the end the
        /// match asks for exactly its own gaps -- the PBN's [Event] stays the plain <see cref="EventName"/>.
        /// </summary>
        private static string RunEventName(string stamp) => $"{EventName} {stamp}";

        /// <summary>The live page's clocks over a PBN's scored boards (MatchWatchServer.ClockFile): <c>&lt;pbn&gt;.clocks.json</c>.</summary>
        internal static string ClockFileFor(string pbnPath) => pbnPath + ".clocks.json";

        /// <summary>
        /// The service-log collector for this run: <c>--service-logs</c>, else a folder named after
        /// the PBN (<c>match.pbn</c> -> <c>match_logs\</c>), so the logs travel with the match.
        /// </summary>
        private static ServiceLogCollector CreateServiceLogCollector(Options opts, string outPath)
        {
            string folder = opts.ServiceLogDir
                ?? Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(outPath)) ?? ".",
                    Path.GetFileNameWithoutExtension(outPath) + "_logs");
            var (token, source) = ServiceLogCollector.FindToken();
            return new ServiceLogCollector(folder, token, source, TimeSpan.FromMinutes(1));
        }

        /// <summary>
        /// Reports on the calling thread. <see cref="Progress{T}"/> captures a synchronization
        /// context and posts to it -- and with none captured (every non-UI host) that is the
        /// thread pool, so reports arrive out of order and after the work that raised them.
        /// </summary>
        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _handler;
            public SyncProgress(Action<T> handler) => _handler = handler;
            public void Report(T value) => _handler(value);
        }

        // ------------------------------------------------------------------ Reporting

        private static void PrintHeader(
            MatchOptions options, IReadOnlyList<MatchBoard> boards, string outPath, string? pauseUsage = null,
            ResumedMatch? resume = null, bool askAboutVoids = false, Action? printField = null)
        {
            Console.WriteLine(Abra.Shared.AbraInfo.Title);
            Console.WriteLine($"Abra.SeatMatch -- {options.Home.Name} vs {options.Away.Name}");
            PrintTeam(options.Home, options.Duplicate, isHome: true);
            PrintTeam(options.Away, options.Duplicate, isHome: false);
            foreach (var team in new[] { options.Home, options.Away })
                if (options.EntrantSeat == null)
                    Console.WriteLine($"  {team.Name,-10} " + (team.OneProcessPerSeat
                        ? "one process per seat -- the partners share nothing but the table"
                        : "one process serves both partners (give two URLs, --<side> first,second, for one per seat)"));
            foreach (var team in new[] { options.Home, options.Away })
                if (BuildOf(team) is { } build) Console.WriteLine($"  {team.Name,-10} build {build}");
            foreach (var server in ServerIdentities)
                Console.WriteLine($"  {server.Team.Name,-10} {(server.DefaultModel != null ? $"server default model {server.DefaultModel}" : "the server does not describe itself; its model is known only if its answers name it")}"
                    + (SeatRobotIdentity.RequestedModel(server.Url) is { } asked ? $", the URL asks for {asked}" : ""));
            Console.WriteLine($"  {boards.Count} board{(boards.Count == 1 ? "" : "s")}"
                + $" ({boards[0].Number}..{boards[^1].Number}"
                + (boards[0].DealNumber is int d0 && boards[^1].DealNumber is int d1 ? $", deals {d0}..{d1}" : "") + "), "
                + (options.EntrantSeat is PbnPlayer entrant
                    ? $"one field table ({options.Away.Name} {entrant switch { PbnPlayer.N => "North", PbnPlayer.E => "East", PbnPlayer.S => "South", _ => "West" }}, {options.Home.Name} in the other three seats)"
                    : options.Duplicate ? (options.ParallelRooms ? (options.IndependentRooms && !askAboutVoids ? "two rooms in parallel, each at its own pace" : "two rooms in parallel") : "two rooms") : "one room")
                + $" -> {outPath}");
            if (boards[0].DealNumber is int deal && int.TryParse(boards[0].Number, out int number))
                Console.WriteLine($"  Dealt by ABRA from number {deal - number + 1}. To play the same boards again: --first {deal - number + 1}");
            if (options.SideTimePerBoard is TimeSpan perSide)
                Console.WriteLine(options.EntrantSeat != null
                    ? $"  Time control {perSide.TotalSeconds / 2:0}s a board for {options.Away.Name} (half of {perSide.TotalSeconds:0}s per side -- its partner is {options.Home.Name}), {perSide.TotalSeconds / 2 * boards.Count / 60:0.#} min in all; sent to the robot, not enforced"
                    : $"  Time control {perSide.TotalSeconds:0}s per side per board, {perSide.TotalSeconds * boards.Count / 60:0.#} min per side per room; sent to the robots, not enforced");
            else
                Console.WriteLine("  No time control (--time-per-board 0)");
            if (pauseUsage != null) Console.WriteLine(pauseUsage);
            if (askAboutVoids)
                Console.WriteLine("  A board that fails is offered a replay (R) before the match goes on; --no-replay-prompt leaves it void");
            if (resume != null)
            {
                Console.WriteLine($"  Resuming {resume.Path}: {resume.Boards.Count} board{(resume.Boards.Count == 1 ? "" : "s")} carried over as played"
                    + (options.Duplicate ? $" (running total {resume.HomeNet:+#;-#;0})" : "")
                    + $", {boards.Count} to play"
                    + (resume.IncompleteBoards > 0 ? $" ({resume.IncompleteBoards} had only some of their rooms there -- void -- and start again from the first call)" : "")
                    + ".");
                if (resume.OutsideThisRun > 0)
                    Console.WriteLine($"  {resume.OutsideThisRun} played board{(resume.OutsideThisRun == 1 ? "" : "s")} in that file are outside this run's board list and are not carried.");
            }
            if (options.ServiceLogs is { } logs)
                Console.WriteLine($"  Service logs -> {logs.Folder}   (admin token: "
                    + (logs.TokenSource ?? $"none -- fine for a service on this machine; one in a container needs {ServiceLogCollector.TokenEnvVar}")
                    + ")");
            if (options.Duplicate)
                Console.WriteLine($"  IMPs are from {options.Home.Name}'s side (+ = {options.Home.Name} gains); Score is {options.Home.Name}-{options.Away.Name} in IMPs so far"
                    + (HasCarryOver ? $", carry-over {Imps(CarryOver.Home)}-{Imps(CarryOver.Away)} included." : "."));
            printField?.Invoke();
            Console.WriteLine();
            Console.WriteLine(options.Duplicate
                ? "  Board  Open room                      Closed room                     IMPs    Score    Time  Progress"
                : "  Board  Open room                       NS score    Time  Progress");
            Console.WriteLine(options.Duplicate
                ? "  -----  ------------------------------  ------------------------------  ----  -------  ------  --------"
                : "  -----  ------------------------------  --------  ------  --------");
        }

        /// <summary>
        /// One line per team, or two when its rooms are split across servers -- a split that is
        /// not shown is a split nobody can check.
        /// </summary>
        private static void PrintTeam(TeamSpec team, bool duplicate, bool isHome)
        {
            if (team.SeatsAreSplit)
            {
                // One server per seat: name each, so the isolation can be checked from the header.
                bool firstRow = true;
                foreach (var (room, seatInPair, url) in team.ServerRows(duplicate))
                {
                    string where = (duplicate ? room + " room, " : "") + team.SeatLabel(isHome, room, seatInPair);
                    Console.WriteLine(firstRow
                        ? $"  {team.Name,-10} {team.Kind,-13} {url}   ({where})"
                        : $"  {"",-10} {"",-13} {url}   ({where})");
                    firstRow = false;
                }
                return;
            }
            if (!duplicate || !team.RoomsAreSplit)
            {
                Console.WriteLine($"  {team.Name,-10} {team.Kind,-13} {team.BaseUrl}");
                return;
            }
            Console.WriteLine($"  {team.Name,-10} {team.Kind,-13} {team.BaseUrl}   (Open room)");
            Console.WriteLine($"  {"",-10} {"",-13} {team.BaseUrlFor(MatchRunner.ClosedRoom)}   (Closed room)");
        }

        /// <summary>
        /// One row per finished board. It carries position and an ETA as well as the score,
        /// because a board is 45-110 seconds and without them a long run is a silent terminal
        /// with no way to tell progress from a hang. Deliberately a whole line per board rather
        /// than a carriage-return spinner: these runs are routinely redirected to a file, and a
        /// spinner writes garbage there.
        /// </summary>
        private static void PrintBoardLine(
            BoardOutcome outcome, MatchOptions options, int homeTotal, int awayTotal, int done, int total, TimeSpan elapsed)
        {
            string progress = Progress(done, total, elapsed);

            if (outcome.IsVoid)
            {
                // One line in the table, the whole thing straight under it and again in the summary. An engine
                // failure carries the failing URL and the last exchanges on the connection, which is exactly
                // what makes it reproducible and exactly what makes it unreadable in a scoresheet column. It is
                // printed in full HERE as well because the summary only exists if the match ends: a run stopped
                // with Ctrl+C after a void kept nothing but the abbreviated line.
                Console.WriteLine($"  {outcome.Board.Number,5}  VOID -- {FirstLine(outcome.Error, 74)}  {progress}");
                foreach (var line in (outcome.Error ?? "").Split('\n'))
                    Console.WriteLine($"         | {line.TrimEnd('\r')}");
                return;
            }

            string open = RoomDisplay(outcome.Open!);
            if (outcome.Closed == null)
            {
                Console.WriteLine($"  {outcome.Board.Number,5}  {open,-30}  {outcome.Open!.NsScore,8}"
                    + $"   {outcome.Wall.TotalSeconds,6:F1}s  {progress}");
                return;
            }

            // Signed, always from the HOME team's side; the score beside it is home-away, home first.
            int imps = outcome.HomeImps ?? 0;
            string impText = imps == 0 ? "-" : imps.ToString("+#;-#");
            Console.WriteLine(
                $"  {outcome.Board.Number,5}  {open,-30}  {RoomDisplay(outcome.Closed),-30}  {impText,4}  {$"{Imps(homeTotal + CarryOver.Home)}-{Imps(awayTotal + CarryOver.Away)}",7}"
                + $"   {outcome.Wall.TotalSeconds,6:F1}s  {progress}");
        }

        /// <summary>"4S N 10 (+420)" -- contract, declarer, tricks, and the score to North/South.</summary>
        private static string RoomDisplay(RoomResult room)
        {
            var table = room.Table;
            if (table.IsPassedOut) return "Passed out";
            var c = table.Contract!;
            // The contract is padded to its widest form ("7NTXX") so a doubled contract does not
            // push the tricks and score out of line with the rows above and below it.
            return $"{c,-5} by {c.Declarer,-1}  {table.Tricks,2} tricks  {table.NsScore,5}";
        }

        private static void PrintSummary(
            MatchResult result, MatchOptions options, string outPath, PauseController? pause = null,
            ResumedMatch? resume = null, int replays = 0)
        {
            Console.WriteLine();
            var voids = result.VoidBoards;
            // The carried boards count exactly as boards played now: the match is one result.
            int carriedCount = resume?.Boards.Count ?? 0;
            int played = result.PlayedCount + carriedCount;
            int total = result.Boards.Count + carriedCount;
            if (options.Duplicate)
            {
                decimal home = result.HomeImps + (resume?.HomeImps ?? 0) + CarryOver.Home;
                decimal away = result.AwayImps + (resume?.AwayImps ?? 0) + CarryOver.Away;
                string verdict = home == away
                    ? "tied"
                    : $"{(home > away ? options.Home.Name : options.Away.Name)} by {Imps(Math.Abs(home - away))}";
                Console.WriteLine($"  RESULT  {options.Home.Name} {Imps(home)} - {Imps(away)} {options.Away.Name}   ({verdict})"
                    + $"   over {played} of {total} boards"
                    + (HasCarryOver ? $", carry-over {Imps(CarryOver.Home)}-{Imps(CarryOver.Away)} included" : ""));
            }
            else
            {
                int ns = result.Boards.Where(b => !b.IsVoid).Sum(b => b.Open!.NsScore) + (resume?.Boards.Sum(b => b.OpenNs) ?? 0);
                if (options.EntrantSeat is PbnPlayer entrant)
                    Console.WriteLine($"  RESULT  N/S {ns:+#;-#;0} across {played} boards, {options.Away.Name} at {entrant}"
                        + $"  -- a field table: score it against the rest of the field, not against {options.Home.Name}.");
                else
                    Console.WriteLine($"  RESULT  {options.Home.Name} (N/S) {ns:+#;-#;0} across {played} boards"
                        + "  -- one room only, so this is a score total, not IMPs.");
            }
            if (resume != null)
                Console.WriteLine($"  Resumed from {resume.Path}: {carriedCount} of those boards were carried over, {result.Boards.Count} played in this run.");
            if (replays > 0)
                Console.WriteLine($"  Replayed    {replays} time{(replays == 1 ? "" : "s")} after a failed board, on request.");

            if (voids.Count > 0)
            {
                // Named, never summarised away: a void board is an engine defect, and the point
                // of playing on past it is to finish the match, not to lose the finding.
                Console.WriteLine();
                Console.WriteLine($"  {voids.Count} VOID board{(voids.Count == 1 ? "" : "s")}, excluded from the result:");
                foreach (var v in voids)
                    Console.WriteLine($"    board {v.Board.Number}: {v.Error}");
            }

            Console.WriteLine();
            Console.WriteLine($"  Wall clock  {result.Wall:hh\\:mm\\:ss}"
                + $"   ({result.Wall.TotalSeconds / Math.Max(result.Boards.Count, 1):F1}s per board"
                + (options.Duplicate ? ", both rooms)" : ")"));
            // Reported separately and NOT folded into the wall clock above: that figure is what a
            // run COSTS, and adding a coffee break to it would make two runs incomparable -- and
            // would break the "engine time of wall" reconciliation printed below, which is the
            // line that says whether the time went into the engines or into transport.
            if (pause is { PauseCount: > 0 })
                Console.WriteLine($"  Paused      {PauseController.Format(pause.TotalPaused)}"
                    + $"   ({pause.PauseCount} pause{(pause.PauseCount == 1 ? "" : "s")}, excluded from the wall clock above)");
            Console.WriteLine();
            Console.WriteLine("  Engine thinking time (transport and this process are outside it)");
            Console.WriteLine("  Robot                                                calls      bid ms/call    cards    play ms/card       total");
            Console.WriteLine("  --------------------------------------------------  ------  ---------------  -------  --------------  ----------");
            // Name the server only where one engine answered from more than one -- otherwise the
            // endpoint is noise, and where it is not noise it is the whole point.
            var splitNames = result.Timing.Keys.GroupBy(k => k.Name)
                                              .Where(g => g.Select(k => k.Transport).Distinct().Count() > 1)
                                              .Select(g => g.Key)
                                              .ToHashSet(StringComparer.Ordinal);
            foreach (var (key, t) in result.Timing.OrderByDescending(kv => kv.Value.Total))
            {
                string label = splitNames.Contains(key.Name) ? $"{key.Name} @ {key.Endpoint}" : key.Name;
                Console.WriteLine(
                    $"  {Truncate(label, 50),-50}  {t.BidCount,6}  {Avg(t.BidTime, t.BidCount),15}"
                    + $"  {t.PlayCount,7}  {Avg(t.PlayTime, t.PlayCount),14}  {t.Total.TotalSeconds,9:F1}s");
            }

            var accounted = result.Timing.Values.Aggregate(TimeSpan.Zero, (a, t) => a + t.Total);
            Console.WriteLine();
            // Wall minus engine time is transport only while one engine call runs at a time. With the
            // rooms overlapped the engine time is summed over two concurrent rooms, so it can exceed
            // the wall clock and the difference measures nothing -- print no transport figure then.
            if (options.Duplicate && options.ParallelRooms)
                Console.WriteLine($"  Engine time {accounted.TotalSeconds:F1}s summed over both rooms, which ran at the same time"
                    + $" in {result.Wall.TotalSeconds:F1}s wall -- the two overlap, so no transport figure can be derived"
                    + " (run without --parallel-rooms to measure it).");
            else
                Console.WriteLine($"  Engine time {accounted.TotalSeconds:F1}s of {result.Wall.TotalSeconds:F1}s wall"
                    + $" -- the remaining {Math.Max(result.Wall.TotalSeconds - accounted.TotalSeconds, 0):F1}s is transport and this process.");

            if (result.Clocks.Count > 0)
            {
                // The clock the robots were told about: each answer's round-trip, over the boards that
                // counted. Advisory -- an over-time side is named, not penalised.
                Console.WriteLine();
                Console.WriteLine("  Time control (the clock each side was sent; boards that counted)");
                foreach (var c in result.Clocks)
                    Console.WriteLine($"  {Truncate($"{c.Team} ({c.Room})", 40),-40}  {PauseController.Format(c.Used)} of {PauseController.Format(c.Limit)}"
                        + (c.Over ? "   OVER TIME" : ""));
            }

            if (options.Duplicate && options.ParallelRooms && !(options.Home.RoomsAreSplit || options.Away.RoomsAreSplit))
            {
                Console.WriteLine();
                Console.WriteLine("  NOTE  --parallel-rooms with both rooms on the same servers: the two rooms compete for");
                Console.WriteLine("        the same engine processes, so the saving is well under half. Give a team a second");
                Console.WriteLine("        server with --home-closed / --away-closed to let the rooms actually run at once.");
            }
            if (options.ServiceLogs is { } logs)
            {
                Console.WriteLine();
                Console.WriteLine($"  Service logs  {logs.FilesWritten} file{(logs.FilesWritten == 1 ? "" : "s")}"
                    + $" ({logs.BytesWritten / 1024.0:F0} KB) -> {logs.Folder}");
                // Named, not summarised: a refusal is a configuration problem the next run can fix,
                // and a match whose logs silently failed to arrive looks exactly like one without logs.
                foreach (var (server, reason) in logs.RefusedServers)
                    Console.WriteLine($"    {server} refused /logs -- {reason}");
                if (logs.FirstFailure != null)
                    Console.WriteLine($"    first failure: {logs.FirstFailure}");
                if (logs.MissingContextCount >= 0)
                    Console.WriteLine($"  Missing contexts  {logs.MissingContextCount} recorded by this match"
                        + (logs.MissingContextCount > 0 ? " -- beside the PBN as _<System>_missing.json and _<System>_AutoGeneratedRules.json" : ""));
                foreach (var note in logs.MissingContextNotes)
                    Console.WriteLine($"    {note}");
            }
            Console.WriteLine();
            Console.WriteLine($"  PBN: {outPath}");
        }

        /// <summary>
        /// "3/64  eta 58m" -- how far in, and how long is left at the rate so far. The estimate
        /// is the mean board time over the boards actually finished, which settles quickly and
        /// needs no guess about what a board costs. Dropped on the last board, where the answer
        /// is "none".
        /// </summary>
        private static string Progress(int done, int total, TimeSpan elapsed)
        {
            string position = $"{done}/{total}";
            if (done >= total || done == 0) return position;
            var remaining = TimeSpan.FromTicks(elapsed.Ticks / done * (total - done));
            return $"{position}  eta {Short(remaining)}";
        }

        /// <summary>"58m", "1h12m", "45s" -- a duration at a glance, not to the second.</summary>
        private static string Short(TimeSpan t)
            => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h{t.Minutes:00}m"
             : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m{t.Seconds:00}s"
             : $"{(int)t.TotalSeconds}s";

        private static string Avg(TimeSpan total, int count)
            => count == 0 ? "-" : $"{total.TotalMilliseconds / count:F0} ms";

        private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + ".";

        /// <summary>The first line of a message, cut to <paramref name="max"/> with an ellipsis.</summary>
        private static string FirstLine(string? s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "(no detail)";
            int nl = s.IndexOfAny(new[] { '\r', '\n' });
            return Truncate(nl >= 0 ? s[..nl] : s, max);
        }

        /// <summary>
        /// <c>--write-boards &lt;file&gt; --first N --boards M</c>: writes the generated deals a match on
        /// <c>--first N --boards M</c> would play, as a PBN with no auction or play, and stops. The boards are
        /// numbered 1..M with that number's dealer and vulnerability, exactly as a played match's PBN numbers
        /// them, and each carries its deal number as <c>% BoardNumber</c> -- so a match played elsewhere on this
        /// file can be checked against it board by board. Abra.MatchControl
        /// publishes a teams tournament round's deals this way for matches played offline.
        /// </summary>
        private static int WriteBoardsOnly(string[] args)
        {
            string? file = null;
            int first = 0, count = 0;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--write-boards": file = Path.GetFullPath(CliArgs.RequireValue(args, ref i)); break;
                    case "--first": first = CliArgs.RequireInt(args, ref i, 1, int.MaxValue); break;
                    case "--boards": count = CliArgs.RequireInt(args, ref i, 1, 10000); break;
                }
            }
            if (file == null) CliArgs.Fail("--write-boards needs a file.");
            if (count == 0) CliArgs.Fail("--write-boards needs --boards.");
            if (first == 0) first = RandomFirst();

            var sb = new StringBuilder();
            sb.AppendLine("% PBN 2.1");
            sb.AppendLine("% EXPORT");
            sb.AppendLine($"% Abra.SeatMatch --write-boards: deals {first}-{first + count - 1} of ABRA's deal generator");
            sb.AppendLine();
            foreach (var b in GeneratedBoards(first, count))
            {
                sb.AppendLine("[Event \"ABRA boards\"]");
                sb.Append("[Board \"").Append(b.Number).AppendLine("\"]");
                AppendDealNumber(sb, b);
                sb.Append("[Dealer \"").Append(b.Dealer).AppendLine("\"]");
                sb.Append("[Vulnerable \"").Append(b.Vulnerable.ToPbnString()).AppendLine("\"]");
                sb.Append("[Deal \"").Append(b.DealString).AppendLine("\"]");
                sb.AppendLine();
            }
            File.WriteAllText(file, sb.ToString());
            Console.WriteLine($"{count} boards (deals {first}-{first + count - 1}) written to {file}");
            return 0;
        }

        /// <summary>
        /// <c>--past-state &lt;pbn&gt; --out &lt;json&gt;</c>: the final state the live page would have been sent for
        /// a finished match, read back from its PBN -- every complete board as a scoresheet row with its
        /// handviewer link, numbered 1, 2, ... in file order as Match Control's <c>--watch-board-from 1</c>
        /// numbers them, and the PBN for download. Plays nothing. Abra.LiveHost files it as a past match
        /// (<c>POST /publish-past</c>); that is how matches played before the archive existed were added.
        /// The clocks come from <c>&lt;pbn&gt;.clocks.json</c> when it is beside the file, each team's card and build
        /// from the PBN's header.
        /// </summary>
        private static int PastStateOnly(string[] args)
        {
            string? pbn = null, outFile = null, title = null, matchId = null;
            (decimal Home, decimal Away) carry = (0, 0);
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--past-state": pbn = Path.GetFullPath(CliArgs.RequireValue(args, ref i)); break;
                    case "--out": outFile = Path.GetFullPath(CliArgs.RequireValue(args, ref i)); break;
                    case "--watch-title": title = CliArgs.RequireValue(args, ref i); break;
                    case "--match-id": matchId = CliArgs.RequireValue(args, ref i); break;
                    case "--carry-over": carry = ParseCarryOver(CliArgs.RequireValue(args, ref i)); break;
                }
            }
            if (pbn == null) CliArgs.Fail("--past-state needs a PBN.");
            if (outFile == null) CliArgs.Fail("--past-state needs --out.");
            try
            {
                var teams = ResumedMatch.ReadTeams(pbn!)
                    ?? throw new InvalidOperationException($"{pbn} holds no Abra.SeatMatch record with [HomeTeam] and [VisitTeam].");
                var match = ResumedMatch.Load(pbn!, null, teams.Home, teams.Away, teams.Duplicate);
                if (match.Boards.Count == 0) throw new InvalidOperationException($"{pbn} holds no complete board.");
                using var watch = new MatchWatchServer(null, null, teams.Home, teams.Away, match.Boards.Count, teams.Duplicate)
                {
                    Title = title,
                    CarryHome = carry.Home,
                    CarryAway = carry.Away,
                    BoardLabels = match.Boards.Select((b, i) => (b.Number, Label: (i + 1).ToString(CultureInfo.InvariantCulture)))
                        .GroupBy(x => x.Number).ToDictionary(g => g.Key, g => g.First().Label),
                };
                if (matchId != null) watch.SetMatchId(matchId);
                // Under each team's name, as a streamed match has them: read back from the PBN's header.
                var homeCard = ResumedMatch.ReadCard(pbn!, "Home");
                var awayCard = ResumedMatch.ReadCard(pbn!, "Away");
                watch.SetCards(homeCard.Card, awayCard.Card, homeCard.Reads, awayCard.Reads);
                watch.SetBuilds(homeCard.Build, awayCard.Build);
                watch.CarriedOver(match.Boards.Count, match.HomeImps, match.AwayImps, match.Boards);
                watch.CarryClocks(ClockFileFor(pbn!));
                watch.MatchFinished("Final", pbn);
                File.WriteAllText(outFile!, watch.Snapshot);
                Console.WriteLine($"{teams.Home} v {teams.Away}: {match.Boards.Count} boards, {match.HomeImps}-{match.AwayImps} IMPs -> {outFile}");
                return 0;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
        }

        // ------------------------------------------------------------------ One card in both rooms

        /// <summary>
        /// See <see cref="EngineIniSwap"/>. The copy lives beside the PBN and is left there: it is
        /// the evidence of what the Closed room played, and a stopped run may be resumed. What it
        /// found is said either way, because a swap that quietly did not happen is the same defect
        /// as one that was not written.
        /// </summary>
                // ------------------------------------------------------------------ Replaying a void board

        private enum ReplayAnswer { Replay, Skip, SkipAlways }

        /// <summary>
        /// Says which board failed and why, in full, and waits for the answer. The failure is the
        /// point: a board that voids because the service was being deployed (a run of them, one
        /// after another, each failing in milliseconds) is not a finding about either engine, and
        /// the person at the keyboard is the one who knows that. Asking BEFORE the match goes on
        /// also means it does not burn through the boards while the service is down.
        /// </summary>
        private static async Task<ReplayAnswer> AskReplayAsync(BoardOutcome outcome, PauseController pause, CancellationToken cancellationToken)
        {
            Console.WriteLine();
            Console.WriteLine($"  Board {outcome.Board.Number} FAILED: {outcome.Error}");
            Console.WriteLine("    R  replay the board now (both rooms, from the first call)");
            Console.WriteLine("    S  leave it void and carry on");
            Console.WriteLine("    A  leave it void -- and every later void board -- and stop asking");
            Console.WriteLine("    A server that is down or restarting will fail a replay the same way: let it come back first.");
            Console.WriteLine("    Ctrl+C stops the match and keeps the boards played so far (--resume carries on from that PBN).");
            Console.Write($"  Replay board {outcome.Board.Number}? [R/S/A] ");

            var key = await pause.AskAsync(new[] { ConsoleKey.R, ConsoleKey.S, ConsoleKey.A }, cancellationToken).ConfigureAwait(false);
            Console.WriteLine(key);
            Console.WriteLine();
            return key switch
            {
                ConsoleKey.R => ReplayAnswer.Replay,
                ConsoleKey.A => ReplayAnswer.SkipAlways,
                _ => ReplayAnswer.Skip,
            };
        }

        // ------------------------------------------------------------------ PBN out

        /// <summary>
        /// <c>% BoardNumber &lt;deal&gt;</c> under a generated board's [Board] tag: the deal generator's number, which
        /// reproduces the cards (the board itself is numbered by its place in the match). A % line, so every PBN
        /// reader skips it, and inside the record, so --resume carries it with the record.
        /// </summary>
        private static void AppendDealNumber(StringBuilder sb, MatchBoard board)
        {
            if (board.DealNumber is int deal)
                sb.Append("% BoardNumber ").Append(deal.ToString(CultureInfo.InvariantCulture)).AppendLine();
        }

        /// <param name="homeImps">The board's IMPs from the home team's side once both rooms are played, for the
        /// standard <c>[ScoreIMP]</c> tag (PBN 2.1 section 4.2.2); null = not known yet (one room so far, or void).</param>
        private static void AppendPbn(StringBuilder sb, MatchBoard board, RoomResult room, MatchOptions options, Options opts, int? homeImps = null, string? fieldTag = null)
        {
            var game = room.Game;
            var table = room.Table;

            sb.Append("[Event \"").Append(EventName).AppendLine("\"]");
            sb.Append("[Site \"").Append(SiteOf(options.Home)).Append(" / ").Append(SiteOf(options.Away)).AppendLine("\"]");
            sb.Append("[Date \"").Append(DateTime.Now.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture)).AppendLine("\"]");
            // A tournament's round and stage: BridgeRez places a game in a whole-tournament event by [Round].
            if (opts.Tournament != null) sb.Append("[Tournament \"").Append(opts.Tournament).AppendLine("\"]");
            if (opts.Round != null) sb.Append("[Round \"").Append(opts.Round).AppendLine("\"]");
            if (opts.Stage != null) sb.Append("[Stage \"").Append(opts.Stage).AppendLine("\"]");
            sb.Append("[Board \"").Append(game.Board).AppendLine("\"]");
            AppendDealNumber(sb, board);
            sb.Append("[Room \"").Append(room.Room).AppendLine("\"]");
            // The player tags name a seat, not a side, so the two teams have to be stated. Without
            // them Brill.GameValidation falls back to reading the Closed room's South and reports
            // the match as "Brill vs Team B" -- the engine under test unnamed in its own report.
            sb.Append("[HomeTeam \"").Append(options.Home.Name).AppendLine("\"]");
            sb.Append("[VisitTeam \"").Append(options.Away.Name).AppendLine("\"]");
            string NameAt(PbnPlayer seat) => MatchRunner.NameAt(room.Room, seat, options);
            sb.Append("[North \"").Append(NameAt(PbnPlayer.N)).AppendLine("\"]");
            sb.Append("[East \"").Append(NameAt(PbnPlayer.E)).AppendLine("\"]");
            sb.Append("[South \"").Append(NameAt(PbnPlayer.S)).AppendLine("\"]");
            sb.Append("[West \"").Append(NameAt(PbnPlayer.W)).AppendLine("\"]");
            sb.Append("[Dealer \"").Append(game.Dealer).AppendLine("\"]");
            sb.Append("[Vulnerable \"").Append(game.Vulnerable.ToPbnString()).AppendLine("\"]");
            sb.Append("[Deal \"").Append(game.Deal!.ToPbnDealString()).AppendLine("\"]");

            AppendResultAndPlay(sb, room, homeImps, includeNotes: !opts.NoExplanations, fieldTag);
        }

        /// <summary>The rest of a record, from the result to the times: what does not depend on who played.</summary>
        internal static void AppendResultAndPlay(StringBuilder sb, RoomResult room, int? homeImps, bool includeNotes, string? fieldTag = null)
        {
            var game = room.Game;
            var table = room.Table;

            // Result tags first, as PbnFormatter and the Robot Table page write them: the auction
            // is then followed directly by its [Note] tags, which is where SimplePbnParser links
            // each note to the "=n=" annotation on its call.
            if (table.IsPassedOut)
            {
                sb.AppendLine("[Declarer \"\"]");
                sb.AppendLine("[Contract \"Pass\"]");
                sb.AppendLine("[Result \"\"]");
                sb.AppendLine("[Score \"NS 0\"]");
                AppendScoreImp(sb, room.Room, homeImps);
                if (fieldTag != null) sb.AppendLine(fieldTag);
            }
            else
            {
                var c = table.Contract!;
                sb.Append("[Declarer \"").Append(c.Declarer).AppendLine("\"]");
                sb.Append("[Contract \"").Append(c).AppendLine("\"]");
                sb.Append("[Result \"").Append(table.Tricks).AppendLine("\"]");
                sb.Append("[Score \"NS ").Append(table.NsScore).AppendLine("\"]");
                AppendScoreImp(sb, room.Room, homeImps);
                if (fieldTag != null) sb.AppendLine(fieldTag);
            }

            // The explanations are half of what a mixed table is for: an opposing convention
            // that was announced and then thrown away is one nobody can review afterwards. They
            // go out as PBN notes, which every reader of the file links back onto the calls --
            // not as ';' comments after the record, which no parser attaches to anything.
            // None: a match shown from a file that has only the result of this table (MatchReplay).
            if (table.Calls.Count > 0)
            {
                sb.Append("[Auction \"").Append(game.Dealer).AppendLine("\"]");
                RobotTablePbn.AppendAuctionWithNotes(sb, table, includeNotes);
            }

            if (!table.IsPassedOut && table.PlayedTricks.Count > 0)
            {
                // PBN [Play] rows are in SEAT-COLUMN order starting at the tag's player, not in
                // play order -- a trick led by East on a "[Play \"N\"]" board writes its cards
                // rotated so each column stays one seat. Every trick here is written under the
                // first trick's leader for that reason.
                var first = table.PlayedTricks[0];
                sb.Append("[Play \"").Append(first.Leader).AppendLine("\"]");
                foreach (var trick in table.PlayedTricks)
                {
                    // A card not played (a claim) is "-", as PBN says: the row keeps its four tokens,
                    // which [PlayTimeTable] counts on.
                    var cards = new string[4];
                    Array.Fill(cards, "-");
                    for (int i = 0; i < trick.Seats.Count; i++)
                    {
                        int column = (((int)trick.Seats[i] - (int)first.Leader) + 4) % 4;
                        cards[column] = trick.Cards[i].ToPbnString();
                    }
                    sb.AppendLine(string.Join(" ", cards));
                }
                sb.AppendLine("*");
            }

            // Each call's and card's thinking time, as [AuctionTimeTable]/[PlayTimeTable] AFTER the sections (DecisionTimes):
            // the clocks measured them all along, and without this a reviewer cannot see which cards ran a
            // robot over its time.
            DecisionTimes.Append(sb, table);

            sb.AppendLine();
        }

        /// <summary>
        /// What a team is reached at, for [Site]: its base URL, or for a Table Manager team the
        /// engine it starts -- a TM team has no URL, and printing the unused default of --away
        /// named a Lia server that took no part in the match.
        /// </summary>
        private static string SiteOf(TeamSpec team)
        {
            return team.BaseUrl;
        }

        /// <summary>
        /// One played board in the shape a daily event stores it (<c>challenge_board_results</c>, as
        /// <c>ChallengeApi.saveBoardResult</c> writes it for a seated engine entrant), so a script can
        /// publish a field table's boards without re-parsing the PBN: contract "3NT"/"5DX"/"Pass",
        /// declarer "-" when passed out, calls spelled "Pass"/"Double"/"Redouble"/"1NT" with their
        /// explanations, and the cards in PLAY order, which is what <c>play_pbn</c> holds.
        /// The Open room only -- the one room a field table has.
        /// </summary>
        private sealed record BoardResultRow(
            string Board, string Dealer, string Vulnerability, string Deal,
            string Contract, string Declarer, int Tricks, int NsScore,
            IReadOnlyList<BoardResultCall> Auction, string Play)
        {
            public static BoardResultRow From(RoomResult room)
            {
                var game = room.Game;
                var table = room.Table;
                var calls = table.Decisions
                    .Where(d => d.Phase == RobotDecisionPhase.Bid)
                    .Select(d => new BoardResultCall(CallName(d.Value), d.Explanation ?? "", d.Explanation ?? "", false))
                    .ToList();
                string play = string.Join(" ", table.PlayedTricks.SelectMany(t => t.Cards).Select(c => c.ToString()));
                var c = table.Contract;
                return new BoardResultRow(
                    game.Board ?? "",
                    game.Dealer.ToString(),
                    game.Vulnerable.ToPbnString(),
                    game.Deal!.ToPbnDealString(),
                    c == null ? "Pass" : $"{c.Level}{(c.Suit == PbnSuit.NoTrump ? "NT" : c.Suit.ToChar().ToString())}{(c.IsRedoubled ? "XX" : c.IsDoubled ? "X" : "")}",
                    c == null ? "-" : c.Declarer.ToString(),
                    c == null ? 0 : table.Tricks,
                    table.NsScore,
                    calls,
                    play);
            }

            /// <summary>The call as the browser's seat loop records it (RobotAutoplay.parseAPIBid).</summary>
            private static string CallName(string call)
            {
                string bid = (call ?? "").Trim().ToUpperInvariant();
                return bid switch
                {
                    "" or "P" or "PASS" or "--" => "Pass",
                    "X" or "D" or "DBL" or "DB" or "DOUBLE" => "Double",
                    "XX" or "R" or "RDBL" or "RD" or "REDOUBLE" => "Redouble",
                    _ when bid.EndsWith('N') && !bid.EndsWith("NT") => bid + "T",
                    _ => bid,
                };
            }
        }

        private sealed record BoardResultCall(string Bid, string Explanation, string DisplayExplanation, bool Alert);

        private static void WriteResultsJson(string? path, List<BoardResultRow> rows)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var json = System.Text.Json.JsonSerializer.Serialize(rows, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            });
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }

        private sealed record TimingRow(string Name, string Transport, int BidCount, double BidTimeMs, int PlayCount, double PlayTimeMs);

        /// <summary>
        /// <c>&lt;out&gt;_timing.json</c> beside the PBN, next to <c>_&lt;System&gt;_missing.json</c> and
        /// <c>_&lt;System&gt;_AutoGeneratedRules.json</c> -- <see cref="MatchResult.Timing"/> (the "Engine thinking
        /// time" table <see cref="PrintSummary"/> already prints to THIS process's console) as
        /// structured data, so a wrapper that runs several Abra.SeatMatch windows in parallel
        /// (run-match.ps1) can sum the same figures across windows instead of scraping formatted
        /// console text out of each window's redirected output.
        /// </summary>
        private static void WriteTimingJson(string outPath, MatchResult result)
        {
            string basePath = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(outPath)) ?? ".",
                Path.GetFileNameWithoutExtension(outPath));
            var rows = result.Timing
                .Select(kv => new TimingRow(kv.Key.Name, kv.Key.Transport, kv.Value.BidCount, kv.Value.BidTime.TotalMilliseconds, kv.Value.PlayCount, kv.Value.PlayTime.TotalMilliseconds))
                .ToList();
            var json = System.Text.Json.JsonSerializer.Serialize(rows, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            });
            File.WriteAllText($"{basePath}_timing.json", json, new UTF8Encoding(false));
        }

        /// <summary>
        /// Every Seat Robot API server this run plays against, with the default model its root
        /// reported at the start. What actually ANSWERED is counted as the match runs
        /// (<see cref="SeatRobotModels"/>) and read when the PBN is written, so a stopped run's file
        /// says the same as a finished one's.
        /// </summary>
        private static readonly List<(TeamSpec Team, string Url, string? DefaultModel)> ServerIdentities = new();

        /// <summary>The kinds that are a Seat Robot API server (a Brill.Service seat is ours; a TM engine is no URL).</summary>
        private static bool IsSeatApi(SeatRobotKind kind)
            => kind is SeatRobotKind.Lia or SeatRobotKind.Ben or SeatRobotKind.RoboBridge or SeatRobotKind.BboBen or SeatRobotKind.BridgeBaron or SeatRobotKind.SeatApi;

        /// <summary>
        /// Reads each Seat Robot API server's account of itself before the first board. One URL can serve
        /// several engines and change its default between two matches, so the record must say which one this was
        /// -- a replay against "the same URL" is otherwise not known to be against the same engine.
        /// </summary>
        private static async Task DescribeServersAsync(MatchOptions options, CancellationToken cancellationToken)
        {
            foreach (var team in new[] { options.Home, options.Away })
            {
                var urls = team.AllServers
                    .DistinctBy(SeatRobotModels.Key, StringComparer.OrdinalIgnoreCase);
                var opponents = ReferenceEquals(team, options.Home) ? options.Away : options.Home;
                var builds = new List<(string Url, string? Build)>();
                var requests = new List<(string Url, RequestSummary Request)>();
                foreach (var url in urls)
                {
                    using var robot = new SeatApiRobot(team.Name, url) { BearerToken = team.BearerToken };
                    var (defaultModel, _, build) = await robot.DescribeServerAsync(cancellationToken).ConfigureAwait(false);
                    builds.Add((url, build));
                    if (IsSeatApi(team.Kind))
                    {
                        ServerIdentities.Add((team, url, defaultModel));
                        var caps = await robot.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
                        requests.Add((url, DescribeRequest(team, opponents, url, caps)));
                    }
                }
                TeamBuilds[team.Name] = DescribeBuilds(builds);
                if (requests.Count > 0) TeamRequests[team.Name] = requests;
            }
        }

        /// <summary>
        /// What a Seat Robot API team's requests carried, per server, by team name: the PBN header's
        /// <c>Sent:</c> line. Filled before the first board from each server's <c>GET /</c>.
        /// </summary>
        private static readonly Dictionary<string, List<(string Url, RequestSummary Request)>> TeamRequests = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The parameters every request to one server carried, and what an author should know about them.</summary>
        internal sealed record RequestSummary(IReadOnlyList<string> Sent, IReadOnlyList<string> Notes);

        /// <summary>
        /// What every request to <paramref name="url"/> carried beyond the deal and the auction, worked
        /// out as <see cref="SeatApiRobot"/> builds it: the URL's own query and the team's extra
        /// parameters, then the shared system/carding names the server's <c>GET /</c> advertised -- a
        /// hand-set parameter of the same name wins. The configured shared names are not what the server
        /// was told when it advertised none or a hand-set parameter replaced one, and the notes say so:
        /// that is exactly what an engine's author checks the header for.
        /// </summary>
        internal static RequestSummary DescribeRequest(TeamSpec team, TeamSpec opponents, string url, SeatApiCapabilities caps)
        {
            static string Name(string p) { int eq = p.IndexOf('='); return eq > 0 ? p[..eq] : p; }
            int q = url.IndexOf('?');
            var byHand = (q < 0 ? Array.Empty<string>() : url[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
                .Concat(team.ExtraQueryParams)
                .Select(Uri.UnescapeDataString)
                .ToList();
            var shared = caps.SystemParams(team.SharedSystem, team.TheirSystemFor(opponents), team.OurCarding, team.TheirCardingFor(opponents))
                .Select(Uri.UnescapeDataString)
                .ToList();
            var sent = byHand.Concat(shared.Where(s => !byHand.Any(h => Name(h).Equals(Name(s), StringComparison.OrdinalIgnoreCase)))).ToList();

            var notes = new List<string>();
            var replaced = shared
                .Select(s => (Shared: s, Hand: byHand.FirstOrDefault(h => Name(h).Equals(Name(s), StringComparison.OrdinalIgnoreCase))))
                .Where(r => r.Hand != null && !r.Hand.Equals(r.Shared, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (replaced.Count > 0)
                notes.Add($"set by hand in place of the shared name{(replaced.Count == 1 ? "" : "s")}: "
                    + string.Join(", ", replaced.Select(r => $"{r.Hand} (not {r.Shared})")));
            bool HandSet(string name) => byHand.Any(h => Name(h).Equals(name, StringComparison.OrdinalIgnoreCase));
            string[] systemParams = { "ourSystem", "theirSystem", "ourCarding", "theirCarding" };
            var configured = new[]
            {
                ("ourSystem", team.SharedSystem, caps.PlaysSystems),
                ("theirSystem", team.TheirSystemFor(opponents), caps.ReadsSystems),
                ("ourCarding", team.OurCarding, caps.Cardings),
                ("theirCarding", team.TheirCardingFor(opponents), caps.Cardings),
            }.Where(c => c.Item2 != null && !HandSet(c.Item1)).ToList();
            if (!caps.SupportsSystems)
            {
                // Lia's own per-seat parameters (system_{our}=..., Match Control's "kind": "lia") ARE its systems:
                // the shared names were not sent, but it was not left on its start-up cards either. The note said
                // so until 2026-12-02 and read as if every Lia match played the container's defaults.
                if (configured.Count > 0 && PerSeatSystems(byHand))
                    notes.Add("its GET / lists no shared system names, so those were not sent; it was told its own "
                        + "and the opponents' systems per seat by the system_/carding_ parameters above");
                else if (configured.Count > 0)
                    notes.Add("its GET / lists no system names, so " + (systemParams.Any(HandSet)
                        ? "only the systems set by hand were sent"
                        : "the systems above were not sent; it played whatever it was started with"));
            }
            else
            {
                var unlisted = configured.Where(c => SeatApi.SeatApiCardNames.Advertised(c.Item2!, c.Item3) == null).ToList();
                if (unlisted.Count > 0)
                    notes.Add("not sent, as its GET / does not list the name: " + string.Join(", ", unlisted.Select(c => $"{c.Item1}={c.Item2}")));
                var defaulted = caps.Defaults.Where(d => !sent.Any(s => Name(s).Equals(d.Key, StringComparison.OrdinalIgnoreCase))).ToList();
                if (defaulted.Count > 0)
                    notes.Add("for what was not sent it used its own defaults: " +string.Join(" ", defaulted.Select(d => $"{d.Key}={d.Value}")));
            }
            if (caps.SupportsPlayers) notes.Add("each request also names the players (north/east/south/west), the event and the room");
            notes.AddRange(SessionPreferences.NotesFor(team.Name));
            if (team.WithholdAlerts || caps.ManualAlerts)
                notes.Add($"opponents' alerts withheld from it{(team.WithholdAlerts ? "" : " (its GET / says it handles alerts by hand)")}; their explanations are sent");
            return new RequestSummary(sent, notes);
        }

        /// <summary>
        /// Lia's per-seat system parameters (<c>system_ns</c>, <c>carding_{our}</c>, ...) among hand-set ones: the
        /// team is told its systems by them, so its shared name is only what the OTHER team's robots are told.
        /// </summary>
        internal static bool PerSeatSystems(IEnumerable<string> byHand)
            => byHand.Select(Uri.UnescapeDataString).Any(p => p.StartsWith("system_", StringComparison.OrdinalIgnoreCase)
                                                           || p.StartsWith("carding_", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Each team's build as its servers named it at the start (GET /: engine, version, build -- the Seat
        /// Robot API), by team name: the PBN header's <c>% Version</c> line and the live page. A team whose
        /// servers name none is absent.
        /// </summary>
        private static readonly Dictionary<string, string> TeamBuilds = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>One line for a team's servers: the build once when they agree, else each server's.</summary>
        private static string DescribeBuilds(List<(string Url, string? Build)> builds)
        {
            var named = builds.Where(b => b.Build != null).Select(b => b.Build!).Distinct(StringComparer.Ordinal).ToList();
            if (named.Count == 0) return "not reported";
            if (named.Count == 1 && builds.All(b => b.Build != null)) return named[0];
            return string.Join("; ", builds.Select(b => $"{b.Build ?? "not reported"} at {b.Url}"));
        }

        /// <summary>The build a team's servers named, or null (a Table Manager team, or a run that did not ask).</summary>
        internal static string? BuildOf(TeamSpec team) => TeamBuilds.TryGetValue(team.Name, out var b) ? b : null;

        /// <summary>The teams the PBN header describes.</summary>
        private static MatchOptions? HeaderTeams;

        /// <summary>
        /// The PBN header's block for each team -- one block per team, so an engine's author finds everything
        /// about their robot in one place and can confirm it. Never a bearer token.
        /// </summary>
        private static IEnumerable<string> TeamComments()
        {
            if (HeaderTeams is not { } options) yield break;
            foreach (var (side, team, other) in new[] { ("Home", options.Home, options.Away), ("Away", options.Away, options.Home) })
            {
                var robots = ServerIdentities.Where(s => ReferenceEquals(s.Team, team)).Select(s => new SeatRobotIdentity
                {
                    Name = s.Team.Name,
                    Url = s.Url,
                    DefaultModel = s.DefaultModel,
                    ModelsAnswered = SeatRobotModels.AnsweredBy(s.Url),
                }.Describe());
                TeamRequests.TryGetValue(team.Name, out var requests);
                TeamRequests.TryGetValue(other.Name, out var otherRequests);
                string? otherPlays = CardsOf(other, team, otherRequests).Plays.Card;
                foreach (var line in TeamBlock(side, team, other, BuildOf(team), robots, requests, otherPlays)) yield return line;
            }
        }

        /// <summary>
        /// One team's header block, labelled lines under "% Home team: X".
        /// </summary>
        internal static IEnumerable<string> TeamBlock(string side, TeamSpec team, TeamSpec opponents, string? build,
            IEnumerable<string> robotLines, IReadOnlyList<(string Url, RequestSummary Request)>? requests,
            string? opponentsPlay = null)
        {
            static string Line(string label, string value) => $"%   {label + ":",-9}{value}";

            yield return "%";
            yield return $"% {side} team: {team.Name}";
            var robots = robotLines.ToList();
            foreach (var robot in robots) yield return Line(RobotCommentPrefix.TrimEnd(':'), robot);
            {
                if (robots.Count == 0)
                    foreach (var url in team.AllServers.DistinctBy(SeatRobotModels.Key, StringComparer.OrdinalIgnoreCase))
                        yield return Line("Server", url);
                yield return Line("Build", build ?? "not reported");
            }

            // Two lines an author can check at a glance: the card the team plays, and the card it reads the
            // opponents with -- set against the card the opponents play, so a wrong reading shows. Card names
            // are the published cc/<name>.bbsa files (the Seat Robot API section 3).
            var (plays, reads) = CardsOf(team, opponents, requests);
            if (plays.Card != null) yield return Line("Plays", plays.Card + Told(plays));
            if (reads.Card != null)
            {
                string check = opponentsPlay == null ? ""
                    : SeatApi.SeatApiCardNames.Same(reads.Card, opponentsPlay) ? " -- the card they play"
                    : string.Equals(SeatApi.SeatApiCardNames.GenericByName(opponentsPlay), reads.Card, StringComparison.OrdinalIgnoreCase)
                        ? $" -- the generic {reads.Card}; they play {opponentsPlay}"
                        : $" -- they play {opponentsPlay}";
                yield return Line("Reads", $"{opponents.Name} as {reads.Card}{Told(reads)}{check}");
            }

            // The session GET / it was asked before the first board, and the cards it asked for (SessionPreferences):
            // what happened to each is a Note below.
            if (SessionPreferences.SessionFor(team.Name) is { } session) yield return Line("Session", session);

            if (requests is { Count: > 0 })
            {
                // One line when every server was sent the same; else one per server.
                bool same = requests.Select(r => string.Join(" ", r.Request.Sent)).Distinct(StringComparer.Ordinal).Count() == 1;
                foreach (var (url, request) in same ? requests.Take(1) : requests)
                    yield return Line("Sent", (request.Sent.Count == 0 ? "no parameters beyond the deal and the auction" : string.Join(" ", request.Sent))
                        + (same ? "" : $"   (to {url})"));
                foreach (var note in requests.SelectMany(r => r.Request.Notes).Distinct(StringComparer.Ordinal))
                    yield return Line("Note", note);
            }
            else
            {
                if (team.ExtraQueryParams.Count > 0)
                    yield return Line("Sent", string.Join(" ", team.ExtraQueryParams.Select(Uri.UnescapeDataString)));
                if (team.WithholdAlerts) yield return Line("Note", "opponents' alerts withheld from it; their explanations are sent");
            }
            yield return Line("Brill", $"connects {Connection(team.Kind)}; reads its calls with the {team.SystemName} system");
        }

        /// <summary>A card a team plays or reads with, and the parameter it went as when that is not the card's own name.</summary>
        internal readonly record struct TeamCard(string? Card, string? SentAs);

        private static string Told(TeamCard card) => card.SentAs != null ? $" (sent as {card.SentAs})" : "";

        /// <summary>
        /// The card <paramref name="team"/> plays and the one it reads <paramref name="opponents"/> with: what its
        /// requests carried -- <c>ourSystem</c>/<c>theirSystem</c> (an old name counts as its card), or Lia's
        /// <c>system_{our}</c>/<c>system_{their}</c> in its own names -- else the shared names it was given (a
        /// Table Manager robot behind Abra.TmSeatApi, which picks its cards from the players' names).
        /// </summary>
        internal static (TeamCard Plays, TeamCard Reads) CardsOf(TeamSpec team, TeamSpec opponents,
            IReadOnlyList<(string Url, RequestSummary Request)>? requests)
        {
            IReadOnlyList<string> sent = requests is { Count: > 0 }
                ? requests[0].Request.Sent
                : team.ExtraQueryParams.Select(Uri.UnescapeDataString).ToList();
            string? Value(string key) => sent.Select(s => s.Split('=', 2))
                .Where(p => p.Length == 2 && p[0].Equals(key, StringComparison.OrdinalIgnoreCase))
                .Select(p => Uri.UnescapeDataString(p[1])).FirstOrDefault();

            TeamCard Resolve(string? shared, string key, string perSeatKey, bool own)
            {
                if (Value(key) is { } v)
                {
                    string card = SeatApi.SeatApiCardNames.CardOrSelf(v);
                    return new(card, string.Equals(card, v, StringComparison.OrdinalIgnoreCase) ? null : $"{key}={v}");
                }
                // Lia's own names: its own card is still the shared name; how it reads the opponents is its name.
                if (Value(perSeatKey) is { } p)
                    return new(own ? shared ?? p : p, $"{perSeatKey}={p}");
                return new(shared, null);
            }
            return (Resolve(team.SharedSystem, "ourSystem", "system_{our}", own: true),
                    Resolve(opponents.SharedSystem, "theirSystem", "system_{their}", own: false));
        }

        /// <summary>The cards <paramref name="team"/> plays and reads with, as its PBN header block names them (<see cref="CardsOf"/>).</summary>
        private static (TeamCard Plays, TeamCard Reads) CardsNow(TeamSpec team, TeamSpec opponents)
            => CardsOf(team, opponents, TeamRequests.GetValueOrDefault(team.Name));

        /// <summary>
        /// How SeatMatch talks to a team, for the header. Every Seat Robot API kind is one wire format,
        /// and Match Control used to seat any such engine as <c>ben</c>, so "connects as Ben" read as
        /// though QPlus were BEN (now <see cref="SeatRobotKind.SeatApi"/>).
        /// </summary>
        internal static string Connection(SeatRobotKind kind) => kind switch
        {
            SeatRobotKind.BrillService => "to Brill.Service (/bid, /lead, /play)",
            _ => "through the Seat Robot API",
        };

        /// <summary>
        /// The PBN comment that names a robot's identity.
        /// </summary>
        private const string RobotCommentPrefix = "Robot:";

        private static void PrintModelsAnswered()
        {
            foreach (var s in ServerIdentities)
            {
                var models = SeatRobotModels.AnsweredBy(s.Url);
                Console.WriteLine(models.Count > 0
                    ? $"  {s.Team.Name} answered as {SeatRobotModels.Describe(models)}"
                    : $"  {s.Team.Name}: no answer named its model ({s.Url})");
            }
        }

        /// <summary>
        /// A started server that failed decisions and answered them with a fallback card or call
        /// played a different match from the one its result describes. Lia catches the exception,
        /// plays a fallback and leaves only a crash file, so the match itself shows nothing: the
        /// 2026-11-01 ten-window replay lost 1,171 of Lia's cards that way and read as Brill +354.
        /// The line is meant to be seen, and run-match.ps1 counts it across windows.
        /// </summary>
        private static readonly object PbnWriteLock = new();

        /// <summary>
        /// Writes the match PBN -- after every board and again at the end. Written to a sidecar and
        /// moved into place, so a process killed DURING a write leaves the previous board's complete
        /// file, never a torn one that --resume would refuse.
        /// </summary>
        private static void WritePbn(string path, StringBuilder pbn)
        {
            lock (PbnWriteLock) WritePbnUnlocked(path, pbn);
        }

        private static void WritePbnUnlocked(string path, StringBuilder pbn)
        {
            if (pbn.Length == 0) return;
            var header = new StringBuilder()
                .AppendLine("% PBN 2.1")
                .AppendLine("% EXPORT")
                .AppendLine($"% Written by {Abra.Shared.AbraInfo.Title}. Results are PLAYED at the table, not double-dummy.");
            foreach (var line in TeamComments()) header.AppendLine(line);
            if (HasCarryOver)
                header.AppendLine("%").AppendLine($"% Carry-over {Imps(CarryOver.Home)}-{Imps(CarryOver.Away)} IMPs (home-away), not in any board's score; the match result includes it.");
            // No BOM: run-match.ps1 concatenates one window's PBN after another byte for byte, and a
            // BOM is only valid at the very start of a file -- one riding in from window 2 onward
            // reads as a literal character to a strict PBN parser (e.g. endplay), which then rejects
            // the merged match.pbn with "Expected a tag" at that window's header line.
            string partial = path + ".partial";
            File.WriteAllText(partial, header.ToString() + pbn, new UTF8Encoding(false));
            File.Move(partial, path, overwrite: true);
        }

        // ------------------------------------------------------------------ Boards

        private static IReadOnlyList<MatchBoard> LoadBoards(Options opts)
        {
            if (opts.PbnPath != null)
            {
                if (!File.Exists(opts.PbnPath))
                    throw new FileNotFoundException($"PBN file not found: {opts.PbnPath}");

                var games = new SimplePbnParser().ParseBoardsFromFileContents(File.ReadAllText(opts.PbnPath));
                // A played match's PBN holds every board once PER ROOM (Open, then Closed, same
                // [Deal]). Taken record by record that queues each deal twice and the match plays
                // every board two times over, so a deal already on the list is dropped: the match
                // makes its own two rooms. Keyed on the deal, not the [Board] tag, which a file
                // joined from several sessions may repeat for different deals. Match Control counts
                // the file the same way (distinct boards), so --start/--boards mean the same there.
                var seenDeals = new HashSet<string>(StringComparer.Ordinal);
                var withDeal = games.Where(g => g.Deal != null).ToList();
                // Written from North: one board's records may give the deal from different seats (a field file does).
                var usable = withDeal.Where(g => seenDeals.Add(FieldScoring.DealKey(g.Deal!))).ToList();
                if (usable.Count == 0)
                    throw new InvalidOperationException($"{opts.PbnPath} contains no board with a [Deal].");
                if (usable.Count < withDeal.Count)
                    Console.WriteLine($"  {opts.PbnPath}: {withDeal.Count - usable.Count} record(s) repeat a deal already in the file "
                        + $"(a played match lists each board once per room) -- {usable.Count} distinct boards are played.");
                if (opts.Start > usable.Count)
                    throw new InvalidOperationException($"--start {opts.Start} is past the end of {opts.PbnPath} ({usable.Count} boards).");

                return usable.Skip(opts.Start - 1).Take(opts.BoardCount)
                    .Select((g, i) => new MatchBoard(
                        string.IsNullOrWhiteSpace(g.Board) ? (opts.Start + i).ToString(CultureInfo.InvariantCulture) : g.Board,
                        g.Dealer == PbnPlayer.Unknown ? PbnPlayer.N : g.Dealer,
                        g.Vulnerable,
                        g.Deal!.ToPbnDealString()))
                    .ToList();
            }

            return GeneratedBoards(opts.First, opts.BoardCount);
        }

        /// <summary>A random deal to start from, with room for the longest match after it.</summary>
        internal static int RandomFirst() => System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue - 100_000);

        /// <summary>The first deal of a match SeatMatch dealt itself, from its PBN (<see cref="AppendDealNumber"/>); null when it does not say.</summary>
        internal static int? FirstDealOf(string pbnPath)
        {
            if (!File.Exists(pbnPath)) return null;   // --resume says so itself
            int board = 0;
            foreach (string line in File.ReadLines(pbnPath))
            {
                if (line.StartsWith("[Board \"", StringComparison.Ordinal)) _ = int.TryParse(line[8..].TrimEnd(']', '"'), NumberStyles.None, CultureInfo.InvariantCulture, out board);
                else if (board > 0 && line.StartsWith("% BoardNumber ", StringComparison.Ordinal)
                         && int.TryParse(line[14..], NumberStyles.None, CultureInfo.InvariantCulture, out int deal) && deal >= board) return deal - board + 1;
            }
            return null;
        }

        /// <summary>
        /// Deals <paramref name="first"/>.. of the deterministic generator, numbered 1, 2, ... in the match, with
        /// the dealer and vulnerability of THAT number -- board 1 is North's, nobody vulnerable, as at a club. The
        /// generator's number (<see cref="MatchBoard.DealNumber"/>) gives the cards, each seat's hand as it is.
        /// </summary>
        private static List<MatchBoard> GeneratedBoards(int first, int count)
        {
            var boards = new List<MatchBoard>(count);
            for (int i = 0; i < count; i++)
            {
                int deal = first + i, board = i + 1;
                var dealer = BoardRotation.GetDealerForBoard(board);
                var hands = DealGenerator.GenerateHands(deal);
                if (hands == null || hands.Count != 4)
                    throw new InvalidOperationException($"Could not generate deal {deal}.");
                boards.Add(new MatchBoard(board.ToString(CultureInfo.InvariantCulture), dealer,
                    BoardRotation.GetVulnerabilityForBoard(board), new PbnDeal(hands, dealer).ToPbnDealString())
                {
                    DealNumber = deal,
                });
            }
            return boards;
        }

        // ------------------------------------------------------------------ Arguments

        private sealed class Options
        {
            public TeamSpec Home = null!;
            public TeamSpec Away = null!;
            public int BoardCount = 8;
            public int First = 1;
            public int Start = 1;
            public string? PbnPath;
            public string? HomeClosedUrl;
            public string? AwayClosedUrl;
            public string? HomePlayUrl;
            public string? AwayPlayUrl;
            // The SECOND seat's server (South/West) of each, when the flag was given two URLs.
            public string? HomePartnerUrl;
            public string? AwayPartnerUrl;
            public string? HomeClosedPartnerUrl;
            public string? AwayClosedPartnerUrl;
            public string? HomePlayPartnerUrl;
            public string? AwayPlayPartnerUrl;
            /// <summary><c>--home-exe-per-seat</c>: start one server per seat per room instead of one for the team.</summary>
            public string? OutPath;
            public string? ResultsJsonPath;
            public bool SingleRoom;
            public PbnPlayer? EntrantSeat;
            /// <summary>--field-scoring: score the field table against the results in the --pbn file (FieldScoring).</summary>
            public bool FieldScoring;
            public bool ParallelRooms;
            public bool IndependentRooms;
            public bool Archive;
            public bool StopOnError;
            public string? PauseFile;
            public bool NoPauseKey;
            public bool NoReplayPrompt;
            public bool PauseOnFailure;
            public string? ResumePath;
            public bool Verbose;
            public bool NoExplanations;
            public bool NoServiceLogs;
            public string? ServiceLogDir;
            public bool NoPackage;
            public bool NoAudit;
            /// <summary>--report-live: a LIVE line with the running result after every board (Match Control reads it).</summary>
            public bool ReportLive;
            public string? AuditorPath;
            public string? ReportDir;
            public string? ReportLabel;
            public EngineConfigPatch.Loaded? HomeEngineConfig;
            public EngineConfigPatch.Loaded? AwayEngineConfig;
            public int TimeoutMinutes = 5;
            /// <summary>Each side's thinking time per board, in seconds; 0 keeps no time (<c>--time-per-board</c>).</summary>
            public int TimePerBoardSeconds = DefaultTimePerBoardSeconds;
            /// <summary>Serve the live viewer on this port (<c>--watch</c>); null = no viewer.</summary>
            public int? WatchPort;
            /// <summary>Minimum milliseconds between two decisions in a room, for a viewer (<c>--watch-pace</c>).</summary>
            public int WatchPaceMs;
            /// <summary>A file holding the pace in ms, re-read while the match plays (<c>--pace-file</c>); null = the pace is fixed.</summary>
            public string? PaceFile;
            /// <summary>Posted to <c>--publish</c> only while this file exists (<c>--on-air-file</c>); null = always.</summary>
            public string? OnAirFile;
            /// <summary>A Abra.LiveHost to post the live state to (<c>--publish</c>); null = none.</summary>
            public string? PublishUrl;
            /// <summary>BridgeRez's push URL for the event (<c>--bridgerez</c>); null = rooms are not sent there.</summary>
            public string? BridgerezUrl;
            /// <summary>The environment variable holding BridgeRez's push token (<c>--bridgerez-token-env</c>).</summary>
            public string BridgerezTokenEnv = "BRIDGEREZ_TOKEN";
            /// <summary>Start the BridgeRez event over on the first request (<c>--bridgerez-reset</c>).</summary>
            public bool BridgerezReset;
            /// <summary>The tournament's name (<c>--tournament</c>), the PBN tag [Tournament]. Not [Event]: that says which program wrote the file.</summary>
            public string? Tournament;
            /// <summary>
            /// The whole-match resend at the end is NOT marked <c>final=1</c> (<c>--bridgerez-no-final</c>): the
            /// BridgeRez event is a whole tournament, which ends after its last match, not this one.
            /// </summary>
            public bool BridgerezNoFinal;
            /// <summary>
            /// The teams' names in what is sent to BridgeRez (<c>--bridgerez-home-name</c>/<c>--bridgerez-away-name</c>):
            /// the tournament's, which BridgeRez knows them by. The match file and the live page keep SeatMatch's own.
            /// </summary>
            public string? BridgerezHomeName, BridgerezAwayName;
            /// <summary>The PBN <c>[Round]</c> tag on every record (<c>--round</c>); null = none.</summary>
            public string? Round;
            /// <summary>The PBN <c>[Stage]</c> tag on every record (<c>--stage</c>, e.g. round_robin, semifinal); null = none.</summary>
            public string? Stage;
            /// <summary>A line over the match on the live page (<c>--watch-title</c>).</summary>
            public string? WatchTitle;
            /// <summary>A page about the match's event that the live page links to (<c>--watch-link</c>), e.g. a tournament's standings.</summary>
            public string? WatchLink;
            /// <summary>The text of that link (<c>--watch-link-text</c>).</summary>
            public string? WatchLinkText;
            /// <summary>Number the boards on the live page from this (<c>--watch-board-from</c>); the PBN keeps the real numbers.</summary>
            public int? WatchBoardFrom;
            /// <summary>The match's id on the live host (<c>--match-id</c>, Match Control's job id); null = a random one.</summary>
            public string? MatchId;
            /// <summary>IMPs each team brings into the match (<c>--carry-over H:A</c>), counted in every total.</summary>
            public decimal CarryHome;
            public decimal CarryAway;
        }

        /// <summary>
        /// The carry-over of this run, in IMPs: what each team brings into the match from an earlier
        /// stage (a knockout's previous segment, a seeding). Static because it is printed by the
        /// header, every board line, the summary and the PBN writer alike. (0, 0) = none.
        /// </summary>
        private static (decimal Home, decimal Away) CarryOver;

        private static bool HasCarryOver => CarryOver.Home != 0 || CarryOver.Away != 0;

        /// <summary>An IMP figure as a scoreboard writes it: 12, 12.5, never 12.0.</summary>
        private static string Imps(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary><c>--carry-over 12.5:0</c> -- home first, as every score here is. Halves are usual.</summary>
        internal static (decimal Home, decimal Away) ParseCarryOver(string value)
        {
            string[] parts = value.Split(':');
            if (parts.Length == 2
                && decimal.TryParse(parts[0], NumberStyles.Number, CultureInfo.InvariantCulture, out decimal home)
                && decimal.TryParse(parts[1], NumberStyles.Number, CultureInfo.InvariantCulture, out decimal away)
                && home >= 0 && away >= 0 && home <= 1000 && away <= 1000)
                return (home, away);
            CliArgs.Fail($"--carry-over takes HOME:AWAY in IMPs, e.g. 12.5:0 -- not \"{value}\".");
            return (0, 0);
        }

        /// <summary>
        /// The computer-bridge figure: 2 minutes per side per board (32 minutes per 16 boards), which
        /// the daily events also use. Sent to the robots as the Seat Robot API's time control; advisory.
        /// </summary>
        private const int DefaultTimePerBoardSeconds = 120;

        internal static readonly string[] KnownFlags =
        {
            "--help", "-h", "-v", "--verbose",
            "--boards", "--first", "--pbn", "--start", "--out", "--results-json",
            "--home", "--home-kind", "--home-name", "--home-system", "--home-engine", "--home-param", "--home-shared-system", "--home-shared-carding", "--home-own-carding", "--home-reads-carding", "--home-reads-system",
            "--away", "--away-kind", "--away-name", "--away-system", "--away-engine", "--away-param", "--away-shared-system", "--away-shared-carding", "--away-own-carding", "--away-reads-carding", "--away-reads-system",
            "--home-closed", "--away-closed", "--home-play", "--away-play", "--home-token-env", "--away-token-env", "--home-withhold-alerts", "--away-withhold-alerts", "--home-card-chosen", "--away-card-chosen", "--home-told-nothing", "--away-told-nothing",

            "--single-room", "--parallel-rooms", "--independent-rooms", "--entrant-seat", "--field-scoring", "--archive", "--no-explanations", "--timeout", "--time-per-board",
            "--stop-on-error", "--pause-file", "--no-pause-key", "--no-replay-prompt", "--pause-on-failure", "--resume", 
            "--write-boards", "--past-state", "--replay", "--match-id", "--show-cards",
            "--service-logs", "--no-service-logs", "--no-package", "--no-audit", "--auditor", "--report-dir", "--report-label", "--report-live",

            "--home-engine-config", "--away-engine-config", "--home-engine-pair", "--away-engine-pair",
            "--watch", "--watch-pace", "--pace-file", "--on-air-file", "--publish", "--watch-title", "--watch-link", "--watch-link-text", "--watch-board-from", "--carry-over",
            "--bridgerez", "--bridgerez-token-env", "--bridgerez-reset", "--bridgerez-no-final", "--bridgerez-home-name", "--bridgerez-away-name", "--tournament", "--round", "--stage",
        };

        internal static readonly string[] FlagsTakingValue =
        {
            "--boards", "--first", "--pbn", "--start", "--out", "--results-json",
            "--home", "--home-kind", "--home-name", "--home-system", "--home-engine", "--home-param", "--home-shared-system", "--home-shared-carding", "--home-own-carding", "--home-reads-carding", "--home-reads-system",
            "--away", "--away-kind", "--away-name", "--away-system", "--away-engine", "--away-param", "--away-shared-system", "--away-shared-carding", "--away-own-carding", "--away-reads-carding", "--away-reads-system",
            "--home-closed", "--away-closed", "--home-play", "--away-play", "--home-token-env", "--away-token-env",

            "--timeout", "--time-per-board", "--pause-file", "--service-logs", "--entrant-seat", "--resume",
            "--write-boards", "--past-state", "--replay", "--match-id", "--auditor", "--report-dir", "--report-label",

            "--home-engine-config", "--away-engine-config", "--home-engine-pair", "--away-engine-pair",
            "--watch", "--watch-pace", "--pace-file", "--on-air-file", "--publish", "--watch-title", "--watch-link", "--watch-link-text", "--watch-board-from", "--carry-over",
            "--bridgerez", "--bridgerez-token-env", "--bridgerez-home-name", "--bridgerez-away-name", "--tournament", "--round", "--stage",
        };

        private static Options ParseArgs(string[] args)
        {
            var o = new Options();

            string homeUrl = "http://127.0.0.1:5200", awayUrl = LiaDefaultBaseUrl;
            string homeKind = "brill", awayKind = "lia";
            string? homeName = null, awayName = null;
            string homeSystem = "Brill", awaySystem = "Lia";
            string homeEngine = "brill", awayEngine = "brill";
            bool homeEngineGiven = false, awayEngineGiven = false;
            string? homeEngineConfigPath = null, awayEngineConfigPath = null;
            string homeEnginePair = "ns", awayEnginePair = "ew";
            var homeParams = new List<string>();
            var awayParams = new List<string>();
            string? homeTokenEnv = null, awayTokenEnv = null;
            bool homeWithholdAlerts = false, awayWithholdAlerts = false;
            bool homeCardChosen = false, awayCardChosen = false, homeToldNothing = false, awayToldNothing = false;
            string? homeReadsSystem = null, awayReadsSystem = null;
            string? homeShared = null, awayShared = null, homeSharedCarding = null, awaySharedCarding = null;
            string? homeOwnCarding = null, awayOwnCarding = null, homeReadsCarding = null, awayReadsCarding = null;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--boards": o.BoardCount = CliArgs.RequireInt(args, ref i, 1, 10000); break;
                    case "--first": o.First = CliArgs.RequireInt(args, ref i, 1, int.MaxValue); break;
                    case "--start": o.Start = CliArgs.RequireInt(args, ref i, 1, int.MaxValue); break;
                    case "--pbn": o.PbnPath = CliArgs.RequireValue(args, ref i); break;
                    case "--out": o.OutPath = CliArgs.RequireValue(args, ref i); break;
                    case "--results-json": o.ResultsJsonPath = CliArgs.RequireValue(args, ref i); break;
                    case "--timeout": o.TimeoutMinutes = CliArgs.RequireInt(args, ref i, 1, 120); break;
                    case "--time-per-board": o.TimePerBoardSeconds = CliArgs.RequireInt(args, ref i, 0, 3600); break;

                    case "--home": (homeUrl, o.HomePartnerUrl) = SeatUrls("--home", CliArgs.RequireValue(args, ref i)); break;
                    case "--home-kind": homeKind = CliArgs.ParseChoice("--home-kind", CliArgs.RequireValue(args, ref i), "brill", "lia", "ben", "bboben", "bridgebaron", "robo", "seatapi"); break;
                    case "--home-name": homeName = CliArgs.RequireValue(args, ref i); break;
                    case "--home-system": homeSystem = SystemNames.Canonical(CliArgs.RequireValue(args, ref i)); break;
                    case "--home-engine": homeEngine = CliArgs.RequireValue(args, ref i); homeEngineGiven = true; break;
                    case "--home-engine-config": homeEngineConfigPath = Path.GetFullPath(CliArgs.RequireValue(args, ref i)); break;
                    case "--home-engine-pair": homeEnginePair = CliArgs.ParseChoice("--home-engine-pair", CliArgs.RequireValue(args, ref i), "ns", "ew"); break;
                    case "--home-param": homeParams.Add(CliArgs.RequireValue(args, ref i)); break;
                    case "--home-shared-system": homeShared = CliArgs.RequireValue(args, ref i); break;
                    case "--home-shared-carding": homeSharedCarding = CliArgs.RequireValue(args, ref i); break;
                    case "--home-own-carding": homeOwnCarding = CliArgs.RequireValue(args, ref i); break;
                    case "--home-reads-carding": homeReadsCarding = CliArgs.RequireValue(args, ref i); break;
                    case "--home-reads-system": homeReadsSystem = CliArgs.RequireValue(args, ref i); break;
                    case "--home-told-nothing": homeToldNothing = true; break;
                    case "--home-closed": (o.HomeClosedUrl, o.HomeClosedPartnerUrl) = SeatUrls("--home-closed", CliArgs.RequireValue(args, ref i)); break;
                    case "--home-play": (o.HomePlayUrl, o.HomePlayPartnerUrl) = SeatUrls("--home-play", CliArgs.RequireValue(args, ref i)); break;
                    case "--home-token-env": homeTokenEnv = CliArgs.RequireValue(args, ref i); break;
                    case "--home-withhold-alerts": homeWithholdAlerts = true; break;
                    case "--home-card-chosen": homeCardChosen = true; break;

                    case "--away": (awayUrl, o.AwayPartnerUrl) = SeatUrls("--away", CliArgs.RequireValue(args, ref i)); break;
                    case "--away-kind": awayKind = CliArgs.ParseChoice("--away-kind", CliArgs.RequireValue(args, ref i), "brill", "lia", "ben", "bboben", "bridgebaron", "robo", "seatapi"); break;
                    case "--away-name": awayName = CliArgs.RequireValue(args, ref i); break;
                    case "--away-system": awaySystem = SystemNames.Canonical(CliArgs.RequireValue(args, ref i)); break;
                    case "--away-engine": awayEngine = CliArgs.RequireValue(args, ref i); awayEngineGiven = true; break;
                    case "--away-engine-config": awayEngineConfigPath = Path.GetFullPath(CliArgs.RequireValue(args, ref i)); break;
                    case "--away-engine-pair": awayEnginePair = CliArgs.ParseChoice("--away-engine-pair", CliArgs.RequireValue(args, ref i), "ns", "ew"); break;
                    case "--away-param": awayParams.Add(CliArgs.RequireValue(args, ref i)); break;
                    case "--away-shared-system": awayShared = CliArgs.RequireValue(args, ref i); break;
                    case "--away-shared-carding": awaySharedCarding = CliArgs.RequireValue(args, ref i); break;
                    case "--away-own-carding": awayOwnCarding = CliArgs.RequireValue(args, ref i); break;
                    case "--away-reads-carding": awayReadsCarding = CliArgs.RequireValue(args, ref i); break;
                    case "--away-reads-system": awayReadsSystem = CliArgs.RequireValue(args, ref i); break;
                    case "--away-told-nothing": awayToldNothing = true; break;
                    case "--away-closed": (o.AwayClosedUrl, o.AwayClosedPartnerUrl) = SeatUrls("--away-closed", CliArgs.RequireValue(args, ref i)); break;
                    case "--away-play": (o.AwayPlayUrl, o.AwayPlayPartnerUrl) = SeatUrls("--away-play", CliArgs.RequireValue(args, ref i)); break;
                    case "--away-token-env": awayTokenEnv = CliArgs.RequireValue(args, ref i); break;
                    case "--away-withhold-alerts": awayWithholdAlerts = true; break;
                    case "--away-card-chosen": awayCardChosen = true; break;

                    case "--single-room": o.SingleRoom = true; break;
                    case "--entrant-seat":
                        o.EntrantSeat = CliArgs.ParseChoice("--entrant-seat", CliArgs.RequireValue(args, ref i).ToUpperInvariant(), "N", "E", "S", "W") switch
                        {
                            "N" => PbnPlayer.N, "E" => PbnPlayer.E, "S" => PbnPlayer.S, _ => PbnPlayer.W,
                        };
                        break;
                    case "--parallel-rooms": o.ParallelRooms = true; break;
                    case "--independent-rooms": o.ParallelRooms = true; o.IndependentRooms = true; break;
                    case "--watch": o.WatchPort = CliArgs.RequireInt(args, ref i, 1, 65535); break;
                    case "--watch-pace": o.WatchPaceMs = CliArgs.RequireInt(args, ref i, 0, 60000); break;
                    case "--pace-file": o.PaceFile = CliArgs.RequireValue(args, ref i); break;
                    case "--on-air-file": o.OnAirFile = CliArgs.RequireValue(args, ref i); break;
                    case "--watch-title": o.WatchTitle = CliArgs.RequireValue(args, ref i); break;
                    case "--watch-link": o.WatchLink = CliArgs.RequireValue(args, ref i); break;
                    case "--watch-link-text": o.WatchLinkText = CliArgs.RequireValue(args, ref i); break;
                    case "--watch-board-from": o.WatchBoardFrom = CliArgs.RequireInt(args, ref i, 1, 1000000); break;
                    case "--match-id": o.MatchId = CliArgs.RequireValue(args, ref i); break;
                    case "--publish":
                        o.PublishUrl = CliArgs.RequireValue(args, ref i);
                        if (!Uri.TryCreate(o.PublishUrl, UriKind.Absolute, out var host) || (host.Scheme != Uri.UriSchemeHttp && host.Scheme != Uri.UriSchemeHttps))
                            CliArgs.Fail($"--publish needs an http:// URL (e.g. http://localhost:8099/), not '{o.PublishUrl}'.");
                        break;
                    case "--bridgerez":
                        o.BridgerezUrl = CliArgs.RequireValue(args, ref i);
                        if (!Uri.TryCreate(o.BridgerezUrl, UriKind.Absolute, out var push) || (push.Scheme != Uri.UriSchemeHttps && push.Scheme != Uri.UriSchemeHttp))
                            CliArgs.Fail($"--bridgerez needs BridgeRez's push URL (https://bridgerez.com/api/push/<event>), not '{o.BridgerezUrl}'.");
                        break;
                    case "--bridgerez-token-env": o.BridgerezTokenEnv = CliArgs.RequireValue(args, ref i); break;
                    case "--bridgerez-reset": o.BridgerezReset = true; break;
                    case "--bridgerez-no-final": o.BridgerezNoFinal = true; break;
                    case "--bridgerez-home-name": o.BridgerezHomeName = PbnTagValue("--bridgerez-home-name", CliArgs.RequireValue(args, ref i)); break;
                    case "--bridgerez-away-name": o.BridgerezAwayName = PbnTagValue("--bridgerez-away-name", CliArgs.RequireValue(args, ref i)); break;
                    case "--tournament": o.Tournament = PbnTagValue("--tournament", CliArgs.RequireValue(args, ref i)); break;
                    case "--round": o.Round = PbnTagValue("--round", CliArgs.RequireValue(args, ref i)); break;
                    case "--stage": o.Stage = PbnTagValue("--stage", CliArgs.RequireValue(args, ref i)); break;
                    case "--carry-over": (o.CarryHome, o.CarryAway) = ParseCarryOver(CliArgs.RequireValue(args, ref i)); break;
                    case "--archive": o.Archive = true; break;
                    case "--stop-on-error": o.StopOnError = true; break;
                    case "--pause-file": o.PauseFile = CliArgs.RequireValue(args, ref i); break;
                    case "--no-pause-key": o.NoPauseKey = true; break;
                    case "--no-replay-prompt": o.NoReplayPrompt = true; break;
                    case "--pause-on-failure": o.PauseOnFailure = true; break;
                    case "--resume": o.ResumePath = CliArgs.RequireValue(args, ref i); break;
                    case "--no-explanations": o.NoExplanations = true; break;
                    case "--service-logs": o.ServiceLogDir = CliArgs.RequireValue(args, ref i); break;
                    case "--no-service-logs": o.NoServiceLogs = true; break;
                    case "--no-package": o.NoPackage = true; break;
                    case "--report-dir": o.ReportDir = Path.GetFullPath(CliArgs.RequireValue(args, ref i)); break;
                    case "--report-label": o.ReportLabel = CliArgs.RequireValue(args, ref i); break;
                    case "--show-cards": break;   // handled in Main
                    case "--no-audit": o.NoAudit = true; break;
                    case "--report-live": o.ReportLive = true; break;
                    case "--field-scoring": o.FieldScoring = true; break;
                    case "--auditor": o.AuditorPath = CliArgs.RequireValue(args, ref i); break;
                    case "-v":
                    case "--verbose": o.Verbose = true; break;
                }
            }

            if (o.NoPackage && o.ReportDir != null)
                CliArgs.Fail("--report-dir files the match package as a report and --no-package turns the package off; give one.");
            if (o.ReportLabel != null && o.ReportDir == null)
                CliArgs.Fail("--report-label names the report --report-dir files; give --report-dir too.");
            if (o.PauseOnFailure && string.IsNullOrWhiteSpace(o.PauseFile))
                CliArgs.Fail("--pause-on-failure pauses the match by writing the --pause-file, and is resumed by deleting it; give --pause-file too.");
            if (o.NoAudit && o.AuditorPath != null)
                CliArgs.Fail("--auditor names the Auditor to run after the match and --no-audit turns the audit off; give one.");
            if (o.NoServiceLogs && o.ServiceLogDir != null)
                CliArgs.Fail("--service-logs names where the service logs go and --no-service-logs turns them off; give one.");
            // The JSON is built from the boards played in THIS run (it needs each board's decisions,
            // which a carried board no longer has), so a resumed run's file would silently be a
            // partial one -- refused rather than written.
            if (o.ResumePath != null && o.ResultsJsonPath != null)
                CliArgs.Fail("--resume carries boards over as PBN text, which holds no decisions, so --results-json would list only the boards played now. Give one.");

            // Read now, so a missing file or a wrong pair is a usage error, and so the config's engine type
            // becomes --<side>-engine unless that was given -- the service lets engine= win over the config, and
            // a silent Brill engine under an ACE config is no rematch.
            o.HomeEngineConfig = LoadEngineConfig("home", homeEngineConfigPath, homeEnginePair, homeKind, ref homeEngine, homeEngineGiven);
            o.AwayEngineConfig = LoadEngineConfig("away", awayEngineConfigPath, awayEnginePair, awayKind, ref awayEngine, awayEngineGiven);

            EngineConfigPatch.Loaded? LoadEngineConfig(string side, string? path, string pair, string kind, ref string engine, bool engineGiven)
            {
                if (path == null)
                {
                    if (args.Contains($"--{side}-engine-pair"))
                        CliArgs.Fail($"--{side}-engine-pair picks the pair of the file --{side}-engine-config names; give --{side}-engine-config too.");
                    return null;
                }
                if (kind != "brill")
                    CliArgs.Fail($"--{side}-engine-config is a Brill.Service play-engine config, so it needs --{side}-kind brill.");
                if (!File.Exists(path))
                    CliArgs.Fail($"--{side}-engine-config: \"{path}\" does not exist.");
                EngineConfigPatch.Loaded loaded;
                try
                {
                    loaded = EngineConfigPatch.Load(path, pair);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
                {
                    CliArgs.Fail($"--{side}-engine-config: {ex.Message}");
                    throw;
                }
                if (loaded.EngineType != null && !string.Equals(loaded.EngineType, engine, StringComparison.OrdinalIgnoreCase))
                {
                    if (engineGiven)
                        CliArgs.Fail($"--{side}-engine {engine} contradicts {loaded.Source}, which plays the {loaded.EngineType} engine; drop one.");
                    engine = loaded.EngineType;
                }
                return loaded;
            }

            CheckSeatServers("home", homeUrl, o.HomePartnerUrl, o.HomeClosedUrl, o.HomeClosedPartnerUrl, o.HomePlayUrl, o.HomePlayPartnerUrl);
            CheckSeatServers("away", awayUrl, o.AwayPartnerUrl, o.AwayClosedUrl, o.AwayClosedPartnerUrl, o.AwayPlayUrl, o.AwayPlayPartnerUrl);

            // One server per SEAT: --<side> first,second (and the same for --<side>-closed and
            // --<side>-play). Every flag that names a server must then name one per seat, or the
            // partners would still meet in a shared process -- the thing the split exists to rule out.
            void CheckSeatServers(string side, string url, string? partner, string? closed, string? closedPartner,
                string? play, string? playPartner)
            {
                bool split = partner != null;
                if (!split && closedPartner != null)
                    CliArgs.Fail($"--{side}-closed names two servers (one per seat) but --{side} names one; give --{side} two as well, first,second.");
                if (!split && playPartner != null)
                    CliArgs.Fail($"--{side}-play names two servers (one per seat) but --{side} names one; give --{side} two as well, first,second.");
                if (!split) return;
                if (closed != null && closedPartner == null)
                    CliArgs.Fail($"--{side} names one server per seat but --{side}-closed names one for both; give it two, first,second -- or leave it out and the Closed room uses the same two.");
                if (play != null && playPartner == null)
                    CliArgs.Fail($"--{side} names one server per seat but --{side}-play names one for both; give it two, first,second.");
                if (o.EntrantSeat != null)
                    CliArgs.Fail($"--entrant-seat seats one robot and Brill in the other three; per-seat servers (two URLs in --{side}) do not apply.");
                foreach (var (a, b, flag) in new[] { (url, partner, $"--{side}"), (closed, closedPartner, $"--{side}-closed"), (play, playPartner, $"--{side}-play") })
                    if (a != null && b != null && string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                        CliArgs.Fail($"{flag} names the same server twice ({a}); one server per seat needs two different ones.");
            }
            // --<side>-play sends a Seat Robot API team's /lead and /play to another server (its /bid
            // stays on --<side>): only those kinds have the endpoints.
            if (o.HomePlayUrl != null && !IsSeatApiKind(homeKind))
                CliArgs.Fail("--home-play names the server that plays a Seat Robot API team's cards, so it needs --home-kind lia, ben, bboben, bridgebaron, robo or seatapi.");
            if (o.AwayPlayUrl != null && !IsSeatApiKind(awayKind))
                CliArgs.Fail("--away-play names the server that plays a Seat Robot API team's cards, so it needs --away-kind lia, ben, bboben, bridgebaron, robo or seatapi.");

            // A second server for a room that is never played is a typo, not a configuration.
            if (o.SingleRoom && o.IndependentRooms)
                CliArgs.Fail("--independent-rooms lets the two rooms run apart; --single-room plays one.");
            if (o.EntrantSeat != null && (o.SingleRoom || o.ParallelRooms || o.HomeClosedUrl != null || o.AwayClosedUrl != null))
                CliArgs.Fail("--entrant-seat plays ONE room (a field table), so --single-room, --parallel-rooms, --home-closed and --away-closed do not apply.");
            if (o.FieldScoring && (o.EntrantSeat == null || o.PbnPath == null))
                CliArgs.Fail("--field-scoring scores a field table (--entrant-seat) against the results in its board file (--pbn <field.pbn>); it needs both.");
            if ((o.CarryHome != 0 || o.CarryAway != 0) && (o.SingleRoom || o.EntrantSeat != null))
                CliArgs.Fail("--carry-over is IMPs carried into a two-room match; --single-room and --entrant-seat score no IMPs.");
            if (o.SingleRoom && (o.HomeClosedUrl != null || o.AwayClosedUrl != null))
                CliArgs.Fail("--home-closed / --away-closed name the Closed room's server, which --single-room does not play.");
            if (o.BridgerezUrl != null && (o.SingleRoom || o.EntrantSeat != null))
                CliArgs.Fail("--bridgerez sends a teams match, two rooms to a board; --single-room and --entrant-seat play one.");
            if (o.OnAirFile != null && o.PublishUrl == null)
                CliArgs.Fail("--on-air-file goes with --publish <url>: it decides when the match is posted there.");
            if (o.BridgerezUrl == null && (o.BridgerezReset || o.BridgerezNoFinal || args.Contains("--bridgerez-token-env")
                                           || o.BridgerezHomeName != null || o.BridgerezAwayName != null))
                CliArgs.Fail("--bridgerez-reset, --bridgerez-no-final, --bridgerez-token-env and --bridgerez-home-name/-away-name go with --bridgerez <push-url>.");
            if ((o.BridgerezHomeName == null) != (o.BridgerezAwayName == null))
                CliArgs.Fail("--bridgerez-home-name and --bridgerez-away-name go together.");

            if (o.PbnPath == null && args.Contains("--start"))
                CliArgs.Fail("--start selects a board of a --pbn file; use --first for the generated board number.");
            if (o.PbnPath != null && args.Contains("--first"))
                CliArgs.Fail("--first is the generated board number and means nothing with --pbn; use --start.");
            // Without --first: other boards every time, or everybody who tries ABRA would play the same ones. A match that is
            // carried on keeps its own.
            if (o.PbnPath == null && !args.Contains("--first"))
                o.First = o.ResumePath == null ? RandomFirst() : FirstDealOf(o.ResumePath) ?? 1;

            // The system a team plays defaults by its KIND, not by which side it sits on. A fixed
            // "Brill" home / "Lia" away was harmless while /bid ignored the pair; now that a Brill
            // service bids with it, `--away-kind brill` with no --away-system would have played
            // Lia's system in the away seats of a Brill-vs-Brill match.
            // seatapi is any Seat Robot API server, so there is no system to assume: guessing one (it used
            // to be BEN-21GF, as every such engine was seated as ben) reads its calls with the wrong rules.
            foreach (var (side, kind) in new[] { ("home", homeKind), ("away", awayKind) })
            {
                if (kind != "seatapi") continue;
                if (!args.Contains($"--{side}-system"))
                    CliArgs.Fail($"--{side}-kind seatapi is any Seat Robot API server, so it needs --{side}-system: the system Brill reads its calls with.");
                if (!args.Contains($"--{side}"))
                    CliArgs.Fail($"--{side}-kind seatapi is any Seat Robot API server, so it needs --{side}: its URL (there is no default).");
            }
            if (!args.Contains("--home-system"))
                homeSystem = DefaultSystem(homeKind);
            if (!args.Contains("--away-system"))
                awaySystem = DefaultSystem(awayKind);

            // A BEN team with no URL is BEN's own default, gameapi's port 8085 -- not the Brill.Service
            // or Lia address the side would otherwise fall back to.
            if (homeKind == "ben" && !args.Contains("--home")) homeUrl = BenDefaultBaseUrl;
            if (awayKind == "ben" && !args.Contains("--away")) awayUrl = BenDefaultBaseUrl;
            // The same for a RoboBridge team: its client's own port 5000.
            if (homeKind == "robo" && !args.Contains("--home")) homeUrl = RoboBridgeDefaultBaseUrl;
            if (awayKind == "robo" && !args.Contains("--away")) awayUrl = RoboBridgeDefaultBaseUrl;
            // And a BBO Ben team: BBO's own server.
            if (homeKind == "bboben" && !args.Contains("--home")) homeUrl = BboBenDefaultBaseUrl;
            if (awayKind == "bboben" && !args.Contains("--away")) awayUrl = BboBenDefaultBaseUrl;
            // And Bridge Baron, BBO's other hosted robot.
            if (homeKind == "bridgebaron" && !args.Contains("--home")) homeUrl = BridgeBaronDefaultBaseUrl;
            if (awayKind == "bridgebaron" && !args.Contains("--away")) awayUrl = BridgeBaronDefaultBaseUrl;

            static string DefaultSystem(string kind) => kind switch
            {
                "lia" => "Lia",
                "ben" => "BEN-21GF",
                // BBO's BEN plays BBO's GIB 2/1 and explains its calls in GIB's words.
                "bboben" => "BBOGib",
                // Bridge Baron plays its own 2/1, modelled by Systems/BridgeBaron (until 2026-12-14
                // it was read through BBOGib, from before that model existed).
                "bridgebaron" => "BridgeBaron",
                "robo" => "RoboBridge",
                _ => "Brill",
            };

            // The Seat Robot API's shared names (the Seat Robot API section 3) for a team that was given none:
            // only Brill's own system has one we can state for certain -- Brill (old name BRILL:OWN), system and
            // carding (its UDCA attitude, Systems/Brill/carding.json, is part of it). Every other team's is
            // unknown unless --*-shared-system says it, and an unknown name is never sent.
            static string? DefaultSharedSystem(string kind, string system)
                => kind == "brill" && system == "Brill" ? "Brill" : null;
            static string? DefaultSharedCarding(string kind, string system, string? givenSystem)
                => givenSystem == null && kind == "brill" && system == "Brill" ? "Brill" : null;

            string? homeToken = ReadToken("home", homeTokenEnv, homeKind);
            string? awayToken = ReadToken("away", awayTokenEnv, awayKind);

            // Refused here rather than when the first robot is built, so a clear-text URL to a
            // remote robot stops the run before any engine is started.
            RequireSecureSeatUrl("home", homeKind, homeUrl, o.HomePartnerUrl, o.HomeClosedUrl, o.HomeClosedPartnerUrl, o.HomePlayUrl, o.HomePlayPartnerUrl);
            RequireSecureSeatUrl("away", awayKind, awayUrl, o.AwayPartnerUrl, o.AwayClosedUrl, o.AwayClosedPartnerUrl, o.AwayPlayUrl, o.AwayPlayPartnerUrl);

            static void RequireSecureSeatUrl(string side, string kind, params string?[] urls)
            {
                if (!IsSeatApiKind(kind)) return;
                foreach (var u in urls)
                {
                    if (string.IsNullOrWhiteSpace(u)) continue;
                    try { SeatRobotTransport.RequireSecureTransport(u, $"--{side}"); }
                    catch (ArgumentException ex) { CliArgs.Fail(ex.Message.Split(" (Parameter")[0]); }
                }
            }

            // The Seat Robot API's optional bearer token (the Seat Robot API, "Authentication"). Taken from an
            // environment variable rather than the command line, which lands in process listings, run-match logs
            // and the match package.
            static string? ReadToken(string side, string? envName, string kind)
            {
                if (envName == null) return null;
                if (!IsSeatApiKind(kind))
                    CliArgs.Fail($"--{side}-token-env is the Seat Robot API's bearer token, so it needs --{side}-kind lia, ben, bboben, bridgebaron, robo or seatapi.");
                string? token = Environment.GetEnvironmentVariable(envName);
                if (string.IsNullOrWhiteSpace(token))
                    CliArgs.Fail($"--{side}-token-env: the environment variable {envName} is not set or is empty.");
                return token!.Trim();
            }

            o.Home = new TeamSpec
            {
                Name = homeName ?? DefaultName(homeKind, homeSystem),
                Kind = Kind(homeKind),
                BaseUrl = homeUrl,
                PartnerBaseUrl = o.HomePartnerUrl,
                ClosedBaseUrl = o.HomeClosedUrl,
                ClosedPartnerBaseUrl = o.HomeClosedPartnerUrl,
                PlayBaseUrl = o.HomePlayUrl,
                PartnerPlayBaseUrl = o.HomePlayPartnerUrl,
                SystemName = homeSystem,
                EngineName = homeEngine,
                ExtraQueryParams = homeParams,
                SharedSystem = homeShared ?? DefaultSharedSystem(homeKind, homeSystem),
                SharedCarding = homeSharedCarding ?? DefaultSharedCarding(homeKind, homeSystem, homeShared),
                BearerToken = homeToken,
                WithholdAlerts = homeWithholdAlerts,
                OwnCarding = homeOwnCarding,
                ReadsOpponentsAsCarding = homeReadsCarding,
                ReadsOpponentsAsSystem = homeReadsSystem,
                ToldNothing = homeToldNothing,
                CardChosen = homeCardChosen,
            };
            o.Away = new TeamSpec
            {
                Name = awayName ?? DefaultName(awayKind, awaySystem),
                Kind = Kind(awayKind),
                BaseUrl = awayUrl,
                PartnerBaseUrl = o.AwayPartnerUrl,
                ClosedBaseUrl = o.AwayClosedUrl,
                ClosedPartnerBaseUrl = o.AwayClosedPartnerUrl,
                PlayBaseUrl = o.AwayPlayUrl,
                PartnerPlayBaseUrl = o.AwayPlayPartnerUrl,
                SystemName = awaySystem,
                EngineName = awayEngine,
                ExtraQueryParams = awayParams,
                SharedSystem = awayShared ?? DefaultSharedSystem(awayKind, awaySystem),
                SharedCarding = awaySharedCarding ?? DefaultSharedCarding(awayKind, awaySystem, awayShared),
                BearerToken = awayToken,
                WithholdAlerts = awayWithholdAlerts,
                OwnCarding = awayOwnCarding,
                ReadsOpponentsAsCarding = awayReadsCarding,
                ReadsOpponentsAsSystem = awayReadsSystem,
                ToldNothing = awayToldNothing,
                CardChosen = awayCardChosen,
            };

            return o;
        }

        /// <summary>
        /// A server flag's value: one URL for both seats of the pair, or <c>first,second</c> for one
        /// server per seat -- the first North or East, the second South or West.
        /// </summary>
        private static (string First, string? Second) SeatUrls(string flag, string value)
        {
            string[] parts = value.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length > 2 || parts.Any(string.IsNullOrEmpty))
                CliArgs.Fail($"{flag} takes one URL, or two separated by a comma (first,second: one server per seat, North/East then South/West) -- not \"{value}\".");
            return (parts[0], parts.Length == 2 ? parts[1] : null);
        }

        /// <summary>The --*-kind values that are a Seat Robot API server (a URL, a token, a --*-play server).</summary>
        private static bool IsSeatApiKind(string kind) => kind is "lia" or "ben" or "bboben" or "bridgebaron" or "robo" or "seatapi";

        private static SeatRobotKind Kind(string k) => k switch
        {
            "lia" => SeatRobotKind.Lia,
            "ben" => SeatRobotKind.Ben,
            "bboben" => SeatRobotKind.BboBen,
            "bridgebaron" => SeatRobotKind.BridgeBaron,
            "robo" => SeatRobotKind.RoboBridge,
            "seatapi" => SeatRobotKind.SeatApi,
            _ => SeatRobotKind.BrillService,
        };

        private static string DefaultName(string kind, string system) => kind switch
        {
            "lia" => "Lia",
            "ben" => "BEN",
            "bboben" => "BBO Ben",
            "bridgebaron" => "Bridge Baron",
            "robo" => "RoboBridge",
            _ => system,
        };

        /// <summary>
        /// Refuses a Table Manager team that cannot be seated, before any engine is started: a bad
        /// path otherwise surfaces as a VOID board one, and a missing system as every one of the
        /// engine's calls read through the wrong agreements.
        /// </summary>
                private static void PrintUsage()
        {
            Console.WriteLine(Abra.Shared.AbraInfo.Title);
            Console.WriteLine(@"Abra.SeatMatch -- a headless duplicate match between two bridge engines.

Every seat is reached over HTTP (the Seat Robot API), so nothing is played in this process. A robot
that speaks the Table Manager protocol is served by Abra.TmSeatApi. The table rules and the validation of every answer are the Robot
Table's own RobotTableSession, so a board played here is the board that page plays.

  Abra.SeatMatch [options]

Boards
  --boards N          how many boards to play (default 8)
  --first N           first GENERATED deal; the same N always gives the same deals. Default: a
                      random one, which is printed, so the same boards can be played again. With
                      --resume: the deals of the match that is carried on
  --pbn <file>        take the boards from a PBN file instead of the generator
  --start N           1-based first board of that file (default 1)

Teams -- HOME sits North/South in the Open room and East/West in the Closed one, so the same
deal is held by each side in turn. Every --home-* flag below has an identical --away-* twin.
  --home     <url>    base URL for HOME's seats      (default http://127.0.0.1:5200)
  --away     <url>    base URL for AWAY's seats      (default http://127.0.0.1:8090)
                      Give TWO, first,second, for ONE PROCESS PER SEAT: the first serves North or
                      East, the second South or West, so the partners share nothing but the table
                      (a tournament's rule). --home-closed and
                      --home-play must then name two as well; a Closed room with no URLs of its own
                      reuses the same two. Works for every URL kind, brill included
  --home-kind <k>     brill | lia | ben | bboben | bridgebaron | robo | seatapi   (--home defaults to
                      brill, --away to lia). seatapi is any other Seat Robot API server (QPlus,
                      WBridge5 and GIB behind Abra.TmSeatApi, Pidgin, the authors' own servers): no
                      default URL or system, so --home and --home-system are required. ben is BEN's gameapi (Seat Robot API, default
                      http://127.0.0.1:8085, system BEN); bboben is BBO's hosted BEN (the same
                      API, default http://ml01.bridgebase.com:8090, system GIB, plain HTTP
                      allowed for that host); bridgebaron is BBO's hosted Bridge Baron (the same
                      API and host, default http://ml01.bridgebase.com:8091, system GIB); robo is
                      RoboBridge's client (the same API, default
                      http://127.0.0.1:5000, system RoboBridge)
  --home-name <s>     name on the scoresheet         (default the system name, or Lia)
  --home-system <s>   bidding system                 (default Lia for a lia team, else Brill)
  --home-engine <s>   play engine for a Brill service seat: brill | ace | pimc | cardbot (default brill)
  --home-param k=v    an extra query parameter this engine takes (repeatable), e.g. samples=20.
                      {our} / {their} in it become the asking seat's pair and the other, as ns /
                      ew -- for names that are absolute by pair and must follow the team between
                      the rooms: Lia's system_{our}=ADVANCED_TWO_OVER_ONE system_{their}=GIB/BRILL
  --home-shared-system <name>, --home-shared-carding <name>
                      what this team plays in the Seat Robot API's shared names: the BBA card
                      names (GIB-BBO, Robo-Sayc, Brill, ...; old names such as 21GF-GIB are
                      aliases; the Seat Robot API, section 3). A Seat Robot API team gets
                      its own as ourSystem/ourCarding and the other team's as theirSystem/theirCarding,
                      each only where its GET / advertises the name or an alias of it, in the
                      server's spelling. Default Brill for a
                      Brill team playing Brill, else none; the carding defaults to the system's name
  --home-own-carding <name>    what its server is told as ourCarding, when not the shared name
  --home-reads-carding <name>  what its server is told as theirCarding, when not the opponents' shared name
  --home-reads-system <name>   what its server is told as theirSystem, when not the opponents' shared name
  --home-told-nothing          its server is not told what the opponents play
  --home-card-chosen  the --home-shared-system card was chosen for this match: play it even when the
                      server's GET / answer prefers another card of its own
  --home-engine-config <file>
                      play the Brill service seat's cards with these engine settings: an
                      engine-config.json, a report zip that holds one, or a bare play-engine config.
                      Sent whole (config=), checked against the service before board 1, and its
                      engine type becomes --home-engine. 
  --home-engine-pair ns|ew
                      which pair of an engine-config.json (default ns for home, ew for away)
  --home-token-env <VAR>
  --away-token-env <VAR>
                      for a lia / ben / robo team: send the robot's bearer token, read from
                      environment variable VAR, as an Authorization: Bearer header on every
                      request (the Seat Robot API's optional authentication). A URL that is not on
                      this machine or the local network must be https://, token or not
  --home-withhold-alerts
  --away-withhold-alerts
                      send that team's robots no opponents' ALERTS (TMJob's 'don't send
                      alerts'), for an engine that stops for a human on one. The explanations
                      still go, and the PBN still records every alert.
                      A server whose GET / says manualAlerts: true is treated so without this
  --home-closed <url> serve HOME's CLOSED-room seats from a SECOND process (two URLs, first,second,
                      with per-seat --home), so the two rooms do
  --away-closed <url> not queue on one engine. Without these, --parallel-rooms only makes the
                      rooms take turns inside the same server: measured, a 25% saving instead of
                      50%. Two rooms want two PROCESSES, not two connections. Split the SLOWER
                      engine first -- splitting the fast one relieves nothing
Running
  --entrant-seat S    a FIELD TABLE instead of a match: AWAY sits in that one seat and HOME in
                      the other three, one room, NS score per board -- the table a daily event
                      seats an engine entrant at. HOME's seats are sent what the browser's seat
                      loop sends: the entrant is read through HOME's system and not as external
  --field-scoring     with --entrant-seat and --pbn: the board file is a FIELD -- many tables'
                      results of the same boards, the entrant named in the --entrant-seat tag --
                      and the table is scored against it, cross-IMP or matchpoints as its
                      [Scoring] says, on the live page, in the PBN and in a FIELD line at the end.
                      A file with [PlayMode] declare_only or defend_only is refused
  --single-room       play the Open room only. Halves the time, but the result is a score
                      total, not IMPs -- there is nothing to compare it against
  --parallel-rooms    play both rooms at once. The biggest speed dial here, but it doubles the
                      concurrent load on both servers, and Lia answers one request at a time
  --independent-rooms  --parallel-rooms without the lockstep: each room goes on to its next
                      board when it finishes one instead of waiting for the slower room, so the
                      live view's two tables may show different boards. Boards are still scored
                      and written in order once both rooms have played them. Not with the void
                      replay prompt (that keeps the rooms in step; --no-replay-prompt)
  --watch PORT       serve a live view of the match at http://localhost:PORT/ -- both tables,
                      every call and card, and the running scoresheet. Made for following a
                      match in a browser or streaming it (an OBS Browser Source at 1920x1080).
                      Page options: ?hide=1 (hidden hands), ?bg=transparent.
  --carry-over H:A    IMPs each team brings into the match, home first (e.g. 12.5:0). Counted in
                      the running score, the result and the live viewer; noted in the PBN
  --publish URL       post the live view to a stream host (Abra.LiveHost), e.g.
                      http://localhost:8099/ -- the public page, which outlives the match and
                      shows the result, an interrupted match or an idle page between matches. Needs
                      no --watch.
  --bridgerez URL     send each room to BridgeRez as soon as it is played, e.g.
                      https://bridgerez.com/api/push/robots-wbridge5-lia -- and the whole match
                      again with final=1 when it ends. The token comes from BRIDGEREZ_TOKEN.
                      Every request and answer: <out>.bridgerez.log.
  --bridgerez-token-env NAME  the environment variable holding the token (default BRIDGEREZ_TOKEN)
  --bridgerez-reset   start the BridgeRez event over on the first request (reset=1)
  --bridgerez-no-final  do not mark the event finished (final=1) when the match ends: the
                      event is a whole tournament (Match Control)
  --bridgerez-home-name TEXT, --bridgerez-away-name TEXT  the teams' names in what is sent to
                      BridgeRez (a tournament's team names); the PBN file keeps the match's own
  --tournament TEXT   write the tag [Tournament] on every record
  --round TEXT        write the PBN [Round] tag on every record (a tournament's round)
  --stage TEXT        write the PBN [Stage] tag on every record (round_robin, semifinal, ...)
  --replay FILE       show a match that has been played, from a PBN or a BBO Vugraph (LIN) file, instead of
                      playing one: with --publish or --watch, --out, --watch-pace, --independent-rooms.
                      Times in the file are kept; calls and cards without one follow the pace
  --watch-title TEXT  with --watch or --publish: a line over the match on the page, e.g.
                      'Robot Round Robin - Match 3 of 10'
  --watch-link URL    with --watch or --publish: a page about the match's event, linked from the
                      live page (a button on the result card, a line in the footer) -- Match Control
                      sets it to a teams tournament's standings / knockout on the site
  --watch-link-text TEXT  the link's text (default 'Event standings')
  --watch-board-from N  with --watch or --publish: number the boards on the page N, N+1, ...
                      (e.g. 1 for generated boards 90100585..). Display only: the PBN keeps the
                      real numbers, and the dealer and vulnerability stay the real board's
  --watch-pace MS     with --watch or --publish: at least MS milliseconds between two decisions in a room,
                      and ten times that after each board, so fast engines can be followed.
                      Wall clock only -- never charged to a seat's time. Default 0
  --on-air-file PATH  with --publish: post to the live page (and pace) only while PATH exists, so
                      a playing match can be put on the stream and taken off (Match Control)
  --pace-file PATH    with --watch or --publish: a file holding the pace in ms, re-read while the
                      match plays (at most once a second), so the pace can be changed live. It
                      overrides --watch-pace once written; a missing or bad file changes nothing
  --timeout N         per-request timeout in minutes (default 5)
  --time-per-board S  each side's thinking time per board in seconds (default 120: 32 min per
                      16 boards), sent to the robots as the Seat Robot API's time control and
                      reported at the end; NOT enforced. A field table (--entrant-seat) gives the
                      entrant half. 0 = no time control
  --stop-on-error     abandon the match on the first board that fails. By default a failed
                      board is VOID -- named, excluded from the result, and the run carries on,
                      because an engine that crashes on one position should cost one board
                      rather than the other seven. Any void board makes the exit code 1
  --pause-file PATH   pause BETWEEN boards while that file exists; delete it to resume. The
                      trigger that works headlessly -- a redirected run, a scheduled run, a run
                      on a box you reach over a share. The current board always finishes first
  --no-pause-key      do not watch the keyboard for P. The key is offered only on an interactive
                      console anyway; this turns it off when something else wants stdin
  --no-replay-prompt  do not offer a replay when a board fails. On an interactive console a
                      failed board stops the match with R (replay it) / S (leave it void) / A
                      (leave it void, and every later one, without asking) -- so a service that
                      was being deployed voids one board, not a dozen. A run with nobody at the
                      keyboard (redirected, or --no-pause-key) is never asked and voids as before
  --pause-on-failure  a failed board (a server down, a request with no answer) is not voided:
                      the match pauses at once -- it writes the --pause-file (required) with the
                      reason and prints 'PAUSED (technical problem) on board N: ...' -- and plays
                      that board again once the file is deleted. What Match Control passes
  --resume <pbn>      carry on an interrupted match: read that match's PBN, keep every board it
                      played to the end (both rooms), and play the rest -- the boards it never
                      reached and any it voided. Give the SAME board list and teams; a different
                      pair of teams, or a board number with another deal, is refused. Writes a
                      new PBN holding the whole match (--out must differ) and reports one result.
                      Not with --results-json
  --write-boards <file>  with --first/--boards: write the generated deals as a PBN (no auction,
                      no play; board 1 = deal N, numbered as a played match) and stop -- plays
                      nothing. Abra.MatchControl publishes a tournament round's deals with it
  --past-state <pbn>  with --out <json> [--watch-title T] [--match-id ID]: write the final state the
                      live page would have been sent for this finished match PBN (every complete
                      board as a scoresheet row, numbered 1, 2, ...) and stop -- plays nothing.
                      Abra.LiveHost files it as a past match (POST /publish-past)
  --archive          also POST each finished board to the service's /pbn/finalize
  --service-logs <dir> where each board's Brill.Service decision logs are copied (default: a
                      <out>_logs folder beside the PBN). Fetched through the admin /logs route,
                      with BRILL_ADMIN_TOKEN or the deploy's .env as the token
  --no-service-logs   do not copy the service's logs
  --no-package        do not write <out>_console.log / <out>_match.txt, nor zip the PBN, those
                      two, the service logs and any Table Manager engine's INI into <out>.zip --
                      the one file to send when someone else plays a match for you
  --report-dir <dir>  also file <out>.zip in <dir> as a report
                      BrillTM_<home>_versus_<away>_<label>_<start>_
                      <saved>.zip with the PBN as match.pbn, what ProcessRobotReports.py files.
                      Only a match played to its end is filed
  --report-label <s>  the <label> in that name (default seatmatch)
  --report-live       print a line LIVE <home> - <away> over <played> of <total> boards, <n> void after
                      every board (two-room matches), for Match Control's running score.
  --no-audit          do not audit the match when it ends. By default a match played to the end
                      is run through Brill.Auditor once per team (--team <name>), each side's
                      bidding and play findings written beside the PBN as
                      <out>_<team>_Bidding_Audited.pbn/.txt and <out>_<team>_Play_Audited...
                      and added to the zip. A field table (--entrant-seat) gets one audit of
                      every seat. Found beside this program (cli\Brill.Auditor\) or in the
                      repo's build output; a missing Auditor is reported, never a failure
  --auditor <exe>     the Brill.Auditor.exe to run instead of the one found
  --no-explanations   leave the announced meanings out of the PBN
  --out <file>        PBN output (default seatmatch_<stamp>.pbn)
  --results-json <f>  also write each played board (Open room) as JSON in the shape a daily event
                      stores it -- contract, declarer, tricks, NS score, calls with explanations,
                      cards in play order -- for publishing a field table's boards
  -v, --verbose       one line per decision, with its engine time. Default is one line per
                      BOARD as it finishes, carrying position and an ETA; use -v to watch a
                      board that is still in progress

Output
  A scoresheet per board (both rooms, the IMPs and the running total), then the result, any
  VOID boards in full, the wall clock, and per-engine thinking time split into bidding and
  cardplay. Plus a PBN of every board with the auction, the play and the announced meanings.

Exit codes
  0  the match was played           1  a board was VOID, or the run failed
  2  the command line was wrong (an unknown flag is refused, never reinterpreted)

Examples
  Abra.SeatMatch --boards 8                         both engines on this machine
  Abra.SeatMatch --boards 8 --home http://192.168.1.20:5200 --away http://192.168.1.20:8090
  Abra.SeatMatch --boards 4 --parallel-rooms -v     watch every decision and its engine time
  Abra.SeatMatch --boards 2 --first 7               replay two known boards after a rule change
  Abra.SeatMatch --boards 1572 --resume seatmatch_20260918-1004.pbn --out seatmatch_resumed.pbn
                                                     carry on a match that was stopped (same args)
  Abra.SeatMatch --pbn Boards/TrainingDeals.pbn --start 100000 --boards 32
  Abra.SeatMatch --boards 8 --away-kind robo         RoboBridge on its own 5000
  Abra.SeatMatch --boards 16 --parallel-rooms \     a second server per room (both must exist)
      --home http://192.168.1.20:5200 --home-closed http://192.168.1.21:5200 \
      --away http://192.168.1.20:8090 --away-closed http://127.0.0.1:8090

Run with no arguments for this help.");
        }

        /// <summary>
        /// Pauses the match BETWEEN boards, from either of two triggers:
        ///
        /// <list type="bullet">
        /// <item>a SENTINEL FILE (<c>--pause-file</c>): while it exists the match waits. This is
        /// the one that works everywhere -- a run under <c>nohup</c>, a scheduled run, a run whose
        /// output is redirected to a file, a run on a fleet box you reach over a share. Creating
        /// the file is the whole interface (<c>type nul &gt; tmp\seatmatch.pause</c>), and deleting
        /// it resumes.</item>
        /// <item>the <b>P</b> key, when the console is interactive. Convenience only: it cannot be
        /// offered when stdin is redirected, because <see cref="Console.ReadKey(bool)"/> throws
        /// there rather than blocking, which would spin a thread at full tilt.</item>
        /// </list>
        ///
        /// <para>Either trigger holds the match; it resumes when BOTH are clear, so a file left
        /// behind cannot be un-paused by a keystroke that looks like it worked.</para>
        ///
        /// <para>The pause is taken at a board boundary (see <see cref="MatchOptions.PauseGate"/>),
        /// so the current board always finishes first -- the wait is however long that board has
        /// left, which the message says. Ctrl+C still stops the run while paused: the delay is
        /// cancellable, and every board already played is written to the PBN.</para>
        /// </summary>
        private sealed class PauseController
        {
            private readonly string? _pauseFile;
            private readonly bool _keyWatched;
            private volatile bool _keyPaused;

            // A question in flight. The reader thread below is the ONLY thing reading the
            // keyboard -- a second ReadKey from the board loop would race it for every keystroke,
            // half the answers going to the pause toggle -- so a question is answered THROUGH it.
            // _accepted is written before _question, and read after it, so a key can never be
            // matched against the previous question's keys.
            private volatile ConsoleKey[] _accepted = Array.Empty<ConsoleKey>();
            private volatile TaskCompletionSource<ConsoleKey>? _question;

            public TimeSpan TotalPaused { get; private set; }
            public int PauseCount { get; private set; }

            /// <summary>True when a person can answer a question here (an interactive console, keys not switched off).</summary>
            public bool KeyboardWatched => _keyWatched;

            public PauseController(string? pauseFile, bool watchKeyboard)
            {
                _pauseFile = string.IsNullOrWhiteSpace(pauseFile) ? null : pauseFile;
                _keyWatched = watchKeyboard;

                if (!watchKeyboard) return;
                // IsBackground: a thread parked in ReadKey must never hold the process open at the
                // end of the match.
                var reader = new Thread(() =>
                {
                    try
                    {
                        while (true)
                        {
                            var key = Console.ReadKey(intercept: true).Key;
                            var question = _question;
                            if (question != null)
                            {
                                // While a question is open every other key -- P included -- is
                                // ignored: a pause toggled by a stray keystroke during the
                                // question would be found, un-noticed, on the next board.
                                if (Array.IndexOf(_accepted, key) >= 0) question.TrySetResult(key);
                            }
                            else if (key == ConsoleKey.P) _keyPaused = !_keyPaused;
                        }
                    }
                    catch { /* console closed or redirected under us -- stop watching, don't crash */ }
                })
                { IsBackground = true, Name = "seatmatch-pause-key" };
                reader.Start();
            }

            /// <summary>The line the header prints, or null when nothing can pause this run.</summary>
            public string? Usage =>
                _pauseFile == null
                    ? (_keyWatched ? "  Pause: press P (resumes on P)" : null)
                    : _keyWatched
                        ? $"  Pause: press P, or create {_pauseFile} (deleting it resumes)"
                        : $"  Pause: create {_pauseFile} (deleting it resumes)";

            public bool IsPaused => _keyPaused || (_pauseFile != null && File.Exists(_pauseFile));

            public async Task WaitAsync(CancellationToken cancellationToken)
            {
                if (!IsPaused) return;

                var sw = System.Diagnostics.Stopwatch.StartNew();
                PauseCount++;
                Console.WriteLine();
                Console.WriteLine(_pauseFile != null && File.Exists(_pauseFile)
                    ? $"  PAUSED -- delete {_pauseFile} to resume (Ctrl+C stops and keeps the boards played so far)."
                    : "  PAUSED -- press P to resume (Ctrl+C stops and keeps the boards played so far).");

                while (IsPaused)
                    await Task.Delay(500, cancellationToken).ConfigureAwait(false);

                sw.Stop();
                TotalPaused += sw.Elapsed;
                Console.WriteLine($"  Resumed after {Format(sw.Elapsed)}.");
                Console.WriteLine();
            }

            /// <summary>
            /// Waits for one of <paramref name="accepted"/> to be pressed. The wait is booked as
            /// paused time, like a pause: it is a person, not the engines, who is being waited for.
            /// Only valid while <see cref="KeyboardWatched"/>.
            /// </summary>
            public async Task<ConsoleKey> AskAsync(ConsoleKey[] accepted, CancellationToken cancellationToken)
            {
                var answer = new TaskCompletionSource<ConsoleKey>(TaskCreationOptions.RunContinuationsAsynchronously);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _accepted = accepted;
                _question = answer;
                try
                {
                    using (cancellationToken.Register(() => answer.TrySetCanceled(cancellationToken)))
                        return await answer.Task.ConfigureAwait(false);
                }
                finally
                {
                    _question = null;
                    sw.Stop();
                    PauseCount++;
                    TotalPaused += sw.Elapsed;
                }
            }

            public static string Format(TimeSpan t) =>
                t.TotalHours >= 1 ? $"{t:hh\\:mm\\:ss}" : $"{t:mm\\:ss}";
        }
    }
}
