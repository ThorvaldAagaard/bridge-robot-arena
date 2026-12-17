using System.Text;
using System.Text.RegularExpressions;

namespace Abra.Pbn
{
    public class PbnFacitScoreTable
    {
        // Key: Contract string (e.g., "2NT", "2H", "4SXX")
        // Value: Score (integer)
        private readonly Dictionary<string, int> _scoreLookup = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);

        public string OriginalCommentString { get; }

        public PbnFacitScoreTable(string facitCommentString)
        {
            OriginalCommentString = facitCommentString ?? string.Empty;
            ParseFacitString(OriginalCommentString);
        }

        private void ParseFacitString(string facitString)
        {
            if (string.IsNullOrWhiteSpace(facitString))
                return;

            // Remove potential surrounding {} and trim
            string content = facitString.Trim();
            if (content.StartsWith("{") && content.EndsWith("}"))
            {
                content = content.Substring(1, content.Length - 2).Trim();
            }

            // Regex to find pairs like "2N 10", "2h 7", "4SXX 1200"
            // (\S+)       : Group 1, captures the contract string (non-whitespace)
            // \s+         : One or more whitespace characters
            // (-?\d+)     : Group 2, captures the score (integer, possibly negative)
            var entryRegex = new Regex(@"(\S+)\s+(-?\d+)", RegexOptions.IgnoreCase);
            MatchCollection matches = entryRegex.Matches(content);

            foreach (Match match in matches)
            {
                if (match.Groups.Count == 3)
                {
                    string contract = match.Groups[1].Value.ToUpperInvariant(); // Canonicalize contract
                    if (int.TryParse(match.Groups[2].Value, out int score))
                    {
                        // Handle potential "N" vs "NT" for No Trump
                        if (contract.EndsWith("N"))
                        {
                            contract = contract.Substring(0, contract.Length - 1) + "NT";
                        }
                        _scoreLookup[contract] = score;
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine($"Warning: Could not parse score for entry '{match.Value}' in facit string.");
                    }
                }
            }
        }

        /// <summary>
        /// Gets the facit score for a given contract.
        /// </summary>
        /// <param name="level">The contract level (1-7).</param>
        /// <param name="denomination">The contract denomination (suit or NT).</param>
        /// <param name="doubled">Is the contract doubled? (Not typically part of this simple facit format)</param>
        /// <param name="redoubled">Is the contract redoubled? (Not typically part of this simple facit format)</param>
        /// <returns>The score if found, otherwise null.</returns>
        public int? GetScore(int level, PbnSuit denomination, bool doubled = false, bool redoubled = false)
        {
            if (level < 1 || level > 7) return null;

            string denStr = denomination switch
            {
                PbnSuit.Clubs => "C",
                PbnSuit.Diamonds => "D",
                PbnSuit.Hearts => "H",
                PbnSuit.Spades => "S",
                _ => "NT" // Assuming PbnSuit.Unknown or a dedicated PbnSuit.NoTrump means NT
            };

            string contractKey = $"{level}{denStr}";

            // This simple facit format doesn't include doubled/redoubled.
            // If it did, the key would need to include X or XX.
            // Example: "4HX" for 4 Hearts Doubled.
            if (redoubled) contractKey += "XX";
            else if (doubled) contractKey += "X";


            if (_scoreLookup.TryGetValue(contractKey.ToUpperInvariant(), out int score))
            {
                return score;
            }
            return null;
        }

        // Inside your ScoreProvider class
        private bool TryGetScoreForContract(string contractKey, string declarer, out int score)
        {
            // 1. Try to find the score for the contract directly (e.g., "3D")
            if (_scoreLookup.TryGetValue(contractKey, out score))
            {
                return true;
            }

            // 2. If that fails, try with the declarer prefix (e.g., "N3D")
            if (_scoreLookup.TryGetValue(declarer + contractKey, out score))
            {
                return true;
            }

            // 3. If both fail, return false.
            score = 0;
            return false;
        }

        /// <summary>
        /// Gets the facit score for a given contract string (e.g., "2NT", "4H").
        /// </summary>
        /// <param name="contractString">The contract string.</param>
        /// <returns>The score if found, otherwise null.</returns>
        public int GetScore(string declarer, string contractString)
        {
            if (string.IsNullOrWhiteSpace(contractString)) return 0;

            string key = contractString.ToUpperInvariant();
            // Canonicalize NT representation if input uses "N"
            if (key.EndsWith("N") && !key.EndsWith("NT"))
            {
                key = key.Substring(0, key.Length - 1) + "NT";
            }

            // --- 2. Try to find a score for the original contract ---
            if (TryGetScoreForContract(key, declarer, out int score))
            {
                return score; // Success! Return immediately.
            }

            // --- 2. Try to find a score for the original contract ---
            if (TryGetScoreForContract(key, declarer + key, out int score2))
            {
                return score2; // Success! Return immediately.
            }

            // --- 3. If not found, check for and loop through adjustments ---
            if (_contractAdjustments.TryGetValue(key, out string[]? alternatives) && alternatives != null)
            {
                foreach (string alternativeKey in alternatives)
                {
                    // Use the same helper for each alternative.
                    if (TryGetScoreForContract(alternativeKey, declarer, out int alternativeScore))
                    {
                        // Found a valid fallback score, return it and stop searching.
                        return alternativeScore;
                    }
                }
            }

            return 0;
        }

        // --- NEW: The adjustment/fallback rules ---
        private static readonly Dictionary<string, string[]> _contractAdjustments = new Dictionary<string, string[]>
    {
        { "1C", new[] { "2C", "3C", "4C" } },
        { "1D", new[] { "2D", "3D", "4D" } },
        { "1H", new[] { "2H", "3H" } },
        { "1S", new[] { "2S", "3S" } },
        { "1NT", new[] { "2NT" } }, // Use the canonical "NT" form
        { "2C", new[] { "3C", "4C" } },
        { "2D", new[] { "3D", "4D" } },
        { "2H", new[] { "3H" } },
        { "2S", new[] { "3S" } },
        { "3C", new[] { "4C" } },
        { "3D", new[] { "4D" } },
        { "3NT", new[] { "4NT", "5NT" } },
        { "4H", new[] { "5H" } },
        { "4S", new[] { "5S" } },
        { "4NT", new[] { "5NT" } }
        // Note: No need to add entries like "5H" as they have no higher fallbacks.
    };

        /// <summary>
        /// Gets all contract-score pairs.
        /// </summary>
        public IReadOnlyDictionary<string, int> GetAllScores()
        {
            return _scoreLookup;
        }

        public override string ToString()
        {
            // Reconstruct the comment string format if needed for output,
            // or just return the original. For simplicity, return original.
            return string.IsNullOrWhiteSpace(OriginalCommentString) ? "{}" : OriginalCommentString;
        }
        private static string GetPbnSuitSymbolForFacit(PbnSuit? suit, string level)
        {
            if (!suit.HasValue) return "N"; // For NT, often just N is used with level e.g. 2N

            return suit.Value switch
            {
                PbnSuit.Spades => "\\s",
                PbnSuit.Hearts => "\\h",
                PbnSuit.Diamonds => "\\d",
                PbnSuit.Clubs => "\\c",
                _ => "?" // Should not happen if PbnSuit is valid
            };
        }
        /// <summary>
        /// Formats the facit score table and related information into the custom PBN comment block
        /// as shown in the provided image.
        /// </summary>
        /// <param name="facitScores">The PbnFacitScoreTable containing contract-score pairs.</param>
        /// <param name="actualScoreForBoard">The "Facit Score" for the current board.</param>
        /// <param name="runningFacitTotal">The "Running Score" total.</param>
        /// <param name="leadingNewlines">Number of newlines before 'Score Table:'. Python used max(0,9-auctionlines).</param>
        /// <param name="trailingNewlinesInTable">Number of newlines after the last score entry. Python used 12 - (len(elements)//2).</param>
        /// <returns>A formatted string for the PBN comment block.</returns>
        public string FormatFacitCommentBlock(
            int? actualScoreForBoard,
            int? runningFacitTotal,
            int leadingNewlines = 4,         // Default based on image: {\n\n\n\nScore Table:
            int trailingNewlinesInTable = 4) // Default based on image for padding after scores
        {

            StringBuilder sb = new StringBuilder();
            sb.Append("{");

            for (int i = 0; i < leadingNewlines; i++)
            {
                sb.Append("\\n"); // Using literal \n as per image output
            }
            sb.Append("Score Table:");
            sb.Append("\\n");

            // The image shows the score entries starting on the *next visual line* but connected with \n within the string
            // Example "2N 10\n 1N 8" implies the string itself contains "\n " between entries.
            // However, if the output is meant for a tool that *interprets* \n as a newline,
            // then the entries should be formatted with actual newlines in the string builder.
            // Given the "\n\n\n\n" at the start, it seems these are literal \n characters in the output string.

            // Get scores and order them: Score DESC, then by contract string ASC for tie-breaking
            var orderedScores = GetAllScores().ToList();

            if (orderedScores.Any())
            {
                // --- 1. PRE-CALCULATION FOR ALIGNMENT ---
                // First, format all display strings and find the maximum widths.
                var formattedEntries = new List<(string contract, string score)>();
                const int contractColumnWidth = 8; // Total width for the indented contract + padding
                const int scoreColumnWidth = 4;    // A fixed width for the score column, as you requested

                StringBuilder scoreEntriesLine = new StringBuilder();
                for (int i = 0; i < orderedScores.Count; i++)
                {
                    var kvp = orderedScores[i];
                    string originalContractKey = kvp.Key;
                    string scoreStr = kvp.Value.ToString();

                    // Format the contract string for display (e.g., "2H" -> "2\h")
                    string displayContract = FormatDisplayContract(originalContractKey);

                    // Start each line with the one-space indent.
                    string indentedContract = " " + displayContract;

                    // Calculate padding needed to fill the contract column.
                    int renderedWidthWithIndent = 1 + originalContractKey.Length;
                    int spacesToPad = contractColumnWidth - renderedWidthWithIndent;

                    if (spacesToPad < 1) spacesToPad = 1;

                    // --- APPEND THE ALIGNED LINE ---
                    scoreEntriesLine.Append(indentedContract);
                    scoreEntriesLine.Append(new string(' ', spacesToPad));
                    scoreEntriesLine.Append(scoreStr.PadLeft(scoreColumnWidth)); // Use the fixed width

                    if (i < orderedScores.Count - 1)
                    {
                        scoreEntriesLine.Append("\\n");
                    }
                }
                sb.Append(scoreEntriesLine.ToString());
            }

            for (int i = 0; i < trailingNewlinesInTable; i++)
            {
                sb.Append("\\n");
            }

            if (actualScoreForBoard.HasValue)
            {
                // Ensure these lines also use literal \n if that's the desired output style
                sb.Append("\\nFacit Score: "); // Add \n before if it's meant to be on a new line
                sb.Append(actualScoreForBoard.Value.ToString());
            }
            if (runningFacitTotal.HasValue)
            {
                sb.Append("\\nRunning Score: ");
                sb.Append(runningFacitTotal.Value.ToString());
            }

            sb.Append("\\n}"); // One \n before the final brace as per typical PBN comments
            return sb.ToString();
        }
        /// <summary>
        /// Private helper to contain the contract display formatting logic.
        /// </summary>
        private string FormatDisplayContract(string contractStr)
        {
            var contractRegex = new Regex(@"^([NESW])?(\d)([CDHS]|NT)(X{1,2})?$", RegexOptions.IgnoreCase);
            Match match = contractRegex.Match(contractStr);

            if (match.Success)
            {
                string declarer = match.Groups[1].Value;
                string level = match.Groups[2].Value;
                string den = match.Groups[3].Value;
                string dbl = match.Groups[4].Value;

                string suitSymbol;
                if (den.Equals("NT", StringComparison.OrdinalIgnoreCase))
                {
                    suitSymbol = "NT";
                }
                else
                {
                    PbnSuit suit = PbnSuitExtensions.FromChar(den[0]);
                    suitSymbol = GetPbnSuitSymbolForFacit(suit, level);
                }

                return $"{declarer}{level}{suitSymbol}{dbl}";
            }

            return contractStr; // Fallback for non-standard contracts
        }
    }
}
