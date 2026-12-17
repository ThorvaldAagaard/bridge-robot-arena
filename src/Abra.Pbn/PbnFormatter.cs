using Abra.Pbn;
using System.Text;

namespace Abra.Pbn // Or a more specific namespace like Brill.PbnFormatter
{
    public static class PbnFormatter
    {
        // Standard order for the "Seven Tag Roster" and common subsequent tags
        private static readonly List<string> StandardTagOrder = new List<string>
        {
            "Event", "Site", "Date", "Board", "West", "North", "East", "South",
            "Dealer", "Vulnerable", "Deal", "Scoring", "Declarer", "Contract",
            // Par metadata belongs in the TAG section, before the auction/play sections --
            // listing it here (rather than leaving it to the common-optional pass, which runs
            // after [Auction] has been written) keeps a re-exported file's tag block intact.
            // Only emitted when present: alwaysOutputTags covers Event..Vulnerable only.
            "OptimumScore", "ParContract", "OptimumResultTable",
            // "BCFlags", "Hidden", "ParScore", // Less common to always output if empty
            "Auction", "Play"
            // Add any other tags you want in a specific order and always present (even if empty)
        };

        // Tags that are often present and should be outputted if they exist,
        // but not necessarily outputted as empty if they don't.
        private static readonly List<string> CommonOptionalTags = new List<string>
        {
            "Competition", "EventDate", "Round", "Section", "Table", "Room", "Stage",
            "HomeTeam", "VisitTeam", "Player", // If player-specific info not in N/S/E/W
            "OptimumScore", "OptimumResult", "OptimumContract", "ParScore", "ParContract", "Result",
            "AbilityLevel", "BCFlags", "Hidden", "Generator", "Source", "Comment", // For general game comments
            "Annotator", "AnnotatorEmail", "Mode", "Note"
        };

        /// Formats a collection of PBN games and writes them directly to a file stream.
        /// This is the recommended method for large collections of games to avoid OutOfMemoryExceptions.
        /// </summary>
        /// <param name="filePath">The path to the output PBN file.</param>
        /// <param name="games">An enumerable collection of PbnGame objects.</param>
        /// <param name="append">
        /// When true the games are appended to an existing file and the PBN header is NOT
        /// re-emitted (a second "% PBN 2.1" mid-file would break parsers). Used by the
        /// batched simulation runner, which writes each batch's deals as it finishes so the
        /// bid games can be released from memory instead of accumulating for the whole run.
        /// </param>
        public static void FormatGamesToFile(string filePath, IEnumerable<PbnGame> games, bool append = false)
        {
            // Use a StreamWriter to write directly to the file.
            // The 'using' statement ensures the writer is properly closed and flushed.
            using (var writer = new StreamWriter(filePath, append))
            {
                // Delegate the core logic to the method that takes a TextWriter.
                FormatGamesToStream(writer, games, writeHeader: !append);
            }
        }

        /// <summary>
        /// The core formatting logic that writes to any TextWriter (e.g., StreamWriter, StringWriter, Console.Out).
        /// </summary>
        /// <param name="writer">The TextWriter to write the formatted PBN data to.</param>
        /// <param name="games">An enumerable collection of PbnGame objects.</param>
        /// <param name="writeHeader">
        /// False when continuing an already-started file: skips the PBN header and emits the
        /// leading blank line that separates this chunk from the game already written.
        /// </param>
        public static void FormatGamesToStream(TextWriter writer, IEnumerable<PbnGame> games, bool writeHeader = true)
        {
            if (games == null) return;

            if (writeHeader)
            {
                // Write PBN 2.1 EXPORT Header
                writer.WriteLine("% PBN 2.1");
                writer.WriteLine("% EXPORT");
                writer.WriteLine(); // Blank line after header
            }

            // The OrderBy clause uses a lambda expression to:
            // 1. Access the `game.Board` string.
            // 2. Use `int.TryParse` to safely convert it to a number. If it fails, default to 0.
            // 3. Order the collection based on this number.
            var sortedGames = games.OrderBy(game =>
            {
                int.TryParse(game.Board, out int boardNumber);
                return boardNumber;
            });

            // When appending, the file already ends with a game, so the very first game of
            // this chunk still needs the separating blank line -- hence firstGame starts false.
            bool firstGame = writeHeader;
            foreach (PbnGame game in sortedGames)
            {
                if (!firstGame)
                {
                    writer.WriteLine(); // Blank line between games
                }

                // Format a single game (assuming you have this helper method)
                string formattedGame = FormatGame(game);

                if (!string.IsNullOrWhiteSpace(formattedGame))
                {
                    // Write the single game's text to the stream
                    writer.WriteLine(formattedGame);
                }
                firstGame = false;
            }
        }


        /// <summary>
        /// Formats a collection of PBN games into a single PBN 2.1 compliant string.
        /// Includes the PBN 2.1 EXPORT header and separates games with a blank line.
        /// </summary>
        /// <param name="games">An enumerable collection of PbnGame objects.</param>
        /// <returns>A string representing all games in PBN 2.1 format.</returns>
        public static string FormatGamesToString(IEnumerable<PbnGame> games)
        {
            if (games == null || !games.Any())
            {
                // Or return just the header if that's desired for an empty collection
                return "% PBN 2.1\r\n% EXPORT\r\n";
            }

            StringBuilder sb = new StringBuilder();

            // Add PBN 2.1 EXPORT Header
            sb.AppendLine("% PBN 2.1");
            sb.AppendLine("% EXPORT");
            sb.AppendLine(); // Blank line after header (good practice, though not strictly required by spec before first game)

            bool firstGame = true;
            foreach (PbnGame game in games)
            {
                if (!firstGame)
                {
                    sb.AppendLine(); // Blank line between games
                }
                string formattedGame = FormatGame(game);
                if (!string.IsNullOrWhiteSpace(formattedGame)) // Only append if the game formatting produced something
                {
                    sb.AppendLine(formattedGame);
                }
                firstGame = false;
            }

            return sb.ToString();
        }


        public static string FormatGame(PbnGame game)
        {
            PbnGame effectiveGame = game ?? new PbnGame(); // Use a new PbnGame if null was passed.

            StringBuilder sb = new StringBuilder();
            var printedTagNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string, string, string?> appendTag = (name, value, comment) =>
            {
                // Output the [Tag "Value"] part first, followed by a newline
                sb.AppendFormat("[{0} \"{1}\"]", name, value ?? string.Empty);
                sb.AppendLine(); // <<< Ensures the tag itself ends with a newline
                                 // If this is the Scoring tag and it's "Facit" and there's a FacitScoreTable, use its string.
                                 // Otherwise, use the general comment from the tag.
                string? commentToPrint = comment;
                if (name.Equals("Scoring", StringComparison.OrdinalIgnoreCase) &&
                    (value?.Equals("Facit", StringComparison.OrdinalIgnoreCase) ?? false) &&
                    effectiveGame.FacitScores != null)
                {
                    commentToPrint = effectiveGame.FacitScores.ToString(); // Assumes PbnFacitScoreTable.ToString() returns the { ... } string
                }

                // If there's a comment, output it on the subsequent line(s)
                if (!string.IsNullOrEmpty(comment))
                {
                    // PbnTagPair.FormatPbnComment should ensure it's {wrapped}
                    // and then we append a newline after the comment itself.
                    sb.AppendLine(PbnTagPair.FormatPbnComment(comment));
                }
                printedTagNames.Add(name);

                // A *Table tag owns the rows that follow it; write them straight after the tag
                // line so the section round-trips. Looked up by name because appendTag takes the
                // pieces, not the tag object.
                var tableTag = effectiveGame.Tags.FirstOrDefault(t =>
                    t.TableRows is { Count: > 0 } && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (tableTag?.TableRows != null)
                    foreach (string row in tableTag.TableRows) sb.AppendLine(row);
            };

            // Define which tags from StandardTagOrder should *always* be output, even if empty
            var alwaysOutputTags = new HashSet<string>(StandardTagOrder.Take(10), StringComparer.OrdinalIgnoreCase); // Assumes Event to Vulnerable

            foreach (string tagNameInOrder in StandardTagOrder)
            {
                bool processedAndPrinted = false; // Flag to see if a handler printed the tag

                if (tagNameInOrder.Equals("Dealer", StringComparison.OrdinalIgnoreCase))
                {
                    var dealerTagPair = effectiveGame.Tags.FirstOrDefault(t => t.Name.Equals("Dealer", StringComparison.OrdinalIgnoreCase));
                    if (effectiveGame.Dealer != PbnPlayer.Unknown)
                    {
                        appendTag("Dealer", effectiveGame.Dealer.ToChar().ToString(), dealerTagPair?.Comment);
                        processedAndPrinted = true;
                    }
                    // If Dealer is Unknown, it will be handled by the generic logic below if "Dealer" is in alwaysOutputTags
                }
                else if (tagNameInOrder.Equals("Vulnerable", StringComparison.OrdinalIgnoreCase))
                {
                    var vulTagPair = effectiveGame.Tags.FirstOrDefault(t => t.Name.Equals("Vulnerable", StringComparison.OrdinalIgnoreCase));
                    if (effectiveGame.Vulnerable != PbnVulnerability.Unknown)
                    {
                        appendTag("Vulnerable", effectiveGame.Vulnerable.ToPbnString(), vulTagPair?.Comment);
                        processedAndPrinted = true;
                    }
                    // If Vulnerable is Unknown, it will be handled by the generic logic below if "Vulnerable" is in alwaysOutputTags
                }
                else if (tagNameInOrder.Equals("Deal", StringComparison.OrdinalIgnoreCase))
                {
                    if (effectiveGame.Deal != null)
                    {
                        var dealTagPair = effectiveGame.Tags.FirstOrDefault(t => t.Name.Equals("Deal", StringComparison.OrdinalIgnoreCase));
                        // Use Deal.ToString() as it already produces the PBN deal string
                        appendTag("Deal", effectiveGame.Deal.ToString(), dealTagPair?.Comment ?? effectiveGame.Deal.Comment);
                        processedAndPrinted = true;
                    }
                }
                else if (tagNameInOrder.Equals("Auction", StringComparison.OrdinalIgnoreCase))
                {
                    if (effectiveGame.Auction != null)
                    {
                        var auctionTagPair = effectiveGame.Tags.FirstOrDefault(t => t.Name.Equals("Auction", StringComparison.OrdinalIgnoreCase));
                        appendTag("Auction", effectiveGame.Auction.Dealer.ToChar().ToString(), auctionTagPair?.Comment);
                        processedAndPrinted = true; // Mark as processed for the tag line

                        if (effectiveGame.Auction.Bids.Any())
                        {
                            int annotationnumber = 1;
                            var explainedBids = new List<(PbnBid Bid, int AnnotationIndex)>();

                            for (int i = 0; i < effectiveGame.Auction.Bids.Count; i++)
                            {
                                if (!string.IsNullOrWhiteSpace(effectiveGame.Auction.Bids[i].Explanation))
                                {
                                    sb.Append($"{effectiveGame.Auction.Bids[i].Bid} ={annotationnumber}=");
                                    explainedBids.Add((effectiveGame.Auction.Bids[i], annotationnumber));
                                    annotationnumber++;
                                } else
                                {
                                    sb.Append(effectiveGame.Auction.Bids[i].Bid);
                                }
                                if ((i + 1) % 4 == 0 && i < effectiveGame.Auction.Bids.Count - 1)
                                {
                                    sb.AppendLine();
                                }
                                else if (i < effectiveGame.Auction.Bids.Count - 1)
                                {
                                    sb.Append(" ");
                                }
                            }
                            sb.AppendLine();

                            // --- Step 3: Format the [Note] tags ---
                            // Now, iterate through the list of explained bids we collected earlier.
                            foreach (var explainedBid in explainedBids)
                            {
                                // Format as [Note "Index:Explanation"]. Artificial calls are
                                // marked with the BEN-compatible "*" prefix on the note so the
                                // artificial flag survives the PBN round-trip (mirrors how BEN
                                // flags its own artificial calls; see PbnBid.IsAlerted).
                                string noteText = explainedBid.Bid.Explanation ?? "";
                                if (explainedBid.Bid.IsAlerted
                                    && !noteText.TrimStart().StartsWith(Abra.Pbn.PbnBid.ArtificialNoteMarker, StringComparison.Ordinal))
                                {
                                    noteText = Abra.Pbn.PbnBid.ArtificialNoteMarker + " " + noteText;
                                }
                                sb.AppendLine($"[Note \"{explainedBid.AnnotationIndex}:{noteText}\"]");
                            }
                            // Mark "Note" as printed so the Common-Optional and Remaining-Tags
                            // passes below don't re-emit any [Note ...] entries that are still
                            // present in effectiveGame.Tags from the parse step. (Without this,
                            // the Common-Optional pass picks up the first Note via FirstOrDefault
                            // and prints a duplicate "Note 1" later in the file.)
                            if (explainedBids.Count > 0)
                                printedTagNames.Add("Note");
                        }
                        // Logic for auction annotations (numeric descriptions) would go here
                    }
                }
                else if (tagNameInOrder.Equals("Play", StringComparison.OrdinalIgnoreCase))
                {
                    // A passed-out board has no play (PBN 3.4.14). Checked here rather than left to
                    // OpeningLeadPlayer.
                    if (effectiveGame.IsPassedOut)
                    {
                        // Suppress a stale [Play] tag in Tags too, in the later passes as well.
                        processedAndPrinted = true;
                        printedTagNames.Add("Play");
                    }
                    else if (effectiveGame.Play != null && effectiveGame.Play.OpeningLeadPlayer != PbnPlayer.Unknown)
                    {
                        var playTagPair = effectiveGame.Tags.FirstOrDefault(t => t.Name.Equals("Play", StringComparison.OrdinalIgnoreCase));
                        appendTag("Play", effectiveGame.Play.OpeningLeadPlayer.ToChar().ToString(), playTagPair?.Comment ?? effectiveGame.Play.Comment);
                        processedAndPrinted = true; // Mark as processed for the tag line

                        if (effectiveGame.Play.Tricks.Any())
                        {
                            // PBN standard: columns are fixed as opening leader, then clockwise.
                            var columnPlayers = new PbnPlayer[4];
                            var col0 = effectiveGame.Play.OpeningLeadPlayer;
                            for (int c = 0; c < 4; c++)
                            {
                                columnPlayers[c] = col0;
                                col0 = col0.GetNextPlayer();
                            }

                            foreach (PbnTrick trick in effectiveGame.Play.Tricks)
                            {
                                if (trick.PlayedCards.Count > 0)
                                {
                                    // Build lookup: player -> played card
                                    var byPlayer = new Dictionary<PbnPlayer, PbnPlayedCard>();
                                    foreach (var pc in trick.PlayedCards)
                                        byPlayer[pc.Player] = pc;

                                    // Output in fixed column order
                                    for (int c = 0; c < 4; c++)
                                    {
                                        if (c > 0) sb.Append(' ');
                                        if (byPlayer.TryGetValue(columnPlayers[c], out var playedCard))
                                        {
                                            sb.Append(playedCard.Card.ToPbnString());
                                            if (!string.IsNullOrEmpty(playedCard.SuffixAnnotation))
                                                sb.Append(playedCard.SuffixAnnotation);
                                        }
                                        else
                                        {
                                            sb.Append('-');
                                        }
                                    }
                                    if (!string.IsNullOrEmpty(trick.Comment))
                                    {
                                        sb.Append(" ").Append(PbnTagPair.FormatPbnComment(trick.Comment));
                                    }
                                    sb.AppendLine();
                                }
                            }
                        }
                    }
                }

                // General tag handling if not specially processed OR if it needs to be forced empty
                if (!processedAndPrinted)
                {
                    PbnTagPair? tag = effectiveGame.Tags.FirstOrDefault(t => t.Name.Equals(tagNameInOrder, StringComparison.OrdinalIgnoreCase));
                    if (tag != null) // If the tag exists in the game's tag list
                    {
                        appendTag(tag.Name, tag.Value, tag.Comment);
                    }
                    // If the tag was NOT found in game.Tags, but it's one we should always output (even if empty)
                    else if (alwaysOutputTags.Contains(tagNameInOrder))
                    {
                        appendTag(tagNameInOrder, string.Empty, null);
                    }
                }
            }

            // --- 2. Print Common Optional Tags (if they exist and haven't been printed) ---
            foreach (string commonTagName in CommonOptionalTags)
            {
                if (printedTagNames.Contains(commonTagName)) continue; // Already printed by standard order logic
                PbnTagPair? tag = effectiveGame.Tags.FirstOrDefault(t => t.Name.Equals(commonTagName, StringComparison.OrdinalIgnoreCase));
                if (tag != null)
                {
                    appendTag(tag.Name, tag.Value, tag.Comment);
                }
            }

            // --- 3. Print any remaining tags not yet covered ---
            foreach (var tag in effectiveGame.Tags)
            {
                if (!printedTagNames.Contains(tag.Name)) // Check if not already printed
                {
                    appendTag(tag.Name, tag.Value, tag.Comment);
                }
            }

            // --- 4. Format General Comments ---
            if (effectiveGame.GeneralComments != null)
            {
                foreach (string comment in effectiveGame.GeneralComments)
                {
                    if (!string.IsNullOrWhiteSpace(comment))
                    {
                        sb.AppendLine(PbnTagPair.FormatPbnComment(comment));
                    }
                }
            }

            // Normalize line endings to \r\n -- content strings (bid explanations,
            // error messages) may contain bare \n, causing mixed line endings.
            var result = sb.ToString().TrimEnd('\r', '\n');
            return result.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
        }
    }
}