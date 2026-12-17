using System.Text;

namespace Abra.Pbn
{
    public record PbnPlayedCard
    {
        public PbnCard Card { get; set; }
        public PbnPlayer Player { get; set; }
        public string? SuffixAnnotation { get; set; }
        public string? Comment { get; set; }
        public PbnPlayedCard(PbnCard card, PbnPlayer player) { Card = card; Player = player; }
        public override string ToString()
        {
            var sb = new StringBuilder(Card?.ToPbnString() ?? "--");
            if (!string.IsNullOrEmpty(SuffixAnnotation)) sb.Append(SuffixAnnotation);
            return sb.ToString();
        }
    }
}
