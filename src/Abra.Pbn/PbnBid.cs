using System.Text;
using System.Text.RegularExpressions;

namespace Abra.Pbn
{
    public class PbnBid
    {
        public string OriginalBidString { get;  set; } = "";
        public string Bid { get; set; } = "";
        public PbnBidType Type { get;  set; }
        public int? Level { get;  set; }
        public PbnSuit? Suit { get;  set; }
        public string? AnnotationNumber { get; set; }
        public string? Explanation { get; set; }

        /// <summary>
        /// Clean, resolved <c>requires</c> predicate string for this bid (e.g.
        /// "H &gt;= 5 and hcp &gt;= 12 and stopper('S')"), kept SEPARATE from
        /// <see cref="Explanation"/>. Explanation carries the rule name and is the
        /// debug/PBN handle for finding the rule; Requires is the source a UI
        /// translates into friendly, user-facing text. Runtime-only -- it is NOT
        /// emitted to PBN text by <see cref="ToPbnString"/>/<see cref="ToString"/>.
        /// Populated by the engine's GenerateExplainedBid; null for parsed/non-engine bids.
        /// </summary>
        public string? Requires { get; set; }

        /// <summary>
        /// The rule's own <c>means</c> headline for this bid (e.g. "Splinter"), resolved for the
        /// generic variables, kept SEPARATE from both <see cref="Explanation"/> and
        /// <see cref="Requires"/>. This is the ANNOUNCEMENT -- the sentence a player would hear
        /// and the text handed to another engine as the meaning of the call -- where Explanation
        /// is the rule-name-bearing debug/PBN handle and Requires is the predicate a UI
        /// translates. Runtime-only: NOT emitted to PBN text by
        /// <see cref="ToPbnString"/>/<see cref="ToString"/>. Populated by the engine's
        /// GenerateExplainedBid; null for parsed/non-engine bids.
        /// </summary>
        public string? Means { get; set; }

        /// <summary>
        /// The ruleset(s) whose rules explain this call (e.g. "Responses to 1Mi-1Ma-PX"), kept
        /// SEPARATE from <see cref="Explanation"/>: a HANDLE for locating the rule, never a meaning.
        /// It used to stand in for the explanation of a call with nothing to say (a catch-all
        /// <c>P | true</c>), which put debug text into PBN notes and in front of other engines.
        /// Several rulesets are joined with " | ". Runtime-only: NOT emitted to PBN text by
        /// <see cref="ToPbnString"/>/<see cref="ToString"/>. Populated by the engine's
        /// GenerateExplainedBid; null for parsed/non-engine bids.
        /// </summary>
        public string? RuleSet { get; set; }

        public bool Alerted { get; set; }

        /// <summary>
        /// Who produced this call, for the sampler's constraint-reliability model.
        /// <see cref="BidOrigin.Engine"/> = our own bidding engine made the bid, so its
        /// auction-derived constraints are HARD (the rules were provably followed).
        /// <see cref="BidOrigin.External"/> = a human or foreign engine made it, so the
        /// meaning we inferred (from our rules or from a parsed explanation) is only an
        /// approximation and its HCP min is SOFT -- the first to yield when the 40-HCP
        /// budget over-commits (see DealFinder budget relaxation). Defaults to Engine so
        /// unmarked/replayed history is treated as hard and behaviour is unchanged.
        /// </summary>
        public BidOrigin Origin { get; set; } = BidOrigin.Engine;

        /// <summary>
        /// Marker prefixing the explanation/note of an artificial bid. BEN flags artificial
        /// calls by prefixing the [Note] text with "*"; Brill emits the same marker on
        /// export so the artificial flag survives a PBN round-trip independently of the
        /// human-readable "Artificial - " text. The authoritative, per-system value lives in
        /// the bidding-system JSON definitions (see BiddingSystemConfiguration); this
        /// constant is the shared default for the model/parser layers that cannot reach it.
        /// </summary>
        public const string ArtificialNoteMarker = "*";

        /// <summary>
        /// True if the bid is artificial/alerted. Detected from:
        /// 1. The Alerted property being explicitly set (e.g., from TM protocol Alert flag)
        /// 2. The explanation/note beginning with the artificial marker "*" (BEN convention)
        /// 3. The explanation starting with "Artificial - " (survives PBN round-trip via [Note] tags)
        /// 4. Legacy: explanation containing "!" but not "^!" (PBN alert convention)
        /// </summary>
        public bool IsAlerted => Alerted
            || (!string.IsNullOrEmpty(Explanation) && Explanation.TrimStart().StartsWith(ArtificialNoteMarker, System.StringComparison.Ordinal))
            || (!string.IsNullOrEmpty(Explanation) && Explanation.StartsWith("Artificial - ", System.StringComparison.OrdinalIgnoreCase))
            || HasLegacyAlertMarker(Explanation);

        /// <summary>
        /// Legacy PBN alert convention: a bare "!" in the bid's annotation marks the call
        /// alerted ("^!" marks it explicitly NOT alerted). PBN ALSO uses "!C"/"!D"/"!H"/"!S"
        /// as SUIT SYMBOLS inside [Note] text, and our own explanations are written that way
        /// ("5+ !D; 3- !H; 4+ !S; 15- HCP"), so a bare Contains("!") test flagged every
        /// EXPLAINED natural call as alerted. That is not cosmetic: an explanation is not an
        /// artificial mark, yet the false alert printed a "*" on every call in the analysis
        /// UI, suppressed penalty doubles ("last bid alerted, not their trump suit" in
        /// IsPenaltyDoubleSensible), fed the MustBeAlerted/MustNotBeAlerted pattern tokens,
        /// and -- worst -- was promoted by PbnFormatter to a hard "* " artificial note prefix
        /// on export, so the next parse of our own PBN read the call as genuinely artificial.
        /// Skip the suit symbols and look for a real alert marker.
        /// </summary>
        private static bool HasLegacyAlertMarker(string? explanation)
        {
            if (string.IsNullOrEmpty(explanation)) return false;
            if (explanation.Contains("^!")) return false;

            for (int i = 0; i < explanation.Length; i++)
            {
                if (explanation[i] != '!') continue;
                if (i + 1 < explanation.Length)
                {
                    char next = char.ToUpperInvariant(explanation[i + 1]);
                    if (next == 'C' || next == 'D' || next == 'H' || next == 'S')
                        continue; // PBN suit symbol inside note text, not an alert
                }
                return true;
            }
            return false;
        }
        public bool IsNotAlerted => (!string.IsNullOrEmpty(Explanation) && Explanation.Contains("^!")) && !Alerted;
        // --- THE FIX: Add a public, parameterless constructor for the JSON deserializer ---
        [System.Text.Json.Serialization.JsonConstructor] // Explicitly tell the serializer to use this
        public PbnBid()
        {
            // This constructor can be empty. The serializer will create the object
            // and then set the properties from the JSON data.
        }

        /// <summary>
        /// A field-for-field copy. Every property is a value or an immutable string, so the copy
        /// shares no mutable state -- used where one instance is cached and handed to many callers
        /// that set <see cref="Origin"/> on the bid they receive.
        /// </summary>
        public PbnBid Copy() => (PbnBid)MemberwiseClone();

        public static PbnBid FromEngine(string canonicalBid) =>
            // This method assumes the input is a clean, canonical bid string
            // like "P", "X", "XX", or "1C" through "7N".
            // It bypasses all complex string splitting and regex.
            FromEngine(canonicalBid, null, false);
        // --- NEW: High-performance factory method for engine-generated bids ---
        public static PbnBid FromEngine(string canonicalBid, string? explanation, bool alerted)
        {
            // This method assumes the input is a clean, canonical bid string
            // like "P", "X", "XX", or "1C" through "7N".
            // It bypasses all complex string splitting and regex.

            if (canonicalBid == null || canonicalBid.Length == 0)
            {
                return new PbnBid(PbnBidType.Placeholder, null, null, "", explanation, alerted);
            }

            switch (canonicalBid)
            {
                case "?P?":
                    return new PbnBid(PbnBidType.Unknown, null, null, "P", explanation, alerted);
                case "P":
                    return new PbnBid(PbnBidType.Pass, null, null, "P", explanation, alerted);
                case "X":
                    return new PbnBid(PbnBidType.Double, null, null, "X", explanation, alerted);
                case "XX":
                    return new PbnBid(PbnBidType.Redouble, null, null, "XX", explanation, alerted);
            }

            // Fast path for contract bids (e.g., "2H", "7N", "1NT")
            // This is much faster than Regex.Match
            if (canonicalBid.Length == 2 || canonicalBid.Length == 3)
            {
                char levelChar = canonicalBid[0];

                // Check if the first char is a valid level '1'-'7'
                if (levelChar >= '1' && levelChar <= '7')
                {
                    int level = levelChar - '0'; // Fast char-to-int conversion
                    string suitPart = canonicalBid.Substring(1);
                    PbnSuit? suit = suitPart switch
                    {
                        "C" => PbnSuit.Clubs,
                        "D" => PbnSuit.Diamonds,
                        "H" => PbnSuit.Hearts,
                        "S" => PbnSuit.Spades,
                        "*" => PbnSuit.Any,
                        "N" => null,  // PBN standard NoTrump
                        "NT" => null, // TM protocol / LIN NoTrump variant
                        _ => PbnSuit.Unknown
                    };

                    // Check if the suit part was valid
                    if (suit != PbnSuit.Unknown)
                    {
                        // Normalize to PBN canonical form (e.g., "1NT" -> "1N")
                        string normalizedBid = suitPart == "NT" ? $"{level}N" : canonicalBid;
                        return new PbnBid(PbnBidType.Bid, level, suit, normalizedBid, explanation, alerted);
                    }
                }
            }

            // If it's not one of the known patterns, it's an unknown/error bid.
            return new PbnBid(PbnBidType.Unknown, null, null, canonicalBid, explanation, alerted);
        }

        // --- NEW: Private constructor for internal, high-speed creation ---
        // This constructor does NO parsing. It just assigns values.
        private PbnBid(PbnBidType type, int? level, PbnSuit? suit, string bidString, string? explanation, bool alerted)
        {
            this.Type = type;
            this.Level = level;
            this.Suit = suit;
            this.Bid = bidString;
            this.OriginalBidString = bidString;
            Alerted = alerted;
            Explanation = explanation;
        }

        // This is thread-safe and highly performant.
        private static readonly Regex BidParserRegex = new Regex(
            @"^([1-7])(C|D|H|S|N|NT|\*)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase // IgnoreCase is good for robustness
        );
        public PbnBid(string Bid, string explanation, bool alerted)
        {
            // We do not know the annotation number
            OriginalBidString = Bid;
            this.Bid = StandardizeBidString(Bid.Trim());
            Alerted = alerted;
            Explanation = explanation;
            ParseCanonicalBid();
        }
        public PbnBid(string bidStringWithAnnotations)
        {
            OriginalBidString = bidStringWithAnnotations;
            string bidPart = bidStringWithAnnotations;
            int suffixIndex = bidStringWithAnnotations.IndexOfAny(new[] { '$', '!', '?', '^' });
            int numericAnnotationIndex = bidStringWithAnnotations.IndexOf('=');

            if (suffixIndex != -1)
            {
                if (numericAnnotationIndex > suffixIndex && bidStringWithAnnotations.LastIndexOf('=') > numericAnnotationIndex)
                {
                    Explanation = bidStringWithAnnotations.Substring(suffixIndex, numericAnnotationIndex - suffixIndex);
                    bidPart = bidStringWithAnnotations.Substring(0, suffixIndex);
                    AnnotationNumber = ExtractAnnotationNumber(bidStringWithAnnotations.Substring(numericAnnotationIndex));
                }
                else { Explanation = bidStringWithAnnotations.Substring(suffixIndex); bidPart = bidStringWithAnnotations.Substring(0, suffixIndex); }
            }
            else if (numericAnnotationIndex != -1 && bidStringWithAnnotations.LastIndexOf('=') > numericAnnotationIndex)
            { AnnotationNumber = ExtractAnnotationNumber(bidStringWithAnnotations.Substring(numericAnnotationIndex)); bidPart = bidStringWithAnnotations.Substring(0, numericAnnotationIndex); }

            Bid = StandardizeBidString(bidPart.Trim());
            ParseCanonicalBid();
        }
        public PbnBid(string canonicalBid, PbnBidType type, int? level, PbnSuit? suit, string? annotationNumber = null, string? suffixAnnotation = null)
        {
            OriginalBidString = canonicalBid + (suffixAnnotation ?? "") + (annotationNumber != null ? $"={annotationNumber}=" : "");
            Bid = canonicalBid; Type = type; Level = level; Suit = suit; AnnotationNumber = annotationNumber; Explanation = suffixAnnotation;
        }
        private string? ExtractAnnotationNumber(string annotationPart) => annotationPart.Length >= 3 && annotationPart.StartsWith("=") && annotationPart.EndsWith("=") ? annotationPart.Substring(1, annotationPart.Length - 2) : null;
        private string StandardizeBidString(string bid)
        {
            if (string.IsNullOrWhiteSpace(bid)) return "-";
            var upper = bid.ToUpperInvariant();
            var result = upper switch
            {
                "PASS" => "P",
                "DBL" => "X",
                "RDBL" => "XX",
                "ALLPASS" => "AP",
                _ => upper
            };
            // Normalize "NT" to "N" for NoTrump bids (e.g., "1NT" -> "1N", "3NT" -> "3N")
            if (result.Length == 3 && result[0] >= '1' && result[0] <= '7' && result.EndsWith("NT"))
                result = result.Substring(0, 2);
            return result;
        }
        private void ParseCanonicalBid()
        {
            if (string.IsNullOrWhiteSpace(Bid)) { Type = PbnBidType.Placeholder; return; }
            switch (Bid)
            {
                case "P": Type = PbnBidType.Pass; break;
                case "X": Type = PbnBidType.Double; break;
                case "XX": Type = PbnBidType.Redouble; break;
                case "AP": Type = PbnBidType.AllPass; break;
                case "AC": Type = PbnBidType.AnyCall; break;
                case "*": Type = PbnBidType.AnyCall; break;
                case "-": Type = PbnBidType.Placeholder; break;
                default:
                    Match match = BidParserRegex.Match(Bid);
                    if (match.Success)
                    {
                        Type = PbnBidType.Bid; Level = int.Parse(match.Groups[1].Value);
                        Suit = match.Groups[2].Value switch { "C" => PbnSuit.Clubs, "D" => PbnSuit.Diamonds, "H" => PbnSuit.Hearts, "S" => PbnSuit.Spades, "*" => PbnSuit.Any, "N" => null, "NT" => null, _ => PbnSuit.Unknown };
                    }
                    else { Type = PbnBidType.Unknown; }
                    break;
            }
        }
        public string ToPbnString() { 
            var sb = new StringBuilder(Bid); 
            if (!string.IsNullOrEmpty(Explanation)) sb.Append(" " + Explanation); 
            return sb.ToString(); }
        public override string ToString()
        {
            var sb = new StringBuilder(Bid);
            if (!string.IsNullOrEmpty(AnnotationNumber)) sb.Append($" ={AnnotationNumber}=");
            if (!string.IsNullOrEmpty(Explanation) && Explanation != Bid) sb.Append(" " + Explanation);
            return sb.ToString();
        }
    }
    /// <summary>
    /// Who produced a call. Drives the sampler's hard/soft constraint-reliability split:
    /// Engine bids give hard auction constraints; External (human / foreign engine) bids
    /// give soft ones whose HCP min yields first under the 40-HCP budget.
    /// </summary>
    public enum BidOrigin
    {
        /// <summary>Our bidding engine made this call under authored rules -- hard constraint.</summary>
        Engine = 0,
        /// <summary>A human or foreign engine made this call -- inferred meaning is soft.</summary>
        External = 1
    }

    public static class PbnBidExtensions
    {
        public static bool IsPass(this PbnBid bid)
            => bid.Type == PbnBidType.Pass;

        public static bool IsDouble(this PbnBid bid)
            => bid.Type == PbnBidType.Double;

        public static bool IsRedouble(this PbnBid bid)
            => bid.Type == PbnBidType.Redouble;

        public static bool IsNoTrump(this PbnBid bid)
            => bid.Suit == PbnSuit.NoTrump;

        // Helper to check if it is a real suit bid (C, D, H, S) - useful for filtering
        public static bool IsSuitBid(this PbnBid bid)
        {
            return bid.Type == PbnBidType.Bid && bid.Suit.HasValue && bid.Suit != PbnSuit.NoTrump && bid.Suit != PbnSuit.Unknown;
        }
    }
}
