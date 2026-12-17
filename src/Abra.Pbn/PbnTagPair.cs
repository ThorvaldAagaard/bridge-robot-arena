namespace Abra.Pbn
{
    public record PbnTagPair
    {
        public required string Name { get; set; }
        public required string Value { get; set; }
        public string? Comment { get; set; }

        /// <summary>
        /// The data rows of a PBN <b>table</b> tag -- <c>[OptimumResultTable "Declarer;Denomination"]</c>
        /// and friends, whose value names the COLUMNS and whose contents follow on the next lines
        /// until the next tag or a blank line. Null for an ordinary tag.
        ///
        /// <para>Held verbatim so any table round-trips whether or not anything understands it;
        /// the typed readers (e.g. <c>PbnGame.GetOptimumResultTable()</c>) parse these strings.</para>
        /// </summary>
        public List<string>? TableRows { get; set; }
        public override string ToString() => $"[{Name} \"{Value}\"]";
        public static string FormatPbnComment(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string content = text.Trim();
            if (!content.StartsWith("{")) content = "{ " + content;
            if (!content.EndsWith("}")) content = content + " }";
            return content;
        }
    }
}
