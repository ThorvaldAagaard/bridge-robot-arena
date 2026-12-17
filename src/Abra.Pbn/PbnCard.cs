namespace Abra.Pbn
{
    public static class PbnEnumCache
    {
        // This dictionary is created only once when the class is first loaded.
        private static readonly Dictionary<char, PbnRank> _charToRank = new()
    {
        {'A', PbnRank.Ace}, {'K', PbnRank.King}, {'Q', PbnRank.Queen},
        {'J', PbnRank.Jack}, {'T', PbnRank.Ten}, {'9', PbnRank.Nine},
        {'8', PbnRank.Eight}, {'7', PbnRank.Seven}, {'6', PbnRank.Six},
        {'5', PbnRank.Five}, {'4', PbnRank.Four}, {'3', PbnRank.Three},
        {'2', PbnRank.Two}
    };

        // A similar one for suits
        private static readonly Dictionary<char, PbnSuit> _charToSuit = new()
    {
        {'S', PbnSuit.Spades}, {'H', PbnSuit.Hearts},
        {'D', PbnSuit.Diamonds}, {'C', PbnSuit.Clubs}
    };

        public static PbnRank RankFromChar(char c) => _charToRank[c];
        public static PbnSuit SuitFromChar(char c) => _charToSuit[c];
    }
    public record PbnCard
    {
        // Using 'init' makes the properties settable only during object initialization.
        // This is a good practice for records to make them immutable.
        public PbnSuit Suit { get; init; }
        public PbnRank Rank { get; init; }

        /// <summary>
        /// Default constructor, necessary for some frameworks and for creating empty/unknown cards.
        /// </summary>
        public PbnCard()
        {
            Suit = PbnSuit.Unknown;
            Rank = PbnRank.Unknown;
        }

        /// <summary>
        /// The primary, type-safe constructor for creating a card.
        /// </summary>
        public PbnCard(PbnSuit suit, PbnRank rank)
        {
            // Add validation if you want to prevent 'Unknown' values
            if (suit == PbnSuit.Unknown || rank == PbnRank.Unknown)
            {
                throw new ArgumentException("Cannot create a card with an unknown suit or rank.");
            }
            Suit = suit;
            Rank = rank;
        }

        /// <summary>
        /// Creates a PbnCard by parsing a two-character string representation (e.g., "SK", "HA").
        /// </summary>
        /// <param name="cardString">The two-character string to parse.</param>
        public PbnCard(string cardString)
        {
            if (string.IsNullOrEmpty(cardString) || cardString.Length != 2)
            {
                throw new ArgumentException("Card string must be two characters long.", nameof(cardString));
            }

            // This assumes you have the PbnEnumExtensions helpers we discussed.
            Suit = PbnEnumCache.SuitFromChar(cardString[0]);
            Rank = PbnEnumCache.RankFromChar(cardString[1]);
        }

        // Your existing methods are great and don't need to change.
        public override string ToString() => $"{Suit.ToChar()}{Rank.ToChar()}";
        public string ToPbnString() => Rank == PbnRank.Unknown || Suit == PbnSuit.Unknown ? "--" : this.ToString();

        /// <summary>
        /// Returns the card in PBN Play format: uppercase suit + uppercase rank (e.g., "DK", "SA", "H7").
        /// This format is used in the [Play] section of PBN files.
        /// </summary>
        public string ToPbnPlayString() => Rank == PbnRank.Unknown || Suit == PbnSuit.Unknown
            ? "-"
            : $"{Suit.ToChar()}{Rank.ToChar()}";
    }
}
