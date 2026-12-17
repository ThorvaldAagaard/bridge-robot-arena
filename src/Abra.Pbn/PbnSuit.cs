namespace Abra.Pbn
{
    public enum PbnSuit { Spades, Hearts, Diamonds, Clubs, NoTrump, Unknown, Any }
    public static class PbnSuitExtensions
    {
        /// <summary>
        /// Gets the next suit in the standard bidding order (C, D, H, S).
        /// Returns PbnSuit.Unknown if the input is Spades, as there is no "next" suit.
        /// </summary>
        public static PbnSuit GetNextSuit(this PbnSuit suit)
        {
            if (suit >= PbnSuit.Spades) // Spades is the highest rank
            {
                return PbnSuit.Unknown;
            }
            // Since the enum is defined in order (Clubs=0, Diamonds=1, ...),
            // we can simply add 1 to get the next suit.
            return suit + 1;
        }
        public static PbnDenominationRank ToDenominationRank(this PbnSuit? suit)
        {
            if (!suit.HasValue) return PbnDenominationRank.NoTrump;
            return suit.Value switch
            {
                PbnSuit.Clubs => PbnDenominationRank.Clubs,
                PbnSuit.Diamonds => PbnDenominationRank.Diamonds,
                PbnSuit.Hearts => PbnDenominationRank.Hearts,
                PbnSuit.Spades => PbnDenominationRank.Spades,
                PbnSuit.NoTrump => PbnDenominationRank.NoTrump,
                PbnSuit.Any => PbnDenominationRank.Any,
                _ => throw new ArgumentOutOfRangeException(nameof(suit), $"Unknown suit for denomination rank: {suit.Value}")
            };
        }
        public static PbnSuit FromChar(char c)
        {
            return char.ToUpper(c) switch
            {
                'S' => PbnSuit.Spades,
                'H' => PbnSuit.Hearts,
                'D' => PbnSuit.Diamonds,
                'C' => PbnSuit.Clubs,
                'N' => PbnSuit.NoTrump,
                '*' => PbnSuit.Any,
                _ => throw new ArgumentException($"Cannot convert the string '{c}' to a valid PbnSuit. It must be 'S', 'H', 'D', or 'C'.")
            };
        }
        public static string ToExpressionIdentifier(this PbnSuit suit)
        {
            return suit switch
            {
                PbnSuit.Spades => "S",
                PbnSuit.Hearts => "H",
                PbnSuit.Diamonds => "D",
                PbnSuit.Clubs => "C",
                PbnSuit.NoTrump => "N",
                PbnSuit.Any => "*",
                _ => "UNKNOWN_SUIT"
            };
        }
        public static string ToCard(this PbnSuit suit)
        {
            return suit switch
            {
                PbnSuit.Spades => "Spade",
                PbnSuit.Hearts => "Heart",
                PbnSuit.Diamonds => "Diamond",
                PbnSuit.Clubs => "Club",
                PbnSuit.NoTrump => "",
                PbnSuit.Any => "",
                _ => ""
            };
        }
        public static char ToChar(this PbnSuit suit) // Added for PbnFinalContract.ToString()
        {
            return suit switch
            {
                PbnSuit.Spades => 'S',
                PbnSuit.Hearts => 'H',
                PbnSuit.Diamonds => 'D',
                PbnSuit.Clubs => 'C',
                PbnSuit.NoTrump => 'N',
                PbnSuit.Any => '*',
                _ => 'N'
            };
        }

        // You will also need the GetSuitRank helper in this class
        public static int GetSuitRank(PbnSuit suit) => suit switch
        {
            PbnSuit.Clubs => 1,
            PbnSuit.Diamonds => 2,
            PbnSuit.Hearts => 3,
            PbnSuit.Spades => 4,
            PbnSuit.NoTrump => 5,
            _ => 0
        };
    }

    public static class PbnSuitParserHelper
    {
        private static readonly Dictionary<string, PbnSuit> SuitStringMap = new Dictionary<string, PbnSuit>(StringComparer.OrdinalIgnoreCase)
        {
            {"S", PbnSuit.Spades}, {"SPADES", PbnSuit.Spades},{"SPADESUIT", PbnSuit.Spades},
            {"H", PbnSuit.Hearts}, {"HEARTS", PbnSuit.Hearts},{"HEARTSUIT", PbnSuit.Hearts},
            {"D", PbnSuit.Diamonds}, {"DIAMONDS", PbnSuit.Diamonds}, {"DIAMONDSUIT", PbnSuit.Diamonds},
            {"C", PbnSuit.Clubs}, {"CLUBS", PbnSuit.Clubs},{"CLUBSUIT", PbnSuit.Clubs},
            {"*", PbnSuit.Any}, {"ANY", PbnSuit.Any}
        };
        public static bool TryParsePbnSuit(string suitString, out PbnSuit suit) => SuitStringMap.TryGetValue(suitString, out suit);
    }


}
