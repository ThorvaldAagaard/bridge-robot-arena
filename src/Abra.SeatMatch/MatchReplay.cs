using System.Globalization;
using System.Text;
using Abra.Cli;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// Shows a match that has been played already (<c>--replay FILE</c>): the calls and cards come from a PBN or a BBO
    /// Vugraph file (<see cref="PlayedMatch"/>) and go to the same live page as a match between robots. No robot is asked.
    ///
    /// <para><b>Time.</b> A call or card the file has a time for comes after that time. The others follow the pace.</para>
    /// </summary>
    internal static class MatchReplay
    {
        internal sealed class Options
        {
            public string File = "", Out = "";
            public string? Publish, Title, MatchId, PauseFile, PaceFile, Link, LinkText, Resume;
            public int? Watch;
            public int Pace = 2000;
            public bool Independent;
            public (decimal Home, decimal Away)? Carry;
        }

        public static async Task<int> RunAsync(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
                switch (args[i])
                {
                    case "--replay": o.File = CliArgs.RequireValue(args, ref i); break;
                    case "--out": o.Out = CliArgs.RequireValue(args, ref i); break;
                    case "--publish": o.Publish = CliArgs.RequireValue(args, ref i); break;
                    case "--watch": o.Watch = CliArgs.RequireInt(args, ref i, 1, 65535); break;
                    case "--watch-title": o.Title = CliArgs.RequireValue(args, ref i); break;
                    case "--watch-pace": o.Pace = CliArgs.RequireInt(args, ref i, 0, 60000); break;
                    case "--pace-file": o.PaceFile = CliArgs.RequireValue(args, ref i); break;
                    case "--pause-file": o.PauseFile = CliArgs.RequireValue(args, ref i); break;
                    case "--match-id": o.MatchId = CliArgs.RequireValue(args, ref i); break;
                    case "--watch-link": o.Link = CliArgs.RequireValue(args, ref i); break;
                    case "--watch-link-text": o.LinkText = CliArgs.RequireValue(args, ref i); break;
                    case "--resume": o.Resume = CliArgs.RequireValue(args, ref i); break;
                    case "--carry-over": o.Carry = Program.ParseCarryOver(CliArgs.RequireValue(args, ref i)); break;
                    case "--independent-rooms": o.Independent = true; break;
                    default: CliArgs.Fail($"{args[i]} cannot be used with --replay: no robot plays."); break;
                }
            if (o.Publish == null && o.Watch == null) CliArgs.Fail("--replay needs --publish or --watch: somewhere to show the match.");
            if (o.Out.Length == 0) o.Out = Path.GetFileNameWithoutExtension(o.File) + "-shown.pbn";
            try
            {
                var match = PlayedMatch.Read(PlayedMatch.Decode(await File.ReadAllBytesAsync(o.File).ConfigureAwait(false)));
                var resume = o.Resume == null ? null : ResumedMatch.Load(o.Resume, null, match.Home, match.Away, duplicate: true);
                var carry = o.Carry ?? (match.CarryHome, match.CarryAway);
                using var watch = new MatchWatchServer(o.Watch, o.Publish, match.Home, match.Away, match.Boards.Count, duplicate: true, o.MatchId)
                {
                    PaceMs = o.Pace, PaceFile = o.PaceFile, Title = o.Title ?? match.Title, Link = o.Link, LinkText = o.LinkText,
                    CarryHome = carry.Item1, CarryAway = carry.Item2,
                    ClockFile = match.Timed ? Program.ClockFileFor(o.Out) : null,
                };
                watch.SetRecorded(match.Timed);
                if (resume != null)
                {
                    watch.CarriedOver(resume.Boards.Count, resume.HomeImps, resume.AwayImps, resume.Boards);
                    watch.CarryClocks(Program.ClockFileFor(o.Resume!));
                }
                Console.WriteLine($"{Abra.Shared.AbraInfo.Title}: showing {match.Home} v {match.Away}, {match.Boards.Count} boards, from {Path.GetFileName(o.File)}");
                Console.WriteLine(match.Timed ? "  The file has times: they are kept. What has none follows the pace." : "  The file has no times: the pace decides.");
                foreach (var why in match.LeftOut) Console.WriteLine($"  Left out: {why}");
                if (resume != null) Console.WriteLine($"  Carrying on: {resume.Boards.Count} boards were shown before.");
                Console.WriteLine();
                await ShowAsync(match, o, carry, resume, watch, () => o.PauseFile != null && File.Exists(o.PauseFile)).ConfigureAwait(false);
                watch.MatchFinished("Final", o.Out);
                return 0;
            }
            catch (Exception ex) when (ex is FormatException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
        }

        /// <summary>Shows every board at both tables, and writes the PBN after each.</summary>
        internal static async Task ShowAsync(PlayedMatch match, Options o, (decimal Home, decimal Away) carry, ResumedMatch? resume, MatchWatchServer watch, Func<bool> paused)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var boards = match.Boards.Where(b => resume?.IsCarried(b.Number) != true).ToList();
            var pbn = new StringBuilder(resume?.Records ?? "");
            int home = resume?.HomeImps ?? 0, away = resume?.AwayImps ?? 0, done = resume?.Boards.Count ?? 0, total = match.Boards.Count;
            var waiting = new Dictionary<int, RoomResult>();
            var gate = new object();
            int parked = 0;

            void Finish(int i, RoomResult a, RoomResult b)
            {
                var (open, closed) = a.Room == MatchRunner.OpenRoom ? (a, b) : (b, a);
                var board = BoardOf(boards[i]);
                var outcome = new BoardOutcome(board, open, closed);
                int imps = outcome.HomeImps ?? 0;
                if (imps > 0) home += imps; else away -= imps;
                done++;
                foreach (var room in new[] { open, closed }) AppendPbn(pbn, match, boards[i], room, imps);
                Write(o.Out, match, carry, pbn);
                Console.WriteLine($"  Board {board.Number}: {imps:+#;-#;0} IMPs");
                Console.WriteLine($"  LIVE {home} - {away} over {done} of {total} boards, 0 void");
                watch.BoardFinished(outcome);   // holds the result for viewers
            }

            // Between boards only. Tables at their own pace: the page says "paused" when both have stopped.
            async Task Pause(int tables)
            {
                if (!paused()) return;
                lock (gate) if (++parked == tables) { watch.SetPaused(true); Console.WriteLine("  PAUSED"); }
                while (paused()) await Task.Delay(250).ConfigureAwait(false);
                lock (gate) { parked--; watch.SetPaused(false); }
            }

            if (!o.Independent)
                for (int i = 0; i < boards.Count; i++)
                {
                    await Pause(1).ConfigureAwait(false);
                    int at = i;
                    var rooms = await Task.WhenAll(Task.Run(() => ShowRoom(MatchRunner.OpenRoom, boards[at], watch)),
                                                   Task.Run(() => ShowRoom(MatchRunner.ClosedRoom, boards[at], watch))).ConfigureAwait(false);
                    Finish(i, rooms[0], rooms[1]);
                }
            else
            {
                int tables = 2;
                await Task.WhenAll(new[] { MatchRunner.OpenRoom, MatchRunner.ClosedRoom }.Select(name => Task.Run(async () =>
                {
                    for (int i = 0; i < boards.Count; i++)
                    {
                        await Pause(Volatile.Read(ref tables)).ConfigureAwait(false);
                        var result = ShowRoom(name, boards[i], watch);
                        RoomResult? other;
                        lock (waiting) if (!waiting.Remove(i, out other)) waiting[i] = result;
                        if (other != null) Finish(i, result, other);
                    }
                    Interlocked.Decrement(ref tables);
                }))).ConfigureAwait(false);
            }

            decimal h = home + carry.Home, v = away + carry.Away;
            string verdict = h == v ? "tied" : FormattableString.Invariant($"{(h > v ? match.Home : match.Away)} by {Math.Abs(h - v):0.##}");
            Console.WriteLine();
            Console.WriteLine(FormattableString.Invariant($"  RESULT  {match.Home} {h:0.##} - {v:0.##} {match.Away}   ({verdict})   over {done} of {total} boards")
                + (carry == (0, 0) ? "" : FormattableString.Invariant($", carry-over {carry.Home:0.##}-{carry.Away:0.##} included")));
            Console.WriteLine($"  Wall clock  {clock.Elapsed:hh\\:mm\\:ss}");
        }

        private static MatchBoard BoardOf(PlayedBoard b) => new(b.Number, b.Dealer, b.Vulnerable, b.Deal.ToPbnDealString());

        /// <summary>One board at one table, call by call and card by card.</summary>
        internal static RoomResult ShowRoom(string name, PlayedBoard b, IMatchWatcher watch)
        {
            var room = name == MatchRunner.OpenRoom ? b.Open : b.Closed;
            var board = BoardOf(b);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            watch.RoomStarting(name, board, room.Names);
            var decisions = new List<RobotDecision>();
            var auction = new PbnAuction(b.Dealer);

            void Show(string phase, PbnPlayer seat, PbnPlayer decider, string value, string? explanation, double? seconds, PbnCard? card)
            {
                if (seconds is double s) Thread.Sleep(TimeSpan.FromSeconds(s));
                var d = new RobotDecision(decisions.Count, phase, seat, decider, room.Names.GetValueOrDefault(decider, ""), "", value, explanation,
                    TimeSpan.FromSeconds(seconds ?? 0), Array.Empty<string>(), card) { Untimed = seconds == null };
                decisions.Add(d);
                watch.Decision(new MatchDecision(name, d));
            }

            var caller = b.Dealer;
            foreach (var call in room.Calls)
            {
                auction.AddBid(call.Call);
                auction.Bids[^1].Explanation = call.Explanation;
                Show(RobotDecisionPhase.Bid, caller, caller, call.Call, call.Explanation, call.Seconds, null);
                caller = caller.GetNextPlayer();
            }

            var tricks = new List<RobotTrick>();
            int won = 0;
            for (int i = 0; i < room.Cards.Count; i += 4)
            {
                var trick = room.Cards.Skip(i).Take(4).ToList();
                var declarer = room.Contract!.Declarer;
                foreach (var c in trick)
                    Show(RobotDecisionPhase.Play, c.Seat, c.Seat == declarer.GetPartner() ? declarer : c.Seat, c.Card.ToPbnString(), null, c.Seconds, c.Card);
                bool whole = trick.Count == 4;
                var winner = whole ? PlayedMatch.Winner(trick, room.Contract.Suit) : PbnPlayer.Unknown;
                bool declarers = whole && winner.IsNorthSouth() == declarer.IsNorthSouth();
                if (declarers) won++;
                var t = new RobotTrick(tricks.Count + 1, trick[0].Seat, trick.Select(c => c.Seat).ToList(), trick.Select(c => c.Card).ToList(), winner, declarers, won);
                tricks.Add(t);
                if (whole) watch.Trick(name, t);
            }

            var game = board.NewGame();
            var result = new RoomResult(name, game, new RobotTableResult
            {
                Game = game, Auction = auction, Calls = room.Calls.Select(c => c.Call).ToList(), Contract = room.Contract, Tricks = room.Tricks,
                Score = Math.Abs(room.NsScore), NsScore = room.NsScore, PlayedTricks = tricks, Decisions = decisions,
            }, clock.Elapsed);
            watch.RoomFinished(result);
            return result;
        }

        private static void AppendPbn(StringBuilder sb, PlayedMatch match, PlayedBoard b, RoomResult result, int homeImps)
        {
            var room = result.Room == MatchRunner.OpenRoom ? b.Open : b.Closed;
            sb.Append("[Event \"").Append(match.Title ?? $"{match.Home} v {match.Away}").AppendLine("\"]");
            sb.AppendLine("[Site \"\"]").AppendLine("[Date \"????.??.??\"]");
            sb.Append("[Board \"").Append(b.Number).AppendLine("\"]");
            sb.Append("[Room \"").Append(result.Room).AppendLine("\"]");
            sb.Append("[HomeTeam \"").Append(match.Home).AppendLine("\"]");
            sb.Append("[VisitTeam \"").Append(match.Away).AppendLine("\"]");
            foreach (var (tag, seat) in new[] { ("North", PbnPlayer.N), ("East", PbnPlayer.E), ("South", PbnPlayer.S), ("West", PbnPlayer.W) })
                sb.Append('[').Append(tag).Append(" \"").Append(room.Names.GetValueOrDefault(seat, "")).AppendLine("\"]");
            sb.Append("[Dealer \"").Append(b.Dealer).AppendLine("\"]");
            sb.Append("[Vulnerable \"").Append(b.Vulnerable.ToPbnString()).AppendLine("\"]");
            sb.Append("[Deal \"").Append(b.Deal.ToPbnDealString()).AppendLine("\"]");
            Program.AppendResultAndPlay(sb, result, homeImps, includeNotes: true);
        }

        private static void Write(string path, PlayedMatch match, (decimal Home, decimal Away) carry, StringBuilder pbn)
        {
            var header = new StringBuilder().AppendLine("% PBN 2.1").AppendLine("% EXPORT")
                .AppendLine($"% A match played elsewhere, shown with {Abra.Shared.AbraInfo.Title}.");
            if (carry != (0, 0))
                header.AppendLine("%").AppendLine(FormattableString.Invariant($"% Carry-over {carry.Home:0.##}-{carry.Away:0.##} IMPs (home-away), not in any board's score; the match result includes it."));
            File.WriteAllText(path + ".partial", header.ToString() + pbn, new UTF8Encoding(false));
            File.Move(path + ".partial", path, overwrite: true);
        }
    }
}
