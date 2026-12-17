namespace Abra.Pbn
{
    public record PbnContract : IComparable<PbnContract>
    {
        public int Level { get; init; }
        public PbnSuit Suit { get; init; }
        public PbnPlayer Declarer { get; init; }
        public bool IsDoubled { get; init; }
        public bool IsGrandSlam { get; init; }
        public bool IsSlam { get; init; }
        public bool IsGame { get; init; }
        public bool IsRedoubled { get; init; }
        public bool IsPassedOut { get; init; }
        public bool IsMajorSuit { get; init; }
        public bool IsMinorSuit { get; init; }
        public bool IsPartScore { get; init; }
        public bool IsNoTrump { get; init; }

        public PbnVulnerability Vulnerability { get; init; }
        public PbnContract(int level, PbnSuit suit, PbnVulnerability vulnerability, PbnPlayer declarer, bool isDoubled, bool isRedoubled, bool isPassedOut = false)
        {
            Level = level;
            Suit = suit;
            Declarer = declarer;
            IsDoubled = isDoubled;
            IsRedoubled = isRedoubled;
            IsPassedOut = isPassedOut;
            IsSlam = level >= 6;
            IsGrandSlam = level >= 7;
            IsMinorSuit = suit == PbnSuit.Clubs || suit == PbnSuit.Diamonds;
            IsMajorSuit = suit == PbnSuit.Hearts || suit == PbnSuit.Spades;
            IsNoTrump = suit == PbnSuit.NoTrump;
            IsGame = (IsMajorSuit && level >= 4) || (IsMinorSuit && level >= 5) || (IsNoTrump && level >= 3);
            IsPartScore = (IsMajorSuit && level < 4) || (IsMinorSuit && level < 5) || (IsNoTrump && level < 3);
            Vulnerability = vulnerability;
        }
        public static PbnContract PassedOut() => new PbnContract(0, PbnSuit.Unknown, PbnVulnerability.Unknown, PbnPlayer.Unknown, false, false, true);
        public override string ToString()
        {
            if (IsPassedOut) return "Passed Out";
            if (Level == 0) return "Invalid Contract";
            string contractStr = $"{Level}{Suit.ToChar()}";
            if (IsRedoubled) contractStr += "XX"; else if (IsDoubled) contractStr += "X";
            return contractStr;
        }
        public string ToStringWithDeclarer()
        {
            if (IsPassedOut) return "Passed Out";
            if (Level == 0) return "Invalid Contract";
            string contractStr = $"{Level}{Suit.ToChar()}";
            if (IsRedoubled) contractStr += "XX"; else if (IsDoubled) contractStr += "X";
            return $"{contractStr} by {Declarer.ToChar()}";
        }
        /// <summary>
        /// Compares this contract to another based on standard bridge rules (level, then suit rank).
        /// </summary>
        /// <returns>
        /// A negative value if this contract is lower than the other.
        /// Zero if they are the same contract level and suit.
        /// A positive value if this contract is higher than the other.
        /// </returns>
        public int CompareTo(PbnContract? other)
        {
            if (other == null || other.IsPassedOut)
            {
                // Any real contract is higher than a passed out hand.
                return this.IsPassedOut ? 0 : 1;
            }
            if (this.IsPassedOut)
            {
                return -1; // This passed out hand is lower than any real contract.
            }

            // 1. Compare by Level first.
            int levelComparison = this.Level.CompareTo(other.Level);
            if (levelComparison != 0)
            {
                return levelComparison;
            }

            // 2. If levels are the same, compare by Suit Rank.
            int thisSuitRank = GetSuitRank(this.Suit);
            int otherSuitRank = GetSuitRank(other.Suit);

            return thisSuitRank.CompareTo(otherSuitRank);
        }

        /// <summary>
        /// A private helper to assign a numeric rank to each suit for comparison.
        /// </summary>
        private static int GetSuitRank(PbnSuit suit)
        {
            return suit switch
            {
                PbnSuit.Clubs => 1,
                PbnSuit.Diamonds => 2,
                PbnSuit.Hearts => 3,
                PbnSuit.Spades => 4,
                PbnSuit.NoTrump => 5,
                _ => 0 // For Unknown or other cases
            };
        }


    }

}
