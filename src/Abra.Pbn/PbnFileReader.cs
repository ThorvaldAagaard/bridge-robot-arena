using Abra.Pbn;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Abra.Pbn
{
    public static class PbnFileReader
    {
        /// <summary>
        /// Default parallelism: leave headroom for the OS / other workloads.
        ///   &lt;= 16 cores -> use cores - 1 (leave 1 free)
        ///   &gt;  16 cores -> use cores - 2 (leave 2 free)
        /// Mirrors the Brill.ConsoleApp default. Override by passing an explicit
        /// parallelism value to ReadPbnFile.
        /// </summary>
        private static int DefaultParallelism =>
            Environment.ProcessorCount > 16
                ? Environment.ProcessorCount - 2
                : Math.Max(1, Environment.ProcessorCount - 1);

        /// <summary>
        /// Reads a PBN file and parses the games in parallel. This is most effective when parsing is the bottleneck.
        /// </summary>
        /// <param name="filePath">The path to the PBN file.</param>
        /// <param name="parallelism">Optional override for the parser's
        /// MaxDegreeOfParallelism. When null, uses DefaultParallelism (cores - 1
        /// up to 16 cores, cores - 2 above). Small files (&lt; 10 000 game blocks)
        /// always parse single-threaded since the per-game work is small enough
        /// that the partitioner overhead dominates.</param>
        /// <param name="skip">Game blocks to pass over UNPARSED before the window starts.</param>
        /// <param name="take">When set, stop reading the file once this many blocks are in the
        /// window -- `--training -n 25000` used to parse all 1.5M games to bid 25,000.</param>
        /// <returns>A list of parsed PBN games.</returns>
        public static List<PbnGame> ReadPbnFile(string filePath, int? parallelism = null, int skip = 0, int? take = null)
        {
            if (!File.Exists(filePath))
            {
                Console.WriteLine($"Error: PBN file not found at {filePath}");
                return new List<PbnGame>();
            }
            // --- Phase 1: Split file into game blocks (still sequential) ---
            // We materialize the list of blocks first to get a total count. The enumeration is
            // lazy, so a `take` stops the file read itself, not just the parse.
            var blocks = SplitBlocksLackingEventTags(EnumeratePbnGameBlocksFast(filePath));
            if (skip > 0) blocks = blocks.Skip(skip);
            if (take.HasValue) blocks = blocks.Take(take.Value);
            var gameBlocks = blocks.ToList();
            if (!gameBlocks.Any())
            {
                return new List<PbnGame>();
            }

            // 1. Pre-allocate the results array to the exact size.
            var parsedGames = new PbnGame[gameBlocks.Count];


            // A thread-local parser instance ensures each thread has its own parser, avoiding race conditions.
            var threadLocalParser = new ThreadLocal<SimplePbnParser>(() => new SimplePbnParser());

            // --- Control the Degree of Parallelism ---
            int effectiveParallelism = parallelism ?? DefaultParallelism;
            var parallelOptions = new ParallelOptions
            {
                // Single-threaded for small files (< 10K games) -- partitioner
                // overhead dominates per-game parsing. Parallel for large files
                // (TrainingDeals.pbn = 1.17M games is the canonical case).
                MaxDegreeOfParallelism = (gameBlocks.Count > 10000) ? effectiveParallelism : 1
            };

            // --- USE THE EXPLICIT PARTITIONER ---
            // Use LINQ's Select overload that provides the index.
            // We create a new anonymous object that holds both the data and its original position.
            var sourceWithIndex = gameBlocks.Select((block, index) => new { GameBlock = block, Index = index });

            // 4. Create a partitioner for this new data source.
            var partitioner = Partitioner.Create(sourceWithIndex, EnumerablePartitionerOptions.NoBuffering);

            Parallel.ForEach(partitioner, parallelOptions, (dataItem, loopState) =>
            {
                // Each thread gets its own parser instance. ThreadLocal<T>.Value is
                // populated lazily via the factory we pass to its constructor, so the
                // null-coalesce here is purely to satisfy the analyzer.
                SimplePbnParser parser = threadLocalParser.Value!;

                // Parse the game block.
                PbnGame game = parser.ParseGame(dataItem.GameBlock.GameText);

                // We now have the index from the data item!
                int gameIndex = dataItem.Index;

                // Validation is still important.
                if (IsGameValid(game, filePath, (int)gameIndex + 1, dataItem.GameBlock.StartLine))
                {
                    // 3. Place the valid game into the correct slot in the array.
                    //    This operation is thread-safe because each thread writes to a unique index.
                    parsedGames[gameIndex] = game;
                }
                else
                {
                    // If a game is invalid, its slot in the array will remain null.
                    // We will filter these out later.
                }
            });

            // 4. Convert the array to a list, filtering out any nulls from invalid games.
            return parsedGames.Where(g => g != null).ToList();
        }
        
        /// <summary>
        /// Reads only the games whose <c>[Board]</c> tag equals <paramref name="boardTag"/>
        /// (case-insensitive). Every block is still scanned, but only a matching one is PARSED --
        /// picking one board out of TrainingDeals.pbn (1.17M games) used to parse all of them
        /// first and then filter, ~40s before a single-board run could start.
        /// </summary>
        /// <param name="totalGames">The number of game blocks in the file, for a "not found" message.</param>
        public static List<PbnGame> ReadPbnBoard(string filePath, string boardTag, out int totalGames)
        {
            totalGames = 0;
            var games = new List<PbnGame>();
            if (!File.Exists(filePath))
            {
                Console.WriteLine($"Error: PBN file not found at {filePath}");
                return games;
            }

            var parser = new SimplePbnParser();
            foreach (var block in SplitBlocksLackingEventTags(EnumeratePbnGameBlocksFast(filePath)))
            {
                totalGames++;
                if (!string.Equals(ExtractBoardTag(block.GameText), boardTag, StringComparison.OrdinalIgnoreCase))
                    continue;
                PbnGame game = parser.ParseGame(block.GameText);
                if (IsGameValid(game, filePath, totalGames, block.StartLine))
                    games.Add(game);
            }
            return games;
        }

        /// <summary>The raw value of a block's <c>[Board "..."]</c> tag, or null when it has none.</summary>
        private static string? ExtractBoardTag(string gameText)
        {
            const string boardTag = "[Board \"";
            int start = gameText.IndexOf(boardTag, StringComparison.OrdinalIgnoreCase);
            if (start < 0) return null;
            start += boardTag.Length;
            int end = gameText.IndexOf('"', start);
            return end < 0 ? null : gameText.Substring(start, end - start).Trim();
        }

        // Matches lines starting with % (allowing for leading whitespace), and removes the newline after them.
        private static readonly Regex PbnCommentRemovalRegex = new Regex(
            @"^\s*%.*$(\r\n|\r|\n)?",
            RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>
        /// Repairs game blocks that hold more than one board.
        ///
        /// <para><see cref="EnumeratePbnGameBlocksFast"/> starts a new game at each
        /// <c>[Event "</c> marker and nowhere else, which is exact for the files this reader was
        /// built for (every game repeats the mandatory tags). The PBN standard also ends a game at
        /// an EMPTY LINE, and an exporter that writes the header tags once -- Bridge Challenge's
        /// board export is one -- produces a file where the fast scan finds a single marker and
        /// returns the whole file as one game. Every board after the first was silently dropped:
        /// a downloaded 8-board challenge file replayed as 1 board, with no error anywhere. (The
        /// line-based <see cref="EnumeratePbnGameBlocks"/> splits on the blank line and reads all
        /// eight, so the two readers in this file disagreed about the same input.)</para>
        ///
        /// <para>The repair is paid for only where it is needed: a block carrying a second
        /// <c>[Board "</c> tag is re-split on its blank lines. A well-formed file has one board per
        /// block, so the check is a single IndexOf per game and the fast path is untouched.</para>
        /// </summary>
        private static IEnumerable<(string GameText, int StartLine)> SplitBlocksLackingEventTags(
            IEnumerable<(string GameText, int StartLine)> blocks)
        {
            const string boardTag = "[Board \"";
            foreach (var block in blocks)
            {
                int first = block.GameText.IndexOf(boardTag, StringComparison.OrdinalIgnoreCase);
                if (first < 0 ||
                    block.GameText.IndexOf(boardTag, first + boardTag.Length, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    yield return block;   // at most one board in here: nothing to repair
                    continue;
                }

                var current = new List<string>();
                int startLine = block.StartLine;
                int lineNumber = block.StartLine;
                foreach (var line in block.GameText.Split('\n'))
                {
                    lineNumber++;
                    if (string.IsNullOrWhiteSpace(line.Trim('\r')))
                    {
                        if (current.Count > 0)
                        {
                            yield return (string.Join(Environment.NewLine, current), startLine);
                            current.Clear();
                        }
                        startLine = lineNumber;
                        continue;
                    }
                    if (current.Count == 0) startLine = lineNumber - 1;
                    current.Add(line.TrimEnd('\r'));
                }
                if (current.Count > 0)
                    yield return (string.Join(Environment.NewLine, current), startLine);
            }
        }

        /// <summary>
        /// A high-performance "Producer": Reads a PBN file in large chunks and yields the text
        /// content of each game block. This is significantly faster than line-by-line reading for large files.
        /// </summary>
        /// <summary>
        /// Every game block of a PBN text WITH its original text, parsed one by one -- for callers
        /// that must keep the record exactly as written (Brill.BoardStore archives each board's own
        /// block). The caller decodes the text, so the caller chooses the encoding: older PBN files
        /// are Windows-1252, and reading them as UTF-8 turns every æ/ø/å in a player name into U+FFFD.
        /// <para>Splitting is identical to <see cref="ReadPbnFile"/>. Nothing is printed: a block the
        /// parser cannot make a complete game of (no deal, dealer or vulnerability) comes back with
        /// <c>Game = null</c> for the caller to count.</para>
        /// </summary>
        public static IEnumerable<(string BlockText, PbnGame? Game)> ParseBlocks(string text)
        {
            // The fast splitter starts a game ONLY at an [Event tag. Files that never write one
            // (GIB's Deal Library: 862 tournament files, 1996 Dutch Teams onwards) come back with no
            // games at all -- so without the tag, split on blank lines, which is the PBN standard's
            // own game separator.
            var blocks = text.Contains($"[{PbnTagId.Event} ", StringComparison.OrdinalIgnoreCase)
                ? SplitBlocksLackingEventTags(EnumeratePbnGameBlocksFast(new StringReader(text)))
                : EnumeratePbnGameBlocks(ReadLines(text));
            foreach (var block in blocks)
            {
                PbnGame? game = null;
                // A fresh parser per block: a block that throws part-way leaves a reused parser's
                // state behind, and the NEXT, well-formed block then fails too.
                try { game = new SimplePbnParser().ParseGame(block.GameText); }
                catch (Exception) { game = null; }
                bool complete = game != null && game.Tags.HasTag(PbnTagId.Deal) && game.Deal != null
                                && game.Deal.Hands.Count == 4 && game.Tags.HasTag(PbnTagId.Dealer)
                                && game.Tags.HasTag(PbnTagId.Vulnerable);
                yield return (block.GameText, complete ? game : null);
            }
        }

        private static IEnumerable<(string GameText, int StartLine)> EnumeratePbnGameBlocksFast(string filePath)
        {
            using var reader = new StreamReader(filePath);
            foreach (var block in EnumeratePbnGameBlocksFast(reader))
                yield return block;
        }

        private static IEnumerable<(string GameText, int StartLine)> EnumeratePbnGameBlocksFast(TextReader reader)
        {
            // A buffer size of 4MB is a good starting point for performance.
            const int bufferSize = 4 * 1024 * 1024;
            var gameStartMarker = $"[{PbnTagId.Event} ";

            // A marker STRADDLING a chunk boundary used to be lost outright: the tail of one
            // buffer held "[Ev" and the head of the next "ent ", and IndexOf found neither -- so
            // the two boards were silently merged into a single game block and the file quietly
            // produced one board fewer. It is rare but not negligible: the boundary lands inside a
            // marker with probability (marker length / average board length), which on the 441 MB
            // 1,000,000-board Boards/RandomDeals.pbn is ~1.5% per boundary over 110 boundaries --
            // measured, exactly 2 of them, and the file parsed as 999,998 games.
            //
            // Fix: the last (marker.Length - 1) chars of every non-final chunk are NOT consumed;
            // they are copied to the front of the buffer and re-scanned with the next chunk behind
            // them, so every marker is seen whole exactly once. The buffer is oversized by that
            // carry so each read still asks for a full bufferSize chars.
            int overlap = gameStartMarker.Length - 1;
            var buffer = new char[bufferSize + overlap];

            // Use a StringBuilder to construct the game text. We reuse it for all games.
            var gameTextBuilder = new StringBuilder();
            int filePosition = 0; // File position of buffer[0] -- tracks our position in the overall file.
            int gameStartFilePosition = 0; // Tracks the start of the current game.
            bool firstGameFound = false;
            int carry = 0; // Chars held over from the previous chunk, already sitting at buffer[0].

            {
                while (true)
                {
                    // ReadBlock reads exactly `count` chars unless the stream ends, so a short
                    // read IS end-of-file -- that chunk must be consumed to its last char.
                    int charsRead = reader.ReadBlock(buffer, carry, bufferSize);
                    int available = carry + charsRead;
                    if (available == 0) break;
                    bool lastChunk = charsRead < bufferSize;

                    // How far into the buffer we may consume this round. Everything after `limit`
                    // is the carry: too short to hold a whole marker, so it cannot be decided yet.
                    int limit = lastChunk ? available : available - overlap;

                    int scanIndex = 0;
                    while (scanIndex < limit)
                    {
                        // Find the next occurrence of the game start marker in our buffer.
                        // We convert the char array to a ReadOnlySpan for efficient searching.
                        // The search runs to `available`, not `limit`: a marker that STARTS inside
                        // the consumable region may end inside the carry, and it is complete here.
                        var bufferSpan = new ReadOnlySpan<char>(buffer, scanIndex, available - scanIndex);
                        int markerIndexInSpan = bufferSpan.IndexOf(gameStartMarker, StringComparison.OrdinalIgnoreCase);

                        if (markerIndexInSpan != -1)
                        {
                            // We found a game start marker.
                            int markerIndexInBuffer = scanIndex + markerIndexInSpan;

                            if (firstGameFound)
                            {
                                // 1. Finish the PREVIOUS game.
                                // Append text from the current scan position up to the START of the new marker.
                                gameTextBuilder.Append(buffer, scanIndex, markerIndexInBuffer - scanIndex);

                                // Yield the completed previous game.
                                yield return (gameTextBuilder.ToString(), gameStartFilePosition);

                                // 2. Prepare for the NEW game.
                                gameTextBuilder.Clear();
                            }

                            // 3. Initialize/Update state for the new game.
                            firstGameFound = true;
                            gameStartFilePosition = filePosition + markerIndexInBuffer;

                            // 4. THE FIX: Explicitly add the marker to the new builder.
                            // We found the marker, so it belongs to the game we just started.
                            gameTextBuilder.Append(buffer, markerIndexInBuffer, gameStartMarker.Length);

                            // 5. Advance scanIndex PAST the marker so we don't find it again immediately.
                            //    This may reach past `limit` (into the carry) -- the marker was
                            //    consumed, so the carry shrinks accordingly below.
                            scanIndex = markerIndexInBuffer + gameStartMarker.Length;
                        }
                        else
                        {
                            // No marker was found in the rest of this buffer.
                            // This means the consumable text is part of the current game.
                            if (firstGameFound)
                            {
                                // Append the consumable part of the buffer to the current game's text.
                                gameTextBuilder.Append(buffer, scanIndex, limit - scanIndex);
                            }
                            // Break the inner loop and read the next chunk from the file.
                            scanIndex = limit;
                            break;
                        }
                    }

                    if (lastChunk) break;

                    // Hold the undecided tail over to the next chunk.
                    carry = available - scanIndex;
                    if (carry > 0) Array.Copy(buffer, scanIndex, buffer, 0, carry);
                    filePosition += scanIndex;
                }
            }

            // After the loop, there might be one last game in the builder. Yield it.
            if (gameTextBuilder.Length > 0)
            {
                yield return (gameTextBuilder.ToString(), gameStartFilePosition);
            }
        }
        /// <summary>
        /// The "Producer": Reads the PBN file sequentially and yields the text content of each game block.
        /// This method is lazy and memory-efficient.
        /// </summary>
        private static IEnumerable<string> ReadLines(string text)
        {
            using var reader = new StringReader(text);
            string? line;
            while ((line = reader.ReadLine()) != null) yield return line;
        }

        private static IEnumerable<(string GameText, int StartLine)> EnumeratePbnGameBlocks(string filePath) =>
            EnumeratePbnGameBlocks(File.ReadLines(filePath));

        private static IEnumerable<(string GameText, int StartLine)> EnumeratePbnGameBlocks(IEnumerable<string> lines)
        {
            var currentGameLines = new List<string>();
            bool inMultiLineComment = false;
            int gamePhysicalStartLine = 0;
            int currentLineNumber = 0;
            bool firstGameBlockStarted = false;

            foreach (string line in lines)
            {
                currentLineNumber++;
                string originalLine = line;
                string trimmedLine = line.Trim();

                if (!inMultiLineComment && trimmedLine.Contains("{")) inMultiLineComment = true;
                bool endsCommentOnThisLine = inMultiLineComment && trimmedLine.Contains("}");

                if (inMultiLineComment)
                {
                    if (firstGameBlockStarted) currentGameLines.Add(originalLine);
                    if (endsCommentOnThisLine) inMultiLineComment = false;
                    continue;
                }

                if (trimmedLine.StartsWith("%"))
                {
                    if (firstGameBlockStarted) currentGameLines.Add(originalLine);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(trimmedLine) && !firstGameBlockStarted) continue;

                bool isGameTag = trimmedLine.StartsWith("[") && trimmedLine.EndsWith("]");

                if (isGameTag)
                {
                    if (!firstGameBlockStarted)
                    {
                        firstGameBlockStarted = true;
                        gamePhysicalStartLine = currentLineNumber;
                        currentGameLines.Add(originalLine);
                    }
                    else if (trimmedLine.StartsWith($"[{PbnTagId.Event} ", StringComparison.OrdinalIgnoreCase) && currentGameLines.Any())
                    {
                        yield return (string.Join(Environment.NewLine, currentGameLines), gamePhysicalStartLine);
                        currentGameLines.Clear();
                        gamePhysicalStartLine = currentLineNumber;
                        currentGameLines.Add(originalLine);
                    }
                    else
                    {
                        currentGameLines.Add(originalLine);
                    }
                }
                else if (firstGameBlockStarted && !string.IsNullOrWhiteSpace(trimmedLine))
                {
                    currentGameLines.Add(originalLine);
                }
                else if (string.IsNullOrWhiteSpace(trimmedLine) && firstGameBlockStarted && currentGameLines.Any())
                {
                    yield return (string.Join(Environment.NewLine, currentGameLines), gamePhysicalStartLine);
                    currentGameLines.Clear();
                    firstGameBlockStarted = false;
                }
            }

            if (currentGameLines.Any())
            {
                yield return (string.Join(Environment.NewLine, currentGameLines), gamePhysicalStartLine);
            }
        }

        /// <summary>
        /// Validates a parsed game. Returns true if valid, false otherwise.
        /// (This replaces ValidateAndAddGame).
        /// </summary>
        private static bool IsGameValid(PbnGame game, string filePath, int gameIndex, int gameStartLine)
        {
            string boardIdentifier = game?.GetTagValue(PbnTagId.Board) ?? "(unknown)";
            string gameDescriptor = $"Game index ~{gameIndex}, Board '{boardIdentifier}' (starts near line {gameStartLine}) in '{filePath}'";

            if (game == null)
            {
                Console.WriteLine($"Warning: Parser returned a null game for {gameDescriptor}. Skipping.");
                return false;
            }

            // Perform all your validation checks...
            bool hasDeal = game.Tags.HasTag(PbnTagId.Deal) && game.Deal != null && game.Deal.Hands.Count == 4;
            bool hasDealer = game.Tags.HasTag(PbnTagId.Dealer);
            bool hasVulnerability = game.Tags.HasTag(PbnTagId.Vulnerable);

            if (!hasDeal || !hasDealer || !hasVulnerability)
            {
                Console.WriteLine($"Warning: {gameDescriptor} is missing a required tag or has invalid data. Skipping.");
                return false;
            }

            // All checks passed.
            return true;
        }
    }
}