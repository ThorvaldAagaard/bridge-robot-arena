using System.Numerics;

namespace Abra.Pbn
{
    public static class AuctionRoleExtensions
    {
        public static string ToRuleGroupName(this PbnAuction.AuctionRole role)
        {
            return role switch
            {
                PbnAuction.AuctionRole.Opening => "OpeningBids",
                PbnAuction.AuctionRole.Offensive => "OffensiveBidding",
                PbnAuction.AuctionRole.Defensive => "DefensiveBidding",
                PbnAuction.AuctionRole.DefensiveCompetitive => "DefensiveCompetitiveBidding",
                PbnAuction.AuctionRole.OffensiveCompetitive => "OffensiveCompetitiveBidding",
                _ => "UnknownGroup"
            };
        }
    }
    public partial class PbnAuction // Assuming PbnAuction is a class or record
    {
        public PbnPlayer Dealer { get; set; } = PbnPlayer.Unknown;
        public List<PbnBid> Bids { get; set; } = new List<PbnBid>();

        // --- THE FIX: Add a public, parameterless constructor for the JSON deserializer ---
        [System.Text.Json.Serialization.JsonConstructor] // Explicitly tell the serializer to use this
        public PbnAuction()
        {
            // This constructor can be empty. The serializer will create the object
            // and then set the properties from the JSON data.
        }
        public PbnAuction(PbnPlayer dealer = PbnPlayer.Unknown) { Dealer = dealer; Bids = new List<PbnBid>(); }
        public PbnAuction(PbnPlayer dealer, List<PbnBid> bids) : this(dealer) { Bids = bids ?? new List<PbnBid>(); }
        public PbnAuction(string actualAuctionString) : this() // Call default constructor
        {
            // Basic parsing, assuming StartingPlayer is set elsewhere or via a tag
            if (string.IsNullOrWhiteSpace(actualAuctionString)) return;
            List<string> bidsToParse = actualAuctionString.Split(new[] { '-', ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (string bidStr in bidsToParse)
            {
                var bid = new PbnBid(bidStr.Trim());
                if (bid.Type == PbnBidType.Unknown)
                {
                    throw new ArgumentException(
                        $"Invalid bid '{bidStr.Trim()}' in auction string '{actualAuctionString}'. " +
                        $"Expected a valid bid (e.g., 1C, 2H, 3N, P, X, XX) separated by dashes.");
                }
                Bids.Add(bid);
            }
        }
        /// <summary>
        /// Creates a shallow clone with the last bid replaced. Used for PX fallback:
        /// when no rules match "...X", try "...P" (or vice versa).
        /// </summary>
        public PbnAuction CloneWithLastBidReplaced(string replacementBid)
        {
            var clone = new PbnAuction(Dealer);
            for (int i = 0; i < Bids.Count - 1; i++)
                clone.Bids.Add(Bids[i]);
            clone.Bids.Add(new PbnBid(replacementBid));
            return clone;
        }

        // --- Modified AddBid methods ---

        /// <summary>
        /// Adds a bid to the auction after validating its legality.
        /// Throws IllegalBidException if the bid is not allowed.
        /// </summary>
        /// <param name="bidString">The bid string to add (e.g., "1C", "P", "X").</param>
        public void AddBid(string bidString)
        {
            if (string.IsNullOrWhiteSpace(bidString))
            {
                throw new ArgumentException("Bid string cannot be null or whitespace.", nameof(bidString));
            }

            PbnBid newPbnBid;
            try
            {
                newPbnBid = new PbnBid(bidString);
                if (newPbnBid.Type == PbnBidType.Unknown || newPbnBid.Type == PbnBidType.Placeholder)
                {
                    throw new IllegalBidException($"Bid string '{bidString}' is not a recognized PBN call.");
                }
            }
            catch (Exception ex) // Catch any parsing errors from PbnBid constructor
            {
                throw new IllegalBidException($"Bid string '{bidString}' could not be parsed: {ex.Message}", ex);
            }

            AddConstructedBid(newPbnBid); // Delegate to the version that takes PbnBid object
        }

        /// <summary>
        /// Adds a pre-constructed PbnBid object to the auction after validating its legality.
        /// Throws IllegalBidException if the bid is not allowed.
        /// </summary>
        /// <param name="bidToAdd">The PbnBid object to add.</param>
        public void AddConstructedBid(PbnBid bidToAdd)
        {
            if (bidToAdd == null)
            {
                throw new ArgumentNullException(nameof(bidToAdd));
            }
            if (this.IsAuctionOver) // <<< NEW: Check before even attempting CanMakeCall
            {
                // Allow "AP" only if it's THE bid that ends it, and it's not already over.
                // Or simply disallow any bid if IsAuctionOver is true.
                // For simplicity, if it's already marked over, no more bids.
                if (bidToAdd.Type != PbnBidType.AllPass) // Perhaps AP is special, but generally no.
                {
                    throw new IllegalBidException(
                       $"Illegal call '{bidToAdd.OriginalBidString}'. Auction has already ended. Current auction: [{this.ToString()}].");
                }
                // If allowing AP to be added to an already ended auction (e.g. by parser), specific logic needed.
                // For player-made bids, if IsAuctionOver is true, it's an error.
            }

            if (bidToAdd.Type == PbnBidType.Unknown || bidToAdd.Type == PbnBidType.Placeholder)
            {
                Bids.Add(bidToAdd);
                throw new IllegalBidException($"Bid '{bidToAdd.OriginalBidString}' is not a recognized PBN call type.");
                //IsAuctionOver = true;
                //return;
            }

            if (!CanMakeCall(bidToAdd))
            {
                string currentAuctionStr = this.ToString(); // Get current auction sequence
                //Console.WriteLine(                    $"Illegal call '{bidToAdd.OriginalBidString}'. Current auction: [{currentAuctionStr}].");
                throw new IllegalBidException(
                    $"Illegal call '{bidToAdd.OriginalBidString}'. Current auction: [{currentAuctionStr}].");
            }

            Bids.Add(bidToAdd);

            IsAuctionOver = CheckIfAuctionHasEnded();
        }

        public static bool IsContractBid(PbnBid bid) => bid != null && bid.Type == PbnBidType.Bid && bid.Level.HasValue;
        public PbnBid? GetLastContractBid() => Bids?.LastOrDefault(IsContractBid);
        public PbnBid? GetLastBid() => Bids?.LastOrDefault();
        public bool CanDouble()
        {
            if (Bids == null || Bids.Count == 0) return false;
            if (Bids.Last().Type == PbnBidType.AnyCall) return true;
            if (IsContractBid(Bids.Last())) return true;
            return Bids.Count >= 3 && IsContractBid(Bids[Bids.Count - 3]) && Bids[Bids.Count - 2].Type == PbnBidType.Pass && Bids[Bids.Count - 1].Type == PbnBidType.Pass;
        }
        public bool CanRedouble()
        {
            if (Bids == null || Bids.Count == 0) return false;
            if (Bids.Last().Type == PbnBidType.Double) return true;
            if (Bids.Last().Type == PbnBidType.AnyCall) return true;
            return Bids.Count >= 3 && Bids[Bids.Count - 3].Type == PbnBidType.Double && Bids[Bids.Count - 2].Type == PbnBidType.Pass && Bids[Bids.Count - 1].Type == PbnBidType.Pass;
        }
        public static int GetContractLevelStep(PbnBid contractBid) => !IsContractBid(contractBid) || !contractBid.Level.HasValue ? 0 : contractBid.Level.Value * 5 + (int)contractBid.Suit.ToDenominationRank();
        public static bool IsHigherContract(PbnBid thisContract, PbnBid otherContract) => 
            IsContractBid(thisContract) && 
            IsContractBid(otherContract) && 
            GetContractLevelStep(thisContract) > GetContractLevelStep(otherContract);
        public bool CanBidContract(PbnBid bidToMake) {
            if (!IsContractBid(bidToMake)) return false;
            PbnBid? currentContract = GetLastContractBid();
            return currentContract == null || IsHigherContract(bidToMake, currentContract); }
        // In PbnAuction.cs
        public bool CanMakeCall(PbnBid callToMake)
        {
            if (callToMake == null) return false;

            if (this.IsAuctionOver)
            {
                // Allow AP to be the *very last call that makes IsAuctionOver true*
                // But if IsAuctionOver is already true, no more calls.
                // This means PbnBidType.AllPass should not normally be "made" by a player
                // through this CanMakeCall validation, but rather set by the auction ending.
                return false; // Generally, no calls if auction is already marked as over.
            }

            // Pass is always legal if auction is not over
            if (callToMake.Type == PbnBidType.Pass) return true;
            if (callToMake.Type == PbnBidType.AnyCall) return true;
            if (callToMake.Type == PbnBidType.AllPass) return true; // AP as a call to end it

            return callToMake.Type switch
            {
                // PbnBidType.Pass handled above
                PbnBidType.Double => CanDouble(),
                PbnBidType.Redouble => CanRedouble(),
                PbnBidType.Bid => CanBidContract(callToMake),
                // PbnBidType.AllPass handled above
                _ => false, // Placeholder, Unknown
            };
        }
        public bool CanMakeCall(string callString) => CanMakeCall(PbnBid.FromEngine(callString));
        public PbnPlayer GetPlayerForBidIndex(int bidIndex)
        {
            if (Dealer == PbnPlayer.Unknown || bidIndex < 0 || bidIndex >= (Bids?.Count ?? 0)) return PbnPlayer.Unknown;
            PbnPlayer currentPlayer = Dealer;
            for (int i = 0; i < bidIndex; i++) currentPlayer = currentPlayer.GetNextPlayer();
            return currentPlayer;
        }
        /// <summary>
        /// True when <paramref name="player"/> is a PASSED HAND: they had a turn to OPEN and
        /// passed, i.e. every call up to and including that pass was a pass, so nobody had opened
        /// yet. Inference: limited, ~11-12 HCP max (they couldn't open).
        ///
        /// This is NOT the same as having DECLINED TO ACT -- a pass after an opponent opened,
        /// where an overcall or takeout double was available. Such a hand carries no HCP cap (it
        /// can be ~17 with no suitable action); its silence denies an overcall, not an opening.
        /// Hence the scan stops at the first non-pass call: passes made after the opening never
        /// make a passed hand.
        /// </summary>
        public bool IsPassedHand(PbnPlayer player)
        {
            if (player == PbnPlayer.Unknown || Bids == null) return false;
            for (int i = 0; i < Bids.Count; i++)
            {
                if (!Bids[i].IsPass()) return false; // the opening closes the could-have-opened window
                if (GetPlayerForBidIndex(i) == player) return true;
            }
            return false;
        }

        public bool IsAuctionOver { get; private set; } = false;
        public bool CheckIfAuctionHasEnded()
        {
            int bidCount = Bids?.Count ?? 0;
            if (bidCount == 0 || Bids == null) return false;
            if (Bids[bidCount - 1].Type == PbnBidType.AllPass) return true;
            if (bidCount < 4) return false;
            if (Bids.TakeLast(3).All(b => b.Type == PbnBidType.Pass)) return true;
            return false;
        }

        /// <summary>
        /// Validates an entire auction sequence from a string to determine if it's legal.
        /// </summary>
        /// <param name="auctionStr">The full auction string, e.g., "1H-P-1D-1N".</param>
        /// <param name="dealer">The dealer for this auction.</param>
        /// <returns>True if the entire sequence is legal, false otherwise.</returns>
        public static bool ValidateAuctionSequence(string auctionStr, PbnPlayer dealer)
        {
            if (string.IsNullOrWhiteSpace(auctionStr))
            {
                return true; // An empty auction is valid.
            }

            // Create a temporary auction object to simulate the bidding.
            var tempAuction = new PbnAuction(dealer);
            var tokens = auctionStr.Split(new[] { '-', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            //Console.WriteLine($"{auctionStr}");

            foreach (var token in tokens)
            {

                try
                {
                    // Use the existing AddBid logic, which contains all the validation rules.
                    // If any bid is illegal, it will throw an IllegalBidException.
                    tempAuction.AddBid(token);
                }
                catch (IllegalBidException)
                {
                    // An illegal bid was found in the sequence.
                    return false;
                }
            }

            // If we processed all bids without throwing an exception, the sequence is valid.
            return true;
        }
        /// <summary>
        /// Determines the current reigning contract at any point in the auction.
        /// It finds the last non-Pass/Double/Redouble bid and identifies the likely declarer.
        /// This method does NOT require the auction to be complete.
        /// </summary>
        /// <returns>The current PbnContract, or PbnContract.PassedOut() if no contract bids have been made.</returns>
        public PbnContract? GetCurrentContract()
        {
            if (Bids == null || !Bids.Any())
            {
                return PbnContract.PassedOut();
            }

            PbnBid? contractBid = null;
            bool isDoubled = false;
            bool isRedoubled = false;
            int contractBidIndex = -1;

            for (int i = Bids.Count - 1; i >= 0; i--)
            {
                if (IsContractBid(Bids[i]))
                {
                    contractBid = Bids[i];
                    contractBidIndex = i;
                    // Check subsequent calls for X or XX relevant to this contractBid
                    for (int j = contractBidIndex + 1; j < Bids.Count; j++)
                    {
                        PbnBid subsequentCall = Bids[j];
                        if (IsContractBid(subsequentCall)) { break; } // New contract supersedes, X/XX for *this* contractBid is now fixed

                        PbnPlayer contractBidder = GetPlayerForBidIndex(contractBidIndex);
                        PbnPlayer subsequentCaller = GetPlayerForBidIndex(j);
                        int contractBidderSideIndex = contractBidder.GetSeatIndex() % 2;
                        int subsequentCallerSideIndex = subsequentCaller.GetSeatIndex() % 2;

                        if (subsequentCall.Type == PbnBidType.Double)
                        {
                            if (contractBidderSideIndex != subsequentCallerSideIndex) // Opponent doubled
                            { isDoubled = true; isRedoubled = false; }
                        }
                        else if (subsequentCall.Type == PbnBidType.Redouble)
                        {
                            if (contractBidderSideIndex == subsequentCallerSideIndex && isDoubled) // Own side redoubled after opponent's double
                            { isRedoubled = true; }
                        }
                    }
                    break; // Found the last governing contract bid
                }
            }

            if (contractBid == null) return PbnContract.PassedOut();

            PbnPlayer declarer = PbnPlayer.Unknown;
            PbnSuit? contractDenomination = contractBid.Suit;
            if (contractDenomination == null) contractDenomination = PbnSuit.NoTrump;
            int contractSide = GetPlayerForBidIndex(contractBidIndex).GetSeatIndex() % 2;

            for (int i = 0; i <= contractBidIndex; i++)
            {
                if (IsContractBid(Bids[i]))
                {
                    PbnPlayer historicBidder = GetPlayerForBidIndex(i);
                    if (historicBidder.GetSeatIndex() % 2 == contractSide && Bids[i].Suit == contractBid.Suit)
                    { declarer = historicBidder; break; }
                }
            }

            if (declarer == PbnPlayer.Unknown)
            {
                System.Diagnostics.Debug.WriteLine($"Error: Could not determine declarer for contract {contractBid}");
                return null; // Or throw
            }

            return new PbnContract(contractBid!.Level!.Value, (PbnSuit)contractDenomination!, PbnVulnerability.Unknown, declarer, isDoubled, isRedoubled);
        }
        public PbnContract? DetermineFinalContract()
        {
            if (Bids == null || !Bids.Any() || !CheckIfAuctionHasEnded()) return null;

            if (Bids.All(b => b.Type == PbnBidType.Pass) || (Bids.Count == 1 && Bids[0].Type == PbnBidType.AllPass))
                return PbnContract.PassedOut();

            PbnBid? lastNonPassAP = Bids.LastOrDefault(b => b.Type != PbnBidType.Pass && b.Type != PbnBidType.AllPass);
            if (lastNonPassAP == null && Bids.Any(b => b.Type == PbnBidType.AllPass)) // e.g. P P AP
                return PbnContract.PassedOut();


            PbnBid? contractBid = null;
            bool isDoubled = false;
            bool isRedoubled = false;
            int contractBidIndex = -1;

            for (int i = Bids.Count - 1; i >= 0; i--)
            {
                if (IsContractBid(Bids[i]))
                {
                    contractBid = Bids[i];
                    contractBidIndex = i;
                    // Check subsequent calls for X or XX relevant to this contractBid
                    for (int j = contractBidIndex + 1; j < Bids.Count; j++)
                    {
                        PbnBid subsequentCall = Bids[j];
                        if (IsContractBid(subsequentCall)) { break; } // New contract supersedes, X/XX for *this* contractBid is now fixed

                        PbnPlayer contractBidder = GetPlayerForBidIndex(contractBidIndex);
                        PbnPlayer subsequentCaller = GetPlayerForBidIndex(j);
                        int contractBidderSideIndex = contractBidder.GetSeatIndex() % 2;
                        int subsequentCallerSideIndex = subsequentCaller.GetSeatIndex() % 2;

                        if (subsequentCall.Type == PbnBidType.Double)
                        {
                            if (contractBidderSideIndex != subsequentCallerSideIndex) // Opponent doubled
                            { isDoubled = true; isRedoubled = false; }
                        }
                        else if (subsequentCall.Type == PbnBidType.Redouble)
                        {
                            if (contractBidderSideIndex == subsequentCallerSideIndex && isDoubled) // Own side redoubled after opponent's double
                            { isRedoubled = true; }
                        }
                    }
                    break; // Found the last governing contract bid
                }
            }

            if (contractBid == null) return PbnContract.PassedOut();

            PbnPlayer declarer = PbnPlayer.Unknown;
            PbnSuit? contractDenomination = contractBid.Suit;
            if (contractDenomination == null) contractDenomination = PbnSuit.NoTrump;
            int contractSide = GetPlayerForBidIndex(contractBidIndex).GetSeatIndex() % 2;

            for (int i = 0; i <= contractBidIndex; i++)
            {
                if (IsContractBid(Bids[i]))
                {
                    PbnPlayer historicBidder = GetPlayerForBidIndex(i);
                    if (historicBidder.GetSeatIndex() % 2 == contractSide && Bids[i].Suit == contractBid.Suit)
                    { declarer = historicBidder; break; }
                }
            }

            if (declarer == PbnPlayer.Unknown)
            {
                System.Diagnostics.Debug.WriteLine($"Error: Could not determine declarer for contract {contractBid}");
                return null; // Or throw
            }

            return new PbnContract(contractBid!.Level!.Value, (PbnSuit)contractDenomination!, PbnVulnerability.Unknown, declarer, isDoubled, isRedoubled);
        }
        public override string ToString() => Bids == null ? "" : $"{string.Join("-", Bids.Select(c => c.Bid))}";
        public void AddBid(PbnBid bid) { if (bid != null) Bids.Add(bid); }

        public bool IsAuctionEndingWithOurPass()
        {
            var lastBid = this.GetLastBid();
            if (lastBid == null || lastBid.Type != PbnBidType.Pass) return false;

            // Check if this pass is part of the auction-ending sequence.
            int passCount = this.Bids.TakeLast(3).Count(b => b.Type == PbnBidType.Pass);
            return passCount >= 2;
        }

        public enum RelativePlayer { Us, Partner, LHO, RHO }
        public PbnBid? GetLastBidByPlayerRelativeToUs(PbnPlayer us, RelativePlayer relativePlayer, int skip = 0)
        {
            PbnPlayer targetPlayer = GetActualPlayer(us, relativePlayer);
            int bidsToSkip = skip;

            for (int i = Bids.Count - 1; i >= 0; i--)
            {
                // Determine who made Bids[i]
                PbnPlayer bidder = GetPlayerForBidIndex(i); // You'll need this helper

                if (bidder == targetPlayer)
                {
                    if (bidsToSkip == 0)
                    {
                        return Bids[i];
                    }
                    bidsToSkip--;
                }
            }
            return null; // No such bid found
        }
        /// <summary>
        /// Helper to determine the actual player (N, E, S, W) based on "Us" and a relative position.
        /// </summary>
        public PbnPlayer GetActualPlayer(PbnPlayer us, RelativePlayer relativePlayer)
        {
            switch (relativePlayer)
            {
                case RelativePlayer.Us:
                    return us;
                case RelativePlayer.Partner:
                    return us.GetPartner();
                case RelativePlayer.LHO:
                    return us.GetLHO();
                case RelativePlayer.RHO:
                    return us.GetRHO();
                default:
                    return PbnPlayer.Unknown;
            }
        }
        public enum AuctionRole { Opening, Offensive, Defensive, DefensiveCompetitive, OffensiveCompetitive }

        public PbnPlayer GetCurrentPlayer()
        {
            if (Dealer == PbnPlayer.Unknown) return PbnPlayer.Unknown;
            if (Bids == null) return Dealer; // Should not happen if constructed well

            PbnPlayer currentPlayer = Dealer;
            for (int i = 0; i < Bids.Count; i++)
            {
                currentPlayer = currentPlayer.GetNextPlayer();
            }
            return currentPlayer;
        }

        public PbnPlayer GetOpener()
        {
            if (Bids == null || Bids.Count == 0) return PbnPlayer.Unknown;
            // The opener is the player who made the first non-pass bid
            for (int i = 0; i < Bids.Count; i++)
            {
                if (Bids[i].Type == PbnBidType.Bid)
                {
                    return GetPlayerForBidIndex(i);
                }

            }
            return PbnPlayer.Unknown;
        }
        public AuctionRole GetCurrentAuctionRole(PbnPlayer us_theCurrentPlayerToBid)
        {
            if (Bids == null || Bids.Count == 0)
            {
                return AuctionRole.Opening;
            }

            bool ourSideHasMadeSignificantBid = false;
            bool opponentSideHasMadeSignificantBid = false;
            bool weOpened = false;
            bool theyOpened = false;

            // Iterate through all bids made so far to determine state
            for (int i = 0; i < Bids.Count; i++)
            {
                PbnBid bid = Bids[i];
                // Consider Bid, Double, Redouble as "significant"
                if (bid.Type == PbnBidType.Bid || bid.Type == PbnBidType.Double || bid.Type == PbnBidType.Redouble)
                {
                    PbnPlayer bidder = GetPlayerForBidIndex(i);
                    if (bidder == us_theCurrentPlayerToBid || bidder == us_theCurrentPlayerToBid.GetPartner())
                    {
                        if (!weOpened && !theyOpened) weOpened = true; // We opened if we are the first to make a significant bid
                        ourSideHasMadeSignificantBid = true;
                    }
                    else // Bidder is an opponent
                    {
                        if (!weOpened && !theyOpened) theyOpened = true; // We opened if we are the first to make a significant bid
                        opponentSideHasMadeSignificantBid = true;
                    }
                }
            }

            // Now apply your rules:
            if (!ourSideHasMadeSignificantBid && !opponentSideHasMadeSignificantBid)
            {
                // Only passes (or empty auction, though caught earlier)
                return AuctionRole.Opening;
            }
            else if (ourSideHasMadeSignificantBid && !opponentSideHasMadeSignificantBid)
            {
                // Our side has bid, opponents have only passed (if they bid at all)
                return AuctionRole.Offensive;
            }
            else if (!ourSideHasMadeSignificantBid && opponentSideHasMadeSignificantBid)
            {
                // Opponents have bid, our side has only passed (if we bid at all)
                return AuctionRole.Defensive;
            }
            else // (ourSideHasMadeSignificantBid && opponentSideHasMadeSignificantBid)
            {
                // Who opened
                if (weOpened) return AuctionRole.OffensiveCompetitive;
                if (theyOpened) return AuctionRole.DefensiveCompetitive;

                throw new InvalidOperationException("Cannot determine auction role: both sides have made significant bids, but no opener found.");
            }
        }

        /// <summary>
        /// Formats the auction into a human-readable string with columns for each player,
        /// suitable for console output or logging.
        /// </summary>
        /// <returns>A formatted string representing the auction table.</returns>
        public string ToSpacedString()
        {
            if (Bids == null || !Bids.Any())
            {
                return "No bids made.";
            }

            var sb = new System.Text.StringBuilder();

            // Determine the starting player for formatting
            PbnPlayer currentPlayer = this.Dealer;

            // --- Create the Header ---
            sb.AppendLine("  N      E      S      W");
            sb.AppendLine("--------------------------");

            // --- Pad the first line until we get to the first bidder's column ---
            int padding = 0;
            switch (currentPlayer)
            {
                case PbnPlayer.E: padding = 1; break;
                case PbnPlayer.S: padding = 2; break;
                case PbnPlayer.W: padding = 3; break;
            }
            for (int i = 0; i < padding; i++)
            {
                sb.Append("       "); // 7 spaces per column
            }

            // --- Append all the bids ---
            foreach (var pbnBid in Bids)
            {
                // Append the bid with * suffix for alerted bids, padded to fit the column width
                string bidText = pbnBid.IsAlerted ? $"{pbnBid.Bid}*" : pbnBid.Bid;
                sb.Append($"  {bidText,-5}");

                // Move to the next player
                currentPlayer = currentPlayer.GetNextPlayer();

                // If the new player is North, it's time for a new line
                if (currentPlayer == PbnPlayer.N)
                {
                    sb.AppendLine();
                }
            }

            return sb.ToString().TrimEnd(); // Trim any trailing newlines or spaces
        }

        /// <summary>
        /// Formats the auction in standard PBN file format.
        /// Bids are listed in sequence, space-separated, with line breaks every 4 bids.
        /// This format is suitable for the [Auction] section of PBN files.
        /// </summary>
        /// <returns>A PBN-formatted string of the auction bids.</returns>
        public string ToPbnString()
        {
            if (Bids == null || !Bids.Any())
                return "";

            var sb = new System.Text.StringBuilder();
            int bidCount = 0;

            foreach (var bid in Bids)
            {
                if (bidCount > 0)
                {
                    // Start a new line every 4 bids for readability
                    if (bidCount % 4 == 0)
                        sb.AppendLine();
                    else
                        sb.Append(' ');
                }
                sb.Append(bid.Bid);
                bidCount++;
            }

            return sb.ToString();
        }
    }
}
