namespace Abra.Pbn
{
    public record PbnTrick
    {
        public List<PbnPlayedCard> PlayedCards { get; set; } = new List<PbnPlayedCard>();
        public string? Comment { get; set; }
        public void AddCard(PbnPlayedCard card) { if (PlayedCards.Count < 4) PlayedCards.Add(card); }
    }

}
