using System.Globalization;

namespace Abra.Pbn
{
    /// <summary>Which partnership a sided PBN value (par contract, optimum score) belongs to.</summary>
    public enum PbnSide { Unknown, NS, EW }

    public static class PbnSideExtensions
    {
        /// <summary>The side the given seat belongs to (Unknown for an unknown seat).</summary>
        public static PbnSide GetSide(this PbnPlayer player) => player switch
        {
            PbnPlayer.N or PbnPlayer.S => PbnSide.NS,
            PbnPlayer.E or PbnPlayer.W => PbnSide.EW,
            _ => PbnSide.Unknown
        };

        public static PbnSide Opposite(this PbnSide side) => side switch
        {
            PbnSide.NS => PbnSide.EW,
            PbnSide.EW => PbnSide.NS,
            _ => PbnSide.Unknown
        };

        public static bool TryParse(string? text, out PbnSide side)
        {
            side = PbnSide.Unknown;
            if (!TryParseSeats(text, out List<PbnPlayer> seats)) return false;
            side = SideOf(seats);
            return side != PbnSide.Unknown;
        }

        /// <summary>
        /// Parses the seat token that opens a par entry or an optimum-score figure. The generators
        /// write a PARTNERSHIP ("NS", "EW") when either seat can declare par, but a single SEAT
        /// ("S 3N=") when only one of them can -- 12% of BBA's training deals, and a tag whose
        /// seats do not parse is a par we cannot judge against at all. Rare four- and cross-seat
        /// forms exist too ("NSEW PASS", "NE 1N=" when both sides can make 1NT).
        /// </summary>
        public static bool TryParseSeats(string? text, out List<PbnPlayer> seats)
        {
            seats = new List<PbnPlayer>();
            if (string.IsNullOrWhiteSpace(text)) return false;

            string t = text.Trim().Replace("/", "").ToUpperInvariant();
            if (t.Length == 0 || t.Length > 4) return false;

            foreach (char c in t)
            {
                PbnPlayer seat = c switch
                {
                    'N' => PbnPlayer.N,
                    'E' => PbnPlayer.E,
                    'S' => PbnPlayer.S,
                    'W' => PbnPlayer.W,
                    _ => PbnPlayer.Unknown
                };
                if (seat == PbnPlayer.Unknown || seats.Contains(seat))
                {
                    seats.Clear();
                    return false;
                }
                seats.Add(seat);
            }
            return true;
        }

        /// <summary>
        /// The partnership a set of seats belongs to, or Unknown when it is empty or spans both
        /// sides ("NE" -- either side can declare par).
        /// </summary>
        public static PbnSide SideOf(IReadOnlyList<PbnPlayer> seats)
        {
            if (seats.Count == 0) return PbnSide.Unknown;
            if (seats.All(s => s.GetSide() == PbnSide.NS)) return PbnSide.NS;
            if (seats.All(s => s.GetSide() == PbnSide.EW)) return PbnSide.EW;
            return PbnSide.Unknown;
        }
    }

    /// <summary>
    /// One entry of a <c>[ParContract "EW 4H="]</c> tag: the seat(s) that can declare the par
    /// contract, the contract itself, and the result relative to it (<c>=</c>, <c>+N</c>, <c>-N</c>).
    /// </summary>
    /// <remarks>
    /// The tag is written by deal generators (BBA / Deal / Dealer) and is descriptive metadata:
    /// nothing in the bidding engine consumes it, but it round-trips through the parser and the
    /// formatter with the rest of the tags, and <c>Brill.Auditor</c> / <c>Brill.ConsoleApp</c>
    /// report how often the contract reached it. A tag may name SEVERAL par contracts (par is not
    /// always unique, e.g. <c>"E 1C+1; EW 1D+1; E 1N="</c>), so <see cref="ParseAll"/> returns a
    /// list; <c>"NSEW PASS"</c> is a legitimate par -- nobody can profitably bid -- and parses to
    /// <see cref="IsPassedOut"/>.
    /// </remarks>
    public sealed record PbnParContract
    {
        /// <summary>
        /// The seats that can declare this par contract: both seats of a partnership for "NS"/"EW",
        /// exactly one when par plays from one side only ("S 3N="), empty when the tag named none.
        /// </summary>
        public IReadOnlyList<PbnPlayer> Declarers { get; init; } = Array.Empty<PbnPlayer>();
        public int Level { get; init; }
        public PbnSuit Suit { get; init; } = PbnSuit.Unknown;
        public bool IsDoubled { get; init; }
        public bool IsRedoubled { get; init; }
        /// <summary>Tricks relative to the contract: 0 for "=", +N for "+N", -N for "-N".</summary>
        public int ResultOffset { get; init; }
        /// <summary>True when par is to pass the deal out.</summary>
        public bool IsPassedOut { get; init; }

        /// <summary>
        /// The declaring partnership, or Unknown when the tag named no seat OR named seats from
        /// both sides ("NE 1N=" -- whoever declares it makes it).
        /// </summary>
        public PbnSide Side => PbnSideExtensions.SideOf(Declarers);

        /// <summary>True when par plays from ONE seat only, so the seat is part of the message.</summary>
        public bool NamesSingleSeat => Declarers.Count == 1;

        /// <summary>Would this par be declared by that seat?</summary>
        public bool DeclaredBySeat(PbnPlayer seat) => Declarers.Contains(seat);

        /// <summary>
        /// Could this par be declared by that side? True when the tag named no seat at all, so an
        /// entry without a side is judged on the contract alone.
        /// </summary>
        public bool DeclaredBySide(PbnSide side)
            => Declarers.Count == 0 || Declarers.Any(d => d.GetSide() == side);

        public bool IsGame => (Level >= 4 && (Suit == PbnSuit.Hearts || Suit == PbnSuit.Spades))
                              || (Level >= 5 && (Suit == PbnSuit.Clubs || Suit == PbnSuit.Diamonds))
                              || (Level >= 3 && Suit == PbnSuit.NoTrump);
        public bool IsSlam => Level >= 6;

        /// <summary>The contract without the seats or the result, e.g. "4H", "3NX".</summary>
        public string ContractString()
        {
            if (IsPassedOut) return "Pass";
            string s = $"{Level}{Suit.ToChar()}";
            if (IsRedoubled) s += "XX"; else if (IsDoubled) s += "X";
            return s;
        }

        /// <summary>The seat token as written, e.g. "NS", "S", "NE".</summary>
        public string SeatString() => string.Concat(Declarers.Select(d => d.ToChar()));

        public override string ToString()
        {
            string seats = Declarers.Count == 0 ? "" : SeatString() + " ";
            if (IsPassedOut) return seats + "Pass";
            string result = ResultOffset == 0 ? "=" : ResultOffset.ToString("+0;-0", CultureInfo.InvariantCulture);
            return $"{seats}{ContractString()}{result}";
        }

        /// <summary>Same declaring side, level and strain (doubling and result are ignored).</summary>
        public bool SameContractAs(PbnSide side, int level, PbnSuit suit)
            => !IsPassedOut && DeclaredBySide(side) && Level == level && Suit == suit;

        /// <summary>
        /// Parses the whole tag value, which may hold more than one par contract
        /// (separated by ';', ',' or plain whitespace between entries).
        /// </summary>
        public static List<PbnParContract> ParseAll(string? tagValue)
        {
            var result = new List<PbnParContract>();
            if (string.IsNullOrWhiteSpace(tagValue)) return result;

            foreach (string chunk in SplitEntries(tagValue))
            {
                if (TryParse(chunk, out PbnParContract? parsed) && parsed != null)
                    result.Add(parsed);
            }
            return result;
        }

        /// <summary>
        /// Splits "NS 4H= EW 4S-1" into "NS 4H=" and "EW 4S-1". Entries may be separated by
        /// ';' / ',' or by nothing at all -- a seat token ("NS"/"EW"/"S") starts a new entry, and
        /// so does a bare contract once the entry being built already has one.
        /// </summary>
        private static IEnumerable<string> SplitEntries(string tagValue)
        {
            foreach (string separated in tagValue.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string? current = null;
                bool currentHasContract = false;   // the seat token alone is not yet an entry
                foreach (string token in separated.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    bool isContract = char.IsDigit(token[0]);
                    // A seat token always opens an entry; a contract only opens one once the
                    // entry being built already HAS a contract ("NS 4H= EW 4S-1" -> two, but
                    // "EW 4H=" stays one -- splitting it would throw the seats away).
                    bool startsEntry = current != null
                                       && (PbnSideExtensions.TryParseSeats(token, out _) || (isContract && currentHasContract));
                    if (startsEntry)
                    {
                        yield return current!;
                        current = token;
                        currentHasContract = isContract;
                    }
                    else
                    {
                        current = current == null ? token : current + " " + token;
                        currentHasContract |= isContract;
                    }
                }
                if (current != null) yield return current;
            }
        }

        /// <summary>
        /// Parses a single par entry such as "EW 4H=", "S 3NT+1", "5CX-2", "NSEW PASS" or "Pass".
        /// Returns false (and a null result) for anything it cannot read, so a malformed or
        /// unfamiliar tag is simply not counted rather than throwing.
        /// </summary>
        public static bool TryParse(string? text, out PbnParContract? parsed)
        {
            parsed = null;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string s = text.Trim();

            // Optional leading seat token: a partnership ("NS"), a single seat ("S"), or a set.
            List<PbnPlayer> seats = new();
            int firstSpace = s.IndexOf(' ');
            if (firstSpace > 0 && PbnSideExtensions.TryParseSeats(s.Substring(0, firstSpace), out List<PbnPlayer> named))
            {
                seats = named;
                s = s.Substring(firstSpace + 1).Trim();
            }
            else if (s.Length > 2 && char.IsDigit(s[2])
                     && PbnSideExtensions.TryParseSeats(s.Substring(0, 2), out List<PbnPlayer> glued))
            {
                // "EW4H=" -- no space between the seats and the contract.
                seats = glued;
                s = s.Substring(2);
            }

            if (s.Length == 0) return false;

            if (s.Equals("Pass", StringComparison.OrdinalIgnoreCase)
                || s.Equals("Passed Out", StringComparison.OrdinalIgnoreCase)
                || s == "-")
            {
                parsed = new PbnParContract { IsPassedOut = true, Declarers = seats };
                return true;
            }

            int level = s[0] - '0';
            if (level < 1 || level > 7) return false;
            int i = 1;

            if (i >= s.Length) return false;
            PbnSuit suit;
            char strain = char.ToUpperInvariant(s[i]);
            switch (strain)
            {
                case 'S': suit = PbnSuit.Spades; break;
                case 'H': suit = PbnSuit.Hearts; break;
                case 'D': suit = PbnSuit.Diamonds; break;
                case 'C': suit = PbnSuit.Clubs; break;
                case 'N': suit = PbnSuit.NoTrump; break;
                default: return false;
            }
            i++;
            // "NT" as well as "N".
            if (suit == PbnSuit.NoTrump && i < s.Length && char.ToUpperInvariant(s[i]) == 'T') i++;

            bool doubled = false, redoubled = false;
            while (i < s.Length && (s[i] == 'x' || s[i] == 'X' || s[i] == '*'))
            {
                if (doubled) redoubled = true;
                doubled = true;
                i++;
            }

            int offset = 0;
            if (i < s.Length)
            {
                string tail = s.Substring(i).Trim();
                if (tail == "=")
                {
                    offset = 0;
                }
                else if ((tail.StartsWith("+") || tail.StartsWith("-"))
                         && int.TryParse(tail, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int parsedOffset))
                {
                    offset = parsedOffset;
                }
                else
                {
                    return false; // trailing junk -- don't guess
                }
            }

            parsed = new PbnParContract
            {
                Declarers = seats,
                Level = level,
                Suit = suit,
                IsDoubled = doubled,
                IsRedoubled = redoubled,
                ResultOffset = offset
            };
            return true;
        }
    }

    /// <summary>
    /// The value of an <c>[OptimumScore "EW 620"]</c> tag: the par score and the side it is
    /// scored for. <see cref="NsScore"/> normalizes it to the NS-relative figure the
    /// <c>[Score]</c> tag uses, so the two can be compared directly.
    /// </summary>
    /// <remarks>
    /// The tag can carry BOTH sides' figures (<c>"NS 0 EW 0"</c> beside a passed-out par,
    /// <c>"NS 90 EW 90"</c> when either side can make 1NT). When the two do not mirror each other
    /// the par score depends on who declares, which no single NS-relative number can express --
    /// <see cref="IsSideDependent"/> flags those so a comparison can skip them.
    /// </remarks>
    public sealed record PbnOptimumScore
    {
        public PbnSide Side { get; init; } = PbnSide.Unknown;
        /// <summary>The score as written, for the side named in the tag.</summary>
        public int Score { get; init; }

        /// <summary>The tag's second figure, when it names both sides (else null).</summary>
        public int? OtherSideScore { get; init; }

        /// <summary>The same score expressed from NS's point of view (negated for an EW par).</summary>
        public int NsScore => Side == PbnSide.EW ? -Score : Score;

        /// <summary>
        /// True when the tag's two figures don't mirror each other, i.e. par depends on which side
        /// declares ("NS 90 EW 90": whoever plays 1NT makes it).
        /// </summary>
        public bool IsSideDependent => OtherSideScore.HasValue && OtherSideScore.Value != -Score;

        public override string ToString()
        {
            string first = Side == PbnSide.Unknown ? Score.ToString() : $"{Side} {Score}";
            return OtherSideScore.HasValue ? $"{first} {Side.Opposite()} {OtherSideScore.Value}" : first;
        }

        /// <summary>
        /// Parses "EW 620", "NS -100", "NS 0 EW 0" or a bare "620" (read as NS-relative, matching
        /// [Score]). Returns false for anything unreadable rather than throwing.
        /// </summary>
        public static bool TryParse(string? text, out PbnOptimumScore? parsed)
        {
            parsed = null;
            if (string.IsNullOrWhiteSpace(text)) return false;

            var tokens = text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            PbnSide side = PbnSide.Unknown;
            int? first = null, second = null;
            PbnSide secondSide = PbnSide.Unknown;

            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i];

                // "EW620" -- no space between the side and the figure.
                if (token.Length > 2 && PbnSideExtensions.TryParse(token.Substring(0, 2), out PbnSide glued)
                    && int.TryParse(token.AsSpan(2), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int gluedScore))
                {
                    if (first == null) { side = glued; first = gluedScore; }
                    else { secondSide = glued; second = gluedScore; }
                    continue;
                }

                if (PbnSideExtensions.TryParse(token, out PbnSide named))
                {
                    if (first == null) side = named; else secondSide = named;
                    continue;
                }

                if (!int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int score))
                    return false;   // an unfamiliar token -- don't guess
                if (first == null) first = score; else second = score;
            }

            if (first == null) return false;

            // A second figure is only the other side's when it is actually labelled as such.
            parsed = new PbnOptimumScore
            {
                Side = side,
                Score = first.Value,
                OtherSideScore = second.HasValue && secondSide != PbnSide.Unknown && secondSide != side
                    ? second
                    : null
            };
            return true;
        }
    }
}
