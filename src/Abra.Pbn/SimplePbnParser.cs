using Abra.Pbn;
using System.Text;
using System.Text.RegularExpressions;

namespace Abra.Pbn // Ensure this is the correct namespace
{
    public class SimplePbnParser
    {

        // A private class to hold the transient state for parsing a single game.
        private class ParsingState
        {
            public PbnGame Game { get; } = new PbnGame();
            public ParserState CurrentState { get; set; } = ParserState.ExpectingTagOrSection;
            public PbnTagPair? LastSuccessfullyParsedTag { get; set; } = null;
            /// <summary>The *Table tag currently collecting rows, if any.</summary>
            public PbnTagPair? CurrentTableTag { get; set; } = null;
            public Dictionary<string, string> NoteTags { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public PbnPlayer CurrentPlayerToPlay { get; set; } = PbnPlayer.Unknown;
            public PbnTrick? CurrentTrick { get; set; } = null;
            public StringBuilder? MultiLineCommentBuffer { get; set; } = null;
        }

        // Regex to identify a tag like [TagName "TagValue"] {OptionalComment}
        private static readonly Regex TagRegex = new Regex(@"^\s*\[\s*([a-zA-Z0-9_]+)\s*""([^""]*)""\s*\]\s*(?:\{([^{}]*)\})?\s*$", RegexOptions.Compiled);
        // Regex to identify comments like { comment } or ; comment
        private static readonly Regex CommentRegex = new Regex(@"^\s*(\{([^{}]*)\}|;.*)\s*$", RegexOptions.Compiled);
        // Regex to find bids and annotations in an auction line
        // This needs to be robust enough to capture: Bid, Bid=N=, Bid $N, etc.
        // Example: (\S+)(?:\s*=\s*(\d+)\s*=)?(?:\s*(\$\d+|[!?]+))?
        // Breakdown:
        // (\S+)                     : Captures the bid itself (one or more non-whitespace chars)
        // (?:\s*=\s*(\d+)\s*=)?   : Optionally captures =N= (N is digits)
        // (?:\s*(\$\d+|[!?]+))?   : Optionally captures suffix annotations like $1, !, ??
        private static readonly Regex RedoubleWordRegex = new Regex(@"\b(?:Redouble|Redbl|Rdbl|Rd)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex DoubleWordRegex = new Regex(@"\b(?:Double|Dbl|Db)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex LoneNoteRegex = new Regex(@"^=(\d+)=$", RegexOptions.Compiled);
        private static readonly Regex AuctionTokenRegex = new Regex(@"(\S+)(?:\s*=\s*(\d+)\s*=)?(?:\s*(\$\d+|[!?]+))?", RegexOptions.Compiled);

        // Regex for a played card: e.g., "HA", "S5", "C2", "DT", or "--" for unplayed
        // Optionally followed by suffix annotations like $N, !, ?
        // And optionally followed by an inline comment {comment} or ;comment
        // This regex is getting complex. Tokenizing might be better.
        // Simplified: (\S{2}|--)(?:\s*(\$\d+|[!?]+))?(?:\s*(\{.*\}|;.*))?
        // Group 1: Card (e.g., HA, S5, --)
        // Group 2: Suffix NAG (e.g., $1, !)
        // Group 3: Inline comment (e.g., {text} or ;text)
        private static readonly Regex PlayCardRegex = new Regex(@"(\S{2}|--)(?:\s*(\$\d+|[!?]+))?", RegexOptions.Compiled);

        private enum ParserState
        {
            ExpectingTagOrSection,
            InAuction,
            InPlay,
            // A PBN *Table tag ([OptimumResultTable], [ScoreTable], ...): the tag value names the
            // columns and the rows follow on the next lines. Collected verbatim onto the tag.
            InTable,
            // Potentially others like InNoteSection if notes are grouped
        }

        public List<PbnGame> ParseBoardsFromFileContents(string fileContents)
        {
            var games = new List<PbnGame>();
            var currentGameLines = new List<string>();
            var lines = fileContents.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            bool inMultiLineComment = false;

            foreach (var line in lines)
            {
                // PBN escape lines start with '%' -- file-level comments, skip them.
                if (line.TrimStart().StartsWith('%'))
                    continue;

                // Track multi-line { } comments so blank lines inside don't split games
                if (!inMultiLineComment && line.Contains('{') && !line.Contains('}'))
                    inMultiLineComment = true;
                else if (inMultiLineComment && line.Contains('}'))
                    inMultiLineComment = false;

                if (string.IsNullOrWhiteSpace(line) && currentGameLines.Any() && !inMultiLineComment)
                {
                    // Blank line outside of a multi-line comment separates games
                    if (currentGameLines.Any(l => l.TrimStart().StartsWith("["))) // If it had tags, it's a game
                    {
                        games.Add(ParseGameFromLines(currentGameLines));
                        currentGameLines.Clear();
                    }
                }
                else if (!string.IsNullOrWhiteSpace(line))
                {
                    currentGameLines.Add(line);
                }
            }

            if (currentGameLines.Any()) // Process any remaining game
            {
                // Guard: don't flush a trailing block that contains no tag lines.
                // PBN files often end with a free-form `{ ... }` comment block (e.g.,
                // a results summary). The mid-loop split at line 75 already requires
                // at least one tag line before treating accumulated content as a game,
                // but the final flush historically didn't -- so the comment block
                // would land as a phantom game with empty Tags / no Board, polluting
                // the parsed list.
                if (currentGameLines.Any(l => l.TrimStart().StartsWith("[")))
                {
                    games.Add(ParseGameFromLines(currentGameLines));
                }
            }
            return games;
        }


        public PbnGame ParseGame(string pbnString) // Parses a single game string
        {
            var lines = pbnString.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).ToList();
            return ParseGameFromLines(lines);
        }

        private PbnGame ParseGameFromLines(List<string> lines)
        {

            var state = new ParsingState();

            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line))
                {
                    // PBN spec allows empty lines within sections, often ignored or for layout.
                    // If in auction or play, might indicate end of a trick or round of bidding for layout.
                    // For now, we'll largely ignore empty lines within sections unless they have specific meaning.
                    continue;
                }

                // PBN escape lines start with '%' -- file-level comments, skip them.
                if (line.StartsWith('%'))
                    continue;

                // Handle multi-line comments: accumulate lines between { and }
                if (state.MultiLineCommentBuffer != null)
                {
                    int closeIdx = line.IndexOf('}');
                    if (closeIdx >= 0)
                    {
                        // Closing brace found -- finish accumulating
                        state.MultiLineCommentBuffer.Append(' ').Append(line.Substring(0, closeIdx).Trim());
                        string assembled = "{ " + state.MultiLineCommentBuffer.ToString().Trim() + " }";
                        state.MultiLineCommentBuffer = null;
                        // Re-process the assembled single-line comment by falling through below
                        line = assembled;
                    }
                    else
                    {
                        // Still inside multi-line comment
                        state.MultiLineCommentBuffer.Append(' ').Append(line);
                        continue;
                    }
                }

                // Try to parse as a comment first (comments can appear almost anywhere)
                Match commentMatch = CommentRegex.Match(line);
                if (commentMatch.Success)
                {
                    {
                        // Get the full comment string, including potential braces if CommentRegex captures them
                        // Group 1 usually captures the content with braces for {comment} or the ;comment part
                        string fullCommentLine = commentMatch.Groups[1].Value.Trim();
                        // Get the core text without braces for general tag comments (if needed, PbnFacitScoreTable handles braces)
                        string commentCoreText = commentMatch.Groups[2].Success ?
                                                 commentMatch.Groups[2].Value.Trim() : // from { comment }
                                                 fullCommentLine.StartsWith(";") ? fullCommentLine.Substring(1).Trim() : fullCommentLine;


                        // Check if this comment should be treated as a FacitScoreTable
                        if (state.LastSuccessfullyParsedTag != null &&
                            state.LastSuccessfullyParsedTag.Name.Equals("Scoring", StringComparison.OrdinalIgnoreCase) &&
                            state.LastSuccessfullyParsedTag.Value.Equals("Facit", StringComparison.OrdinalIgnoreCase))
                        {
                            // The last tag was [Scoring "Facit"], so this comment is the facit table
                            state.Game.FacitScores = new PbnFacitScoreTable(fullCommentLine); // Pass the full comment line

                            // Optionally, decide if this comment should ALSO be stored in lastSuccessfullyParsedTag.Comment
                            // or game.GeneralComments. If it's exclusively for FacitScores, you might skip adding it elsewhere.
                            // For now, let's assume it can also be the tag's comment for general PBN consistency.
                            if (string.IsNullOrEmpty(state.LastSuccessfullyParsedTag.Comment))
                                state.LastSuccessfullyParsedTag.Comment = commentCoreText; // Store core text as tag comment
                            else
                                state.LastSuccessfullyParsedTag.Comment += Environment.NewLine + commentCoreText;

                            state.LastSuccessfullyParsedTag = null; // Reset so subsequent comments aren't misattributed
                        }
                        else if (state.LastSuccessfullyParsedTag != null) // General comment for another tag
                        {
                            if (string.IsNullOrEmpty(state.LastSuccessfullyParsedTag.Comment))
                                state.LastSuccessfullyParsedTag.Comment = commentCoreText;
                            else
                                state.LastSuccessfullyParsedTag.Comment += Environment.NewLine + commentCoreText;
                            state.LastSuccessfullyParsedTag = null; // Reset after associating
                        }
                        else // General game comment
                        {
                            state.Game.GeneralComments.Add(commentCoreText);
                        }
                        continue; // Comment processed
                    }
                }

                    Match tagMatch = TagRegex.Match(line);
                if (tagMatch.Success)
                {
                    state.CurrentState = ParserState.ExpectingTagOrSection; // Reset from auction/play
                    var tagName = tagMatch.Groups[1].Value;
                    var tagValue = tagMatch.Groups[2].Value;
                    var tagComment = tagMatch.Groups[3].Success ? tagMatch.Groups[3].Value.Trim() : null;

                    var newTag = new PbnTagPair { Name = tagName, Value = tagValue, Comment = tagComment };
                    state.Game.Tags.Add(newTag);
                    state.LastSuccessfullyParsedTag = newTag;

                    // A "*Table" tag owns the lines that follow it, exactly like [Auction]/[Play].
                    // Without this they fall through to the auction/play parsers -- an
                    // [OptimumResultTable] row like "N NT 9" read as a CALL. Rows are kept
                    // verbatim on the tag so an unrecognised table still round-trips.
                    if (tagName.EndsWith("Table", StringComparison.OrdinalIgnoreCase))
                    {
                        newTag.TableRows = new List<string>();
                        state.CurrentTableTag = newTag;
                        state.CurrentState = ParserState.InTable;
                        continue;
                    }

                    if (tagName.Equals("Dealer", StringComparison.OrdinalIgnoreCase))
                    {
                        state.Game.Dealer = string.IsNullOrEmpty(tagValue) ? PbnPlayer.Unknown : ParsePlayer(tagValue[0]);
                    }
                    else if (tagName.Equals("Deal", StringComparison.OrdinalIgnoreCase))
                    {
                        state.Game.Deal = ParseDealString(tagValue);
                    }
                    else if (tagName.Equals("Auction", StringComparison.OrdinalIgnoreCase))
                    {
                        PbnPlayer auctionDealer = state.Game.Dealer; // Default to game dealer
                        if (!string.IsNullOrEmpty(tagValue))
                        {
                            auctionDealer = ParsePlayer(tagValue.FirstOrDefault()); // [Auction "N"] sets first bidder
                        }
                        state.Game.Auction = new PbnAuction(auctionDealer);

                        state.CurrentState = ParserState.InAuction;
                    }

                    else if (tagName.Equals("Play", StringComparison.OrdinalIgnoreCase)) // <--- HANDLE PLAY TAG
                    {
                        // A more robust parser would determine this from the auction's contract declarer.
                        state.CurrentPlayerToPlay = ParsePlayer(tagValue.FirstOrDefault());
                        if (state.CurrentPlayerToPlay == PbnPlayer.Unknown && state.Game.Dealer != PbnPlayer.Unknown)
                        {
                            // Fallback if Play tag value is missing or invalid:
                            // Typically, declarer's LHO leads. This requires knowing the declarer.
                            // For now, let's just default to game.Dealer's LHO if declarer isn't easily found.
                            // This is a simplification.
                            var declarerTag = state.Game.Tags.FirstOrDefault(t => t.Name.Equals("Declarer", StringComparison.OrdinalIgnoreCase));
                            if (declarerTag != null)
                            {
                                PbnPlayer declarer = ParsePlayer(declarerTag.Value.FirstOrDefault());
                                if (declarer != PbnPlayer.Unknown) state.CurrentPlayerToPlay = declarer.GetLHO();
                                else state.CurrentPlayerToPlay = state.Game.Dealer.GetLHO(); // Fallback
                            }
                            else
                            {
                                state.CurrentPlayerToPlay = state.Game.Dealer.GetLHO(); // Fallback: dealer's LHO
                            }
                        }

                        state.Game.Play = new PbnPlay(state.CurrentPlayerToPlay);
                        if (state.Game.Play != null && !string.IsNullOrEmpty(tagComment)) state.Game.Play.Comment = tagComment;
                        state.CurrentState = ParserState.InPlay;
                        state.CurrentTrick = new PbnTrick(); // Start the first trick
                        state.Game.Play!.AddTrick(state.CurrentTrick);
                    }

                    else if (tagName.Equals("Note", StringComparison.OrdinalIgnoreCase))
                    {
                        // Store note: "N:The actual note text" -> key "N"
                        int colonIndex = tagValue.IndexOf(':');
                        if (colonIndex > 0 && colonIndex < tagValue.Length - 1)
                        {
                            string noteNumber = tagValue.Substring(0, colonIndex);
                            string noteText = tagValue.Substring(colonIndex + 1).Trim();
                            state.NoteTags[noteNumber] = noteText; // Store for later linking
                        }
                    }
                    continue;
                }

                // Check for start of multi-line comment: opening { without closing }
                // This is checked after tag/comment matching so tags with { in unusual
                // positions don't incorrectly trigger multi-line mode.
                if (line.Contains('{') && !line.Contains('}'))
                {
                    int openIdx = line.IndexOf('{');
                    state.MultiLineCommentBuffer = new StringBuilder(line.Substring(openIdx + 1).Trim());
                    continue;
                }

                // A line that opens with '[' but did not match TagRegex above is a
                // malformed tag (most commonly a [Note "..."] whose value carries a raw
                // newline, so the closing "] lands on the following physical line). Such
                // a line must never be fed to the auction/play parser -- that would treat
                // "[Note" as a bid and throw "Illegal call". Treat it as the end of the
                // current section instead, and skip the orphaned continuation line.
                if (line.TrimStart().StartsWith("["))
                {
                    state.CurrentState = ParserState.ExpectingTagOrSection;
                    continue;
                }

                // Inside a *Table tag: every non-tag, non-comment line is a row of it. The
                // section ends at the next tag (handled above) or a blank line (skipped before
                // we get here), so this only ever sees the table body.
                if (state.CurrentState == ParserState.InTable)
                {
                    state.CurrentTableTag?.TableRows?.Add(line.Trim());
                    continue;
                }

                // If not a tag and not a comment, it might be auction or play data
                if (state.CurrentState == ParserState.InAuction && state.Game.Auction != null)
                {
                    ParseAuctionLine(line, state.Game.Auction);
                }
                else if (state.CurrentState == ParserState.InPlay && state.Game.Play != null)
                {
                    // If currentTrick is null here, it means [Play] tag wasn't processed or logic error
                    if (state.CurrentTrick == null)
                    {
                        // This shouldn't happen if [Play] tag correctly initializes currentTrick
                        // Potentially re-initialize if it's the first line of play data after the tag.
                        if (state.Game.Play.Tricks.Count == 0)
                        {
                            state.CurrentTrick = new PbnTrick();
                            state.Game.Play.AddTrick(state.CurrentTrick);
                        }
                        else
                        {
                            // Error or unexpected state
                        }
                    }
                    // 1. Create a local variable and initialize it from the state object's property.
                    PbnPlayer playerToPlay = state.CurrentPlayerToPlay;

                    // 2. Pass the LOCAL variable by reference to the method.
                    ParsePlayLine(line, state.CurrentTrick!, ref playerToPlay, state.Game.Deal!);

                    // 3. After the call, update the state object's property with the new value.
                    state.CurrentPlayerToPlay = playerToPlay;

                    if (state.CurrentTrick != null && state.CurrentTrick.PlayedCards.Count == 4)
                    {
                        // Current trick is full, start a new one for the next line (if any)
                        // The winner of the current trick leads the next one.
                        // Calculation of trick winner is complex, for now, just advance player.
                        // currentPlayerToPlay should be updated by ParsePlayLine to be the next leader.
                        // Or determine winner and set currentPlayerToPlay = currentTrick.Winner;
                        // For simplicity now, ParsePlayLine updates currentPlayerToPlay to the player who played last.
                        // We need to determine the *leader* of the next trick.
                        // This requires full trick evaluation.
                        // Placeholder: For now, let's assume ParsePlayLine gives us the next player correctly for the *current line*.
                        // When a trick ends, the leader of next trick is determined by who won current trick.
                        // This simplified parser doesn't calculate trick winners yet.
                        // Let's assume the [Play "S"] sets the first leader and ParsePlayLine advances it.

                        // If it's the end of a trick, a new PbnTrick object should be created for the next line of play.
                        if (state.Game.Play.Tricks.Count < 13) // Max 13 tricks
                        {
                            state.CurrentTrick = new PbnTrick();
                            state.Game.Play.AddTrick(state.CurrentTrick);
                            // The leader of this new trick needs to be determined.
                            // For now, currentPlayerToPlay should be the player who leads the next card.
                        }
                        else
                        {
                            state.CurrentTrick = null; // No more tricks
                        }
                    }
                }
                else
                {
                    // Line is not a recognized tag, not a comment, and not in a known section.
                    // Could be a malformed line or a section type not yet handled.
                    // For now, we might add it as a general comment or ignore.
                    if (!string.IsNullOrWhiteSpace(line) && line != "") state.Game.GeneralComments.Add($"Orphaned line: {line}");
                }
            }
            // Link Note tags to auction bid explanations
            if (state.Game.Auction != null && state.NoteTags.Count > 0)
            {
                foreach (var bid in state.Game.Auction.Bids)
                {
                    if (!string.IsNullOrEmpty(bid.AnnotationNumber) &&
                        state.NoteTags.TryGetValue(bid.AnnotationNumber, out string? noteText))
                    {
                        bid.Explanation = noteText;
                    }
                }
            }

            state.Game.ProcessAndSetVulnerability();
            return state.Game;
        }

        private void ParseAuctionLine(string line, PbnAuction auction)
        {
            // Split the line into tokens (bids, annotations, comments).
            // A simple split by space might work for basic cases but fails with comments.
            // We need to handle comments within the line.
            // For now, let's assume comments are on separate lines or at the very end.

            // This regex will find bid tokens and their optional annotations
            // Whole words only: the old plain Replace("Db", "X") turned the standard "Dbl" into "Xl"
            // (and "Rdbl" into "XXbl"), so every board of a file that spells doubles out -- GIB's Deal
            // Library, for one -- threw IllegalBidException and was dropped.
            line = RedoubleWordRegex.Replace(line, "XX");
            line = DoubleWordRegex.Replace(line, "X");

            var matches = AuctionTokenRegex.Matches(line);
            foreach (Match match in matches)
            {
                string bidPart = match.Groups[1].Value; // e.g., "1C", "P"
                string? annotationNumStr = match.Groups[2].Success ? match.Groups[2].Value : null; // e.g., "1"
                string? suffixAnn = match.Groups[3].Success ? match.Groups[3].Value : null; // e.g., "$1", "!"

                if (bidPart == "-" || bidPart == "*") continue;

                // "+" is the PBN standard's mark for an auction that is NOT complete (a bidding
                // problem: "2H X 4H 4S Pass Pass +"). The calls before it are the auction; it is
                // not a call itself. It used to throw "not a recognized PBN call type".
                if (bidPart == "+") continue;

                // A PASS after the auction has already ended is a surplus call some writers add
                // (Q-Plus: "... 2C pass / pass pass pass", four passes after the last bid). It
                // changes nothing, so it is dropped instead of rejecting the whole board -- card
                // play and score included. Any OTHER call after the end is still an error.
                if (auction.IsAuctionOver && (bidPart.Equals("P", StringComparison.OrdinalIgnoreCase)
                                              || bidPart.Equals("Pass", StringComparison.OrdinalIgnoreCase)))
                    continue;

                // A note reference standing alone -- WBridge5 logs break the line between a call and
                // its "=1=" -- belongs to the call before it, not a call of its own (it used to throw
                // "Illegal call '=1='" and drop the board).
                var loneNote = LoneNoteRegex.Match(bidPart);
                if (loneNote.Success)
                {
                    var previous = auction.Bids.LastOrDefault();
                    if (previous != null && previous.AnnotationNumber == null)
                        previous.AnnotationNumber = loneNote.Groups[1].Value;
                    continue;
                }

                // A bare number is never a call (a call has a strain): BBO hand files write a NAG
                // as "2H 5" without its '$'. It annotates the call before it; skip it.
                if (bidPart.All(char.IsDigit)) continue;

                // An alert star ("4H*") or a stray full stop ("1D.") after a call: the call is the
                // part before it, and a star is an alert like '!'. Both used to throw and drop the board.
                if (bidPart.Length > 1 && (bidPart.EndsWith('*') || bidPart.EndsWith('.')))
                {
                    if (bidPart.EndsWith('*')) suffixAnn ??= "!";
                    bidPart = bidPart.TrimEnd('*', '.');
                }

                // Reconstruct the full string as PbnBid expects it, or ensure PbnBid handles parts
                StringBuilder fullBidStringForConstructor = new StringBuilder(bidPart);
                if (suffixAnn != null)
                {
                    fullBidStringForConstructor.Append(suffixAnn);
                }
                if (annotationNumStr != null)
                {
                    fullBidStringForConstructor.Append($"={annotationNumStr}=");
                }

                // Call the constructor that parses the full string
                auction.AddConstructedBid(new PbnBid(fullBidStringForConstructor.ToString()));
            }
        }

        private void ParsePlayLine(string line, PbnTrick currentTrick, ref PbnPlayer nextPlayerToPlay, PbnDeal dealContext)
        {
            if (currentTrick == null) return; // Should not happen if logic is correct

            var cardMatches = PlayCardRegex.Matches(line);
            foreach (Match cardMatch in cardMatches)
            {
                if (currentTrick.PlayedCards.Count >= 4) break; // Trick is full

                string cardStr = cardMatch.Groups[1].Value;
                string? suffixNag = cardMatch.Groups[2].Success ? cardMatch.Groups[2].Value : null;
                // Inline comments with cards are harder, PlayCardRegex might need to capture them.

                if (cardStr == "--")
                {
                    // Placeholder for unplayed card (e.g., if game ends early)
                    // Typically, you'd just have fewer cards if the game ends.
                    // Or this means a player has no card of the suit led and can't play.
                    // For now, we can create a "null" card or skip.
                    // currentTrick.AddCard(new PbnPlayedCard(null, nextPlayerToPlay) { SuffixAnnotation = suffixNag });
                }
                else if (cardStr.Length == 2)
                {
                    // Handle both uppercase and lowercase suit/rank characters
                    char suitChar = char.ToUpperInvariant(cardStr[0]);
                    char rankChar = char.ToUpperInvariant(cardStr[1]);

                    PbnSuit suit = suitChar switch
                    {
                        'S' => PbnSuit.Spades,
                        'H' => PbnSuit.Hearts,
                        'D' => PbnSuit.Diamonds,
                        'C' => PbnSuit.Clubs,
                        _ => PbnSuit.Unknown
                    };
                    PbnRank rank = rankChar switch
                    {
                        'A' => PbnRank.Ace,
                        'K' => PbnRank.King,
                        'Q' => PbnRank.Queen,
                        'J' => PbnRank.Jack,
                        'T' => PbnRank.Ten,
                        '9' => PbnRank.Nine,
                        '8' => PbnRank.Eight,
                        '7' => PbnRank.Seven,
                        '6' => PbnRank.Six,
                        '5' => PbnRank.Five,
                        '4' => PbnRank.Four,
                        '3' => PbnRank.Three,
                        '2' => PbnRank.Two,
                        _ => PbnRank.Unknown
                    };

                    if (suit != PbnSuit.Unknown && rank != PbnRank.Unknown)
                    {
                        // Basic validation: Does the player have this card? (Requires PbnDeal context)
                        // This is complex as it involves removing cards from hands.
                        // For a simple parser, we might skip this deep validation for now.
                        currentTrick.AddCard(new PbnPlayedCard(new PbnCard { Suit = suit, Rank = rank }, nextPlayerToPlay)
                        {
                            SuffixAnnotation = suffixNag
                        });
                    }
                }
                nextPlayerToPlay = nextPlayerToPlay.GetNextPlayer(); // Advance to next player for the next card in this line/trick
            }
            // After processing cards on a line, if the trick is full (4 cards),
            // the 'nextPlayerToPlay' for the *start of the next trick* needs to be determined
            // by who won the currentTrick. This is complex.
            // For now, 'nextPlayerToPlay' simply tracks who plays the *next card token on a line*.
            // The logic in ParseGameFromLines for creating a new trick needs to correctly set its leader.
        }


        private PbnPlayer ParsePlayer(char playerChar)
        {
            return char.ToUpper(playerChar) switch
            {
                'N' => PbnPlayer.N,
                'E' => PbnPlayer.E,
                'S' => PbnPlayer.S,
                'W' => PbnPlayer.W,
                _ => PbnPlayer.Unknown,
            };
        }

        public PbnDeal? ParseDealString(string dealString)
        {
            // Deal string format: "N:7543.K9.A9.KJT76 .AQT754.QJ8654.3 AKQ982.J82..AQ92 JT6.63.KT732.854"
            // Or "W:AKQJ.T987.654.32 ... "
            if (string.IsNullOrWhiteSpace(dealString) || dealString.Length < 2 || dealString[1] != ':')
            {
                return null; // Invalid format
            }

            if (string.IsNullOrWhiteSpace(dealString))
            {
                System.Diagnostics.Debug.WriteLine("Warning: Empty or null deal string provided to ParseDealString.");
                throw new ArgumentNullException(nameof(dealString));
            }

            // Validate overall format like "N:..." or "W:..."
            if (dealString.Length < 2 || dealString[1] != ':')
            {
                System.Diagnostics.Debug.WriteLine($"Error: Invalid deal string start format: '{dealString}'. \nExpected 'P:...' where P is N, E, S, or W.");
                throw new FormatException("Invalid deal string start format.");
            }

            // Validate overall format like "N:..." or "W:..."
            if (dealString.Length < 2 || dealString[1] != ':')
            {
                System.Diagnostics.Debug.WriteLine($"Error: Invalid deal string start format: '{dealString}'. \nExpected 'P:...' where P is N, E, S, or W.");
                throw new FormatException("Invalid deal string start format.");
            }

            var deal = new PbnDeal();
            deal = deal with { FirstHandPlayer = ParsePlayer(dealString[0]) };

            if (deal.FirstHandPlayer == PbnPlayer.Unknown)
            {
                System.Diagnostics.Debug.WriteLine($"Error: Unknown first player '{dealString[0]}' in deal string: '{dealString}'.");
                throw new FormatException($"Unknown first player '{dealString[0]}'.");
            }

            string handsDataString = dealString.Substring(2).Trim();
            // PBN standard uses space to separate hands.
            string[] individualHandStrings = handsDataString.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

            if (individualHandStrings.Length != 4)
            {
                System.Diagnostics.Debug.WriteLine($"Error: Deal string must specify exactly 4 hands. Found {individualHandStrings.Length} in '{handsDataString}'.");
                throw new FormatException($"Deal string must specify exactly 4 hands. Found {individualHandStrings.Length}.");
            }

            // Assuming this code is inside a method that parses a PbnDeal from a string.
            // Let 'individualHandStrings' be the array of strings like ["AKQ.J..", "T9.T9.T9.T9", ...]

            // PbnPlayer.AllPlayers should be a static list { N, E, S, W }
            PbnPlayer currentPlayer = deal.FirstHandPlayer;

            foreach (string handString in individualHandStrings)
            {
                if (string.IsNullOrWhiteSpace(handString))
                {
                    // If the string for a hand is empty, just create an empty hand.
                    deal.Hands[currentPlayer] = new PbnHand();
                }
                else
                {
                    // This is the magic. The PbnHand constructor now does ALL the work.
                    // It handles splitting by '.', parsing ranks, and creating the object.
                    deal.Hands[currentPlayer] = new PbnHand(handString);
                }

                // Move to the next player for the next hand string.
                currentPlayer = currentPlayer.GetNextPlayer();
            }

            // The logic to fill in any missing hands at the end remains useful.
            // If the PBN file only specifies one hand, this ensures the other three are present as empty hands.
            for (int i = 0; i < 4; i++)
            {
                if (!deal.Hands.ContainsKey(deal.FirstHandPlayer.GetNextPlayer()))
                {
                    deal.Hands[deal.FirstHandPlayer.GetNextPlayer()] = new PbnHand();
                }
            }

            return deal;
        }

        /// <summary>
        /// Parses a string representing ranks for a given suit (e.g., "AKQ")
        /// and returns a collection of the corresponding PbnCard objects.
        /// </summary>
        /// <param name="holdingString">The string of rank characters, or "-" for void.</param>
        /// <param name="suit">The suit of the cards to be created.</param>
        /// <returns>An IEnumerable of PbnCard objects.</returns>
        /// <exception cref="ArgumentException">Thrown if an invalid rank character is found.</exception>
        private static IEnumerable<PbnCard> ParseSuitHolding(string holdingString, PbnSuit suit)
        {
            // A void suit simply yields an empty collection.
            if (string.IsNullOrEmpty(holdingString) || holdingString == "-")
            {
                yield break;
            }

            char suitChar = suit.ToChar(); // Get the suit character once

            foreach (char rankChar in holdingString)
            {
                // For simplicity, we can just construct the two-character card string
                // and rely on the PbnCard constructor to do the parsing/validation.
                // This reuses code and keeps logic in one place.
                yield return new PbnCard($"{suitChar}{rankChar}");
            }
        }
    }
}