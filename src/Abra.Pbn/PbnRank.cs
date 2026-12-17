namespace Abra.Pbn
{
    public enum PbnRank
    {
        Unknown = 0, Two = 2, Three, Four, Five, Six, Seven, Eight, Nine, Ten, Jack, Queen, King, Ace
    }
    public enum PbnDenominationRank
    {
        Clubs = 1, Diamonds = 2, Hearts = 3, Spades = 4, NoTrump = 5, Any = 0
    }

    public static class PbnRankExtensions
    {
        public static char ToChar(this PbnRank rank)
        {
            return rank switch
            {
                PbnRank.Ace => 'A',
                PbnRank.King => 'K',
                PbnRank.Queen => 'Q',
                PbnRank.Jack => 'J',
                PbnRank.Ten => 'T',
                PbnRank r when r >= PbnRank.Two && r <= PbnRank.Nine => ((int)r).ToString()[0],
                _ => 'x'
            };
        }
        public static PbnRank FromChar(char rankChar)
        {
            return char.ToUpper(rankChar) switch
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
        }
    }


}
