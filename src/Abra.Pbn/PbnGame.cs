namespace Abra.Pbn
{

    public record PbnGame
    {
        public List<PbnTagPair> Tags { get; set; } = new List<PbnTagPair>();
        public PbnDeal? Deal { get; set; }
        public PbnPlayer Dealer { get; set; } = PbnPlayer.Unknown;
        public PbnVulnerability Vulnerable { get; set; } = PbnVulnerability.Unknown;
        public List<string> GeneralComments { get; set; } = new List<string>();
        public PbnAuction? Auction { get; set; }
        public PbnPlay? Play { get; set; }
        public PbnGame Copy()
        {
            return new PbnGame
            {
                // Value types (Enums) are copied automatically
                Dealer = this.Dealer,
                Vulnerable = this.Vulnerable,

                // Board number: descriptive metadata, but needed for provenance -- a
                // missing-context recorded while DealFinder replays the auction on a copied
                // game must still name the board it came from (else it logs "Board: ?").
                Board = this.Board,

                // Deep Copy of Tags
                // Critical: Since threads modify Tags (e.g. North/South system names), 
                // each thread needs its own independent List AND independent TagPair objects.
                // TableRows travels with the tag: a *Table tag's data lives there, not in Value,
                // so a copy that drops it loses the whole table (and with it the deal's
                // double-dummy results, which is what [OptimumResultTable] carries).
                Tags = this.Tags.Select(t => new PbnTagPair
                {
                    Name = t.Name,
                    Value = t.Value,
                    TableRows = t.TableRows?.ToList()
                }).ToList(),

                // Deep Copy of Comments
                // GeneralComments = new List<string>(this.GeneralComments),

                // Shared References (Read-Only or Overwritten)
                // Deal: Treated as immutable input. Safe to share reference if not modified.
                Deal = this.Deal,

                // Auction: Preserve the original auction for engines that need context (e.g., BEN)
                Auction = this.Auction,
                // Play: The simulation creates new instances of these,
                // so sharing the initial reference (or null) is fine.
                // Play = this.Play,
                FacitScores = this.FacitScores
            };
        }

        public List<PbnCard> GetLegalCards()
        {
            return new List<PbnCard>();
        }
        public bool IsDeclarerVulnerable()
        {
            // This property checks if the declarer is vulnerable based on the game's vulnerability settings.
            PbnPlayerExtensions.TryParse(Declarer, out PbnPlayer _declarer);
            if (Vulnerable == PbnVulnerability.Unknown || Vulnerable == PbnVulnerability.None)
                return false;
            if (Vulnerable == PbnVulnerability.All)
                return true;
            // Vul side is set by the side the DECLARER is on, not by who dealt.
            // Previously this read `Dealer == PbnPlayer.S/.W` for the S/W cases,
            // which under-detected vul on board 3 (Vul=EW, Declarer=W, Dealer=S):
            // the EW branch checked Dealer==W (false) and returned false, so
            // 5HX vul making was scored as NV +650 instead of vul +850.
            if (Vulnerable == PbnVulnerability.NS && (_declarer == PbnPlayer.N || _declarer == PbnPlayer.S))
                return true;
            if (Vulnerable == PbnVulnerability.EW && (_declarer == PbnPlayer.E || _declarer == PbnPlayer.W))
                return true;
            return false;
        }
        public PbnFacitScoreTable? FacitScores { get; set; }
        public PbnHand? GetHandForPlayer(PbnPlayer player) => Deal?.Hands != null && Deal.Hands.TryGetValue(player, out PbnHand? hand) ? hand : null;
        public string? GetTagValue(string tagName) => Tags.FirstOrDefault(t => t.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase))?.Value;
        public PbnTagPair? GetTag(string tagName) => Tags.LastOrDefault(t => t.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase));
        public void ProcessAndSetVulnerability()
        {
            string? vulString = GetTagValue(PbnTagId.Vulnerable);
            if (IsValidVulnerability(vulString)) Vulnerable = CanonicalizeVulnerability(vulString!);
            else if (!string.IsNullOrWhiteSpace(vulString))
            {
                Console.WriteLine($"Warning: Invalid vulnerability string '{vulString}'.");
                Vulnerable = PbnVulnerability.Unknown;
            }
        }
        // One list of spellings, PbnVulnerabilityExtensions.FromString. This used to keep its own
        // copy, which had drifted: "N-S"/"E-W" (accepted there) and "NorthSouth"/"EastWest" (written
        // by some exporters) were refused here and the board's vulnerability became Unknown.
        private static bool IsValidVulnerability(string? vul) => PbnVulnerabilityExtensions.FromString(vul ?? "") != PbnVulnerability.Unknown;
        private static PbnVulnerability CanonicalizeVulnerability(string vulString) => PbnVulnerabilityExtensions.FromString(vulString);
        public string? GetTagValue(string tagName, string? defaultValue = null) => Tags.FirstOrDefault(t => t.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase))?.Value ?? defaultValue;

        /// <summary>
        /// True when the board was passed out: <c>[Contract "Pass"]</c>, or a finished auction
        /// with no contract bid in it. PBN 3.4.14 spells a passed-out board <c>[Contract "Pass"]</c>,
        /// and such a board has no play, so no <c>[Play]</c> section.
        /// </summary>
        public bool IsPassedOut
        {
            get
            {
                if (string.Equals(GetTagValue(PbnTagId.Contract)?.Trim(), "Pass", StringComparison.OrdinalIgnoreCase))
                    return true;
                var bids = Auction?.Bids;
                return bids != null && bids.Count >= 4
                    && Auction!.CheckIfAuctionHasEnded()
                    && !bids.Any(PbnAuction.IsContractBid);
            }
        }

        public void UpdateContractAndDeclarerFromAuction()

        {
            try {
                //Console.WriteLine($"Auction: {Auction}, Ended: {Auction?.CheckIfAuctionHasEnded()}");

                Tags.RemoveAll(t => t.Name.Equals(PbnTagId.Contract, StringComparison.OrdinalIgnoreCase) || t.Name.Equals(PbnTagId.Declarer, StringComparison.OrdinalIgnoreCase));


                if (Auction == null || !Auction.CheckIfAuctionHasEnded()) return;
                PbnContract? finalContract = Auction.DetermineFinalContract();
                if (finalContract != null && !finalContract.IsPassedOut)
                {
                    string contractString = finalContract.ToString();
                    Tags.Add(new PbnTagPair { Name = PbnTagId.Contract, Value = contractString });
                    Tags.Add(new PbnTagPair { Name = PbnTagId.Declarer, Value = finalContract.Declarer.ToChar().ToString() });
                }
                else if (finalContract != null && finalContract.IsPassedOut)
                {
                    Tags.Add(new PbnTagPair { Name = PbnTagId.Contract, Value = "Pass" });
                    Tags.Add(new PbnTagPair { Name = PbnTagId.Declarer, Value = "" });
                }
            }
            catch (Exception ex) 
            { 
                Console.WriteLine($"Error updating contract and declarer from auction: {ex.Message}");

            }

        }

        // These properties get and set their values directly into the Tags list.
        public string? North
        {
            get => GetTagValue(PbnTagId.North);
            set => SetTagValue(PbnTagId.North, value);
        }

        public string? South
        {
            get => GetTagValue(PbnTagId.South);
            set => SetTagValue(PbnTagId.South, value);
        }

        public string? East
        {
            get => GetTagValue(PbnTagId.East);
            set => SetTagValue(PbnTagId.East, value);
        }

        public string? West
        {
            get => GetTagValue(PbnTagId.West);
            set => SetTagValue(PbnTagId.West, value);
        }

        // You can add more for other critical tags like Event, Site, Date, etc.
        public string? Event
        {
            get => GetTagValue(PbnTagId.Event);
            set => SetTagValue(PbnTagId.Event, value);
        }

        public string? Contract
        {
            get => GetTagValue(PbnTagId.Contract);
            set => SetTagValue(PbnTagId.Contract, value);
        }

        public string? Result
        {
            get => GetTagValue(PbnTagId.Result);
            set => SetTagValue(PbnTagId.Result, value);
        }
        public string? Declarer
        {
            get => GetTagValue(PbnTagId.Declarer);
            set => SetTagValue(PbnTagId.Declarer, value);
        }
        public string? Board
        {
            get => GetTagValue(PbnTagId.Board);
            set => SetTagValue(PbnTagId.Board, value);
        }

        /// <summary>Raw [OptimumScore "EW 620"] tag value (par score, sided). Null when absent.</summary>
        public string? OptimumScore
        {
            get => GetTagValue(PbnTagId.OptimumScore);
            set => SetTagValue(PbnTagId.OptimumScore, value);
        }

        /// <summary>Raw [ParContract "EW 4H="] tag value. Null when absent.</summary>
        public string? ParContract
        {
            get => GetTagValue(PbnTagId.ParContract);
            set => SetTagValue(PbnTagId.ParContract, value);
        }

        /// <summary>
        /// The [ParContract] tag parsed. Empty when the tag is absent or unreadable; a tag may
        /// legitimately name more than one par contract, so this is a list.
        /// </summary>
        public List<PbnParContract> GetParContracts() => PbnParContract.ParseAll(ParContract);

        /// <summary>
        /// The deal's full double-dummy table from <c>[OptimumResultTable]</c> -- tricks for every
        /// (declarer, denomination) pair -- or null when the board carries no such tag.
        ///
        /// <para>This is the table a generator computes on its way to <c>[ParContract]</c> /
        /// <c>[OptimumScore]</c> and normally discards. Where it survives, nothing needs to solve
        /// the deal again: the trick count for any contract is a lookup. Rows that do not read as
        /// "&lt;seat&gt; &lt;denomination&gt; &lt;tricks&gt;" are skipped rather than failing the
        /// board -- a partial table is still worth having, and column order is taken from the tag
        /// value so a file that writes the columns the other way round still works.</para>
        /// </summary>
        public IReadOnlyDictionary<(PbnPlayer Declarer, PbnSuit Denomination), int>? GetOptimumResultTable()
        {
            var tag = Tags.FirstOrDefault(t => t.Name.Equals("OptimumResultTable", StringComparison.OrdinalIgnoreCase));
            if (tag?.TableRows == null || tag.TableRows.Count == 0) return null;

            // The tag value names the columns, e.g. "Declarer;DenominationR;ResultR".
            // The spec separates the column names with ';', but real generators write them
            // SPACE-separated -- BBA does, and that is the form TrainingDeals.pbn carries
            // ([OptimumResultTable "Declarer Denomination Result"]) -- so both are accepted.
            // A column's width/alignment suffix contains neither separator, so nothing
            // legitimate is split apart here.
            string[] cols = tag.Value.Split(new[] { ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            int declarerCol = -1, denomCol = -1, resultCol = -1;
            for (int i = 0; i < cols.Length; i++)
            {
                // A column may carry a width/alignment suffix -- "Denomination\2R" -- so the name
                // is the leading letters, whatever punctuation follows. Taken this way rather than
                // by splitting on the backslash so an unfamiliar suffix cannot make a whole table
                // unreadable.
                string name = new string(cols[i].Trim().TakeWhile(char.IsLetter).ToArray());
                if (name.Equals("Declarer", StringComparison.OrdinalIgnoreCase)) declarerCol = i;
                else if (name.Equals("Denomination", StringComparison.OrdinalIgnoreCase)) denomCol = i;
                else if (name.Equals("Result", StringComparison.OrdinalIgnoreCase)) resultCol = i;
            }
            if (declarerCol < 0 || denomCol < 0 || resultCol < 0) return null;

            var table = new Dictionary<(PbnPlayer, PbnSuit), int>();
            foreach (string row in tag.TableRows)
            {
                string[] f = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (f.Length <= Math.Max(declarerCol, Math.Max(denomCol, resultCol))) continue;
                if (!PbnPlayerExtensions.TryParse(f[declarerCol], out PbnPlayer declarer)) continue;
                PbnSuit denom = f[denomCol].ToUpperInvariant() switch
                {
                    "S" => PbnSuit.Spades,
                    "H" => PbnSuit.Hearts,
                    "D" => PbnSuit.Diamonds,
                    "C" => PbnSuit.Clubs,
                    "NT" or "N" => PbnSuit.NoTrump,
                    _ => PbnSuit.Unknown
                };
                if (denom == PbnSuit.Unknown) continue;
                if (!int.TryParse(f[resultCol], out int tricks) || tricks < 0 || tricks > 13) continue;
                table[(declarer, denom)] = tricks;
            }
            return table.Count > 0 ? table : null;
        }

        /// <summary>The [OptimumScore] tag parsed, or null when absent or unreadable.</summary>
        public PbnOptimumScore? GetOptimumScore()
            => PbnOptimumScore.TryParse(OptimumScore, out PbnOptimumScore? parsed) ? parsed : null;

        /// <summary>
        /// Removes all tags with the name "Note" from the Tags list.
        /// </summary>
        public void ClearTag(string tagname)
        {
            // Use the RemoveAll method with a lambda expression to find the tags to remove.
            // This is efficient and concise.
            Tags.RemoveAll(tag => tag.Name.Equals(tagname, StringComparison.OrdinalIgnoreCase));
        }

        // --- NEW: Add a helper method for setting values ---
        public void SetTagValue(string tagName, string? value)
        {
            // Find an existing tag with the same name.
            var existingTag = Tags.FirstOrDefault(t => t.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase));

            if (existingTag != null)
            {
                // If the tag exists, update its value.
                existingTag.Value = value ?? "";
            }
            else
            {
                // If the tag doesn't exist, add a new one.
                Tags.Add(new PbnTagPair { Name = tagName, Value = value ?? "" });
            }
        }
        // Add this method inside your public record PbnGame { ... }

        /// <summary>
        /// Creates a human-readable summary of the game, including deal, auction, and play.
        /// </summary>
        /// <returns>A formatted string representing the key aspects of the game.</returns>
        public override string ToString()
        {
            var sb = new System.Text.StringBuilder();

            // --- Board Information ---
            string? board = GetTagValue("Board", "N/A");
            string dealer = this.Dealer.ToString();
            string vulnerable = this.Vulnerable.ToString();
            sb.AppendLine($"Board: {board}, Dealer: {dealer}, Vulnerable: {vulnerable}");

            // --- The Deal ---
            if (Deal != null)
            {
                // Use a helper to format the deal nicely (implementation below)
                sb.AppendLine(FormatDealForConsole(Deal));
            }
            else
            {
                sb.AppendLine("Deal: Not specified.");
            }

            sb.AppendLine(); // Add a blank line for separation

            // --- Auction Summary ---
            if (Auction != null && Auction.Bids.Any())
            {
                sb.AppendLine("Auction:");
                sb.AppendLine("--------");
                sb.AppendLine(Auction.ToSpacedString()); // Assuming PbnAuction has a good ToString()
            }

            // --- Contract and Result ---
            string? contract = GetTagValue("Contract");
            string? declarer = GetTagValue("Declarer");
            string? result = GetTagValue("Result");
            if (!string.IsNullOrEmpty(contract))
            {
                sb.AppendLine();
                sb.AppendLine($"Contract: {contract} by {declarer}");
                if (!string.IsNullOrEmpty(result))
                {
                    sb.AppendLine($"Result: {result} tricks");
                }
            }

            // --- Play Summary ---
            if (Play != null && Play.Tricks.Any())
            {
                sb.AppendLine();
                sb.AppendLine("Play:");
                sb.AppendLine("-----");
                sb.AppendLine(Play.ToSpacedString()); // Assuming PbnPlay has a good ToString()
            }

            return sb.ToString();
        }

        /// <summary>
        /// A private helper method to format the PbnDeal in a console-friendly layout.
        /// </summary>
        private string FormatDealForConsole(PbnDeal deal)
        {
            var dealSb = new System.Text.StringBuilder();
            dealSb.AppendLine("Deal:");

            var northHand = deal.Hands.GetValueOrDefault(PbnPlayer.N)?.ToPbnHandString() ?? "...";
            var southHand = deal.Hands.GetValueOrDefault(PbnPlayer.S)?.ToPbnHandString() ?? "...";
            var eastHand = deal.Hands.GetValueOrDefault(PbnPlayer.E)?.ToPbnHandString() ?? "...";
            var westHand = deal.Hands.GetValueOrDefault(PbnPlayer.W)?.ToPbnHandString() ?? "...";

            // North
            dealSb.AppendLine($"      N: {northHand}");

            // West and East on the same line
            dealSb.AppendLine($"W: {westHand,-25} E: {eastHand}");

            // South
            dealSb.AppendLine($"      S: {southHand}");

            return dealSb.ToString();
        }
    }
    public static class PbnGameExtensions
    {
        public static bool HasTag(this List<PbnTagPair> tags, string tagName) => tags.Any(t => t.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase));
        public static string GetTagValue(this PbnGame game, string tagName, string defaultValue = "") => game.Tags.FirstOrDefault(t => t.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase))?.Value ?? defaultValue;
    }
}