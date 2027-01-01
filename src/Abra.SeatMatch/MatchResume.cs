using System.Text;
using System.Text.RegularExpressions;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// One board carried over from an interrupted match: both rooms were played to the end, so
    /// what is left to know about it is its score. Nothing else is needed -- the record itself
    /// travels as text (<see cref="ResumedMatch.Records"/>), untouched.
    /// </summary>
    internal sealed record CarriedBoard(string Number, int OpenNs, int? ClosedNs)
    {
        /// <summary>What each room played, from its record's tags -- for the live page's scoresheet.</summary>
        public CarriedRoom? Open { get; init; }
        public CarriedRoom? Closed { get; init; }

        /// <summary>
        /// IMPs to HOME, exactly as <see cref="BoardOutcome.HomeImps"/> derives them for a board
        /// played in this run -- Home sits North/South in the Open room, East/West in the Closed
        /// one. Null in a single-room match, where there is nothing to compare against.
        /// </summary>
        public int? HomeImps => ClosedNs is int closed ? Scoring.DifferenceToImps(OpenNs - closed) : null;
    }

    /// <summary>
    /// One room of a carried board as its PBN record states it: <c>[Contract]</c> ("4SX", "Pass"),
    /// <c>[Declarer]</c> and <c>[Result]</c> (tricks). Null fields where the record has no such tag.
    /// </summary>
    internal sealed record CarriedRoom(string? Contract, string? Declarer, int? Tricks, int NsScore)
    {
        /// <summary>The BBO handviewer link, from the room's whole PBN record, so a carried row of the live
        /// scoresheet opens the board like a row played in this run. Null when the record cannot be read.</summary>
        public string? Handviewer { get; init; }
    }

    /// <summary>
    /// The boards a previous run of the SAME match already played, read back from its PBN so an
    /// interrupted match can carry on instead of starting again (<c>--resume</c>).
    ///
    /// <para>The PBN is the only thing an interrupted run is guaranteed to leave -- Ctrl+C, a crash
    /// and a finished-with-voids run all write it -- so it is the whole of the state. A board counts
    /// as played when EVERY room of it is in the file with a score, which is the same rule that
    /// voids a board in the first place ("the two rooms are one comparison"): the lone Open room a
    /// void board leaves behind is evidence, not a result, and is dropped so the board is played
    /// again from the start.</para>
    ///
    /// <para>The carried records are copied VERBATIM into the new PBN rather than re-rendered.
    /// They cannot be re-rendered -- the auction, the play and the announced meanings live in a
    /// <c>RobotTableResult</c> that no longer exists -- and copying them is also what guarantees
    /// the resumed file says exactly what the original said.</para>
    ///
    /// <para>Everything that would make the joined result mean something other than the match it
    /// claims to be is refused, not guessed at: another pair of teams, or a board whose deal is not
    /// the deal this run would play under that number. Half an old match and half a new one under
    /// one scoresheet is the failure this exists to prevent.</para>
    /// </summary>
    internal sealed class ResumedMatch
    {
        private readonly HashSet<string> _numbers;

        private ResumedMatch(
            string path, IReadOnlyList<CarriedBoard> boards, string records,
            int incompleteBoards, int outsideThisRun)
        {
            Path = path;
            Boards = boards;
            Records = records;
            IncompleteBoards = incompleteBoards;
            OutsideThisRun = outsideThisRun;
            _numbers = boards.Select(b => b.Number).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>The PBN the state was read from.</summary>
        public string Path { get; }

        /// <summary>The boards played to the end, in file order.</summary>
        public IReadOnlyList<CarriedBoard> Boards { get; }

        /// <summary>The carried records exactly as they stand in <see cref="Path"/>, ready to be the start of the new PBN.</summary>
        public string Records { get; }

        /// <summary>Boards of this run that the file has a room of but not all of -- played again.</summary>
        public int IncompleteBoards { get; }

        /// <summary>Complete boards in the file that this run's board list does not include -- not carried.</summary>
        public int OutsideThisRun { get; }

        public bool IsCarried(string boardNumber) => _numbers.Contains(boardNumber);

        /// <summary>Home's net IMPs over the carried boards (the running total this run starts from).</summary>
        public int HomeNet => Boards.Sum(b => b.HomeImps ?? 0);

        public int HomeImps => Boards.Sum(b => Math.Max(b.HomeImps ?? 0, 0));
        public int AwayImps => Boards.Sum(b => Math.Max(-(b.HomeImps ?? 0), 0));

        /// <summary>
        /// Reads <paramref name="path"/> against the boards THIS run would play. Throws
        /// <see cref="InvalidOperationException"/> with a message written to be read when the file
        /// is not the earlier half of this match. <paramref name="boards"/> null: every complete board in the
        /// file, with no deal check (<c>--past-state</c>, which reads a finished match rather than resuming one).
        /// </summary>
        public static ResumedMatch Load(
            string path, IReadOnlyList<MatchBoard>? boards, string homeName, string awayName, bool duplicate)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"--resume: PBN file not found: {path}");

            // A record starts at its [Event] tag. Anything before the first one is the file's
            // "% PBN 2.1" header, which the new file writes afresh.
            var records = Regex.Split(File.ReadAllText(path), @"(?m)^(?=\[Event )")
                               .Where(r => r.StartsWith("[Event ", StringComparison.Ordinal))
                               .ToList();
            if (records.Count == 0)
                throw new InvalidOperationException($"--resume: {path} holds no boards.");

            var byBoard = new Dictionary<string, BoardRecords>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var record in records)
            {
                string? board = Tag(record, "Board");
                string? room = Tag(record, "Room");
                if ((boards != null && Tag(record, "Event") != "Abra.SeatMatch") || board == null || room == null)
                    throw new InvalidOperationException(
                        $"--resume: {path} was not written by Abra.SeatMatch (a record without its [Event], [Board] or [Room] tag). "
                        + "Only a SeatMatch PBN carries the rooms a resume needs.");

                string? home = Tag(record, "HomeTeam"), away = Tag(record, "VisitTeam");
                if (home != homeName || away != awayName)
                    throw new InvalidOperationException(
                        $"--resume: board {board} in {path} was played by {home ?? "(unnamed)"} vs {away ?? "(unnamed)"}, "
                        + $"and this run is {homeName} vs {awayName}. Resuming would join two different matches under one result.");

                if (!byBoard.TryGetValue(board, out var entry))
                {
                    byBoard[board] = entry = new BoardRecords();
                    order.Add(board);
                }
                entry.Add(room, record, board, path);
            }

            var carried = new List<CarriedBoard>();
            var text = new StringBuilder();
            var thisRun = boards?.ToDictionary(b => b.Number, StringComparer.Ordinal);
            // A file from before generated boards were numbered 1, 2, ... in the match: its [Board] tags are deal
            // numbers, and its dealers and vulnerabilities are the deal numbers' own. Refused rather than replayed
            // from the start under the new numbers -- that would be another match under the same name.
            var dealNumbers = boards?.Where(b => b.DealNumber != null)
                .Select(b => b.DealNumber!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
            if (thisRun != null && dealNumbers is { Count: > 0 }
                && order.FirstOrDefault(n => !thisRun.ContainsKey(n) && dealNumbers.Contains(n)) is string old)
                throw new InvalidOperationException(
                    $"--resume: {path} numbers its boards by deal (board {old}), as SeatMatch did before boards were numbered "
                    + "1, 2, ... in the match with that number's dealer and vulnerability. Continue it with the build that started it.");
            int incomplete = 0, outside = 0;

            foreach (var number in order)
            {
                var entry = byBoard[number];
                bool complete = entry.Open?.Score != null && (!duplicate || entry.Closed?.Score != null);

                MatchBoard? board = null;
                if (thisRun != null && !thisRun.TryGetValue(number, out board))
                {
                    if (complete) outside++;
                    continue;
                }
                if (!complete)
                {
                    incomplete++;
                    continue;
                }

                foreach (var room in new[] { entry.Open!, entry.Closed })
                {
                    if (room == null || board == null) continue;
                    if (room.Deal != board.DealString)
                        throw new InvalidOperationException(
                            $"--resume: board {number} in {path} has the deal {room.Deal}, but this run would play {board.DealString} under that number. "
                            + "The board list (--boards / --first / --pbn / --start) is not the one the earlier run used.");
                }

                carried.Add(new CarriedBoard(number, entry.Open!.Score!.Value, duplicate ? entry.Closed!.Score!.Value : null)
                {
                    Open = RoomOf(entry.Open),
                    Closed = duplicate ? RoomOf(entry.Closed!) : null,
                });
                foreach (var room in new[] { entry.Open!, entry.Closed })
                    if (room != null)
                        text.Append(room.Text.TrimEnd()).AppendLine().AppendLine();
            }

            return new ResumedMatch(path, carried, text.ToString(), incomplete, outside);
        }

        /// <summary>
        /// The teams a SeatMatch PBN was played by (its first record's [HomeTeam]/[VisitTeam]) and whether
        /// it has a Closed room. Null when the file holds no such record.
        /// </summary>
        public static (string Home, string Away, bool Duplicate)? ReadTeams(string path)
        {
            string text = File.ReadAllText(path);
            var first = Regex.Split(text, @"(?m)^(?=\[Event )").FirstOrDefault(r => r.StartsWith("[Event ", StringComparison.Ordinal));
            if (first == null || Tag(first, "HomeTeam") is not string home || Tag(first, "VisitTeam") is not string away) return null;
            bool duplicate = Regex.IsMatch(text, $@"(?m)^\[Room ""{MatchRunner.ClosedRoom}""\]");
            return (home, away, duplicate);
        }

        /// <summary>
        /// The card, the build and the card it reads its opponents with that the PBN's header gives <paramref name="side"/>
        /// ("Home" or "Away"): the <c>Plays:</c>, <c>Build:</c> and <c>Reads:</c> lines of its block (Program.TeamBlock), without the parameter the card was
        /// sent as. Null for what the header does not say (a match from before the block, a Table Manager team's build).
        /// </summary>
        public static (string? Card, string? Build, string? Reads) ReadCard(string path, string side)
        {
            bool inBlock = false;
            string? card = null, build = null, reads = null;
            foreach (string line in File.ReadLines(path))
            {
                if (line.StartsWith("[Event ", StringComparison.Ordinal)) break;
                if (Regex.Match(line, @"^% (Home|Away) team: ") is { Success: true } team) inBlock = team.Groups[1].Value == side;
                else if (inBlock && Regex.Match(line, @"^%\s+(Plays|Build):\s+(.*?)(?: \(sent as .*\))?\s*$") is { Success: true } m)
                {
                    if (m.Groups[1].Value == "Plays") card ??= SeatApi.SeatApiCardNames.CardOrSelf(m.Groups[2].Value);
                    else if (m.Groups[2].Value != "not reported") build ??= m.Groups[2].Value;
                }
                // "Lia as LIA-21GF -- the card they play": a card's name has no spaces, a robot's may have.
                else if (inBlock && Regex.Match(line, @"^%\s+Reads:\s+.*? as (\S+)(?: \(sent as .*?\))?(?: -- .*)?\s*$") is { Success: true } r)
                    reads ??= r.Groups[1].Value;
            }
            return (card, build, reads);
        }

        private static CarriedRoom RoomOf(RoomRecord room)
        {
            string? result = Tag(room.Text, "Result");
            return new CarriedRoom(Tag(room.Text, "Contract"), Tag(room.Text, "Declarer"),
                int.TryParse(result, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int tricks) ? tricks : null,
                room.Score ?? 0) { Handviewer = HandviewerOf(room.Text) };
        }

        /// <summary>The handviewer link of one PBN record (deal, players, auction with its notes, play).</summary>
        private static string? HandviewerOf(string record)
        {
            try
            {
                var game = new Abra.Pbn.SimplePbnParser().ParseBoardsFromFileContents(record).FirstOrDefault();
                return HandViewerLink.Build(game);
            }
            catch (Exception)
            {
                // A link is a convenience: a record the parser cannot read still carries its result.
                return null;
            }
        }

        private static string? Tag(string record, string name)
        {
            var m = Regex.Match(record, $@"(?m)^\[{name} ""([^""]*)""\]");
            return m.Success ? m.Groups[1].Value : null;
        }

        private sealed class RoomRecord
        {
            public required string Text { get; init; }
            public required string? Deal { get; init; }
            public required int? Score { get; init; }
        }

        private sealed class BoardRecords
        {
            public RoomRecord? Open { get; private set; }
            public RoomRecord? Closed { get; private set; }

            public void Add(string room, string record, string board, string path)
            {
                var m = Regex.Match(record, @"(?m)^\[Score ""NS (-?\d+)""\]");
                var parsed = new RoomRecord
                {
                    Text = record,
                    Deal = Tag(record, "Deal"),
                    Score = m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null,
                };

                // The same room twice would mean the file is not one run's output; choosing one
                // of the two would be a guess about which was played last.
                if (room == MatchRunner.OpenRoom && Open == null) Open = parsed;
                else if (room == MatchRunner.ClosedRoom && Closed == null) Closed = parsed;
                else
                    throw new InvalidOperationException(
                        $"--resume: board {board} has a {room} room that {(room is MatchRunner.OpenRoom or MatchRunner.ClosedRoom ? "appears twice" : "is not Open or Closed")} in {path}.");
            }
        }
    }
}
