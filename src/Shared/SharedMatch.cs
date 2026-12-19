using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Abra.Shared
{
    /// <summary>
    /// A finished match as it may be given to others: the boards, auctions, explanations, play and times, and for each robot its
    /// version and systems. Servers' addresses, the event and the tournament are left out. Match Control makes it; the live page
    /// that collects matches makes it again from what it is sent, so nothing else is ever stored.
    ///
    /// <para>Only the kinds of lines named here are kept. A file with any other line in a board is refused, not mended.</para>
    /// </summary>
    internal static class SharedMatch
    {
        /// <summary>The largest match that is taken: about 2,000 boards.</summary>
        public const int MaxBytes = 5 * 1024 * 1024;

        internal const string Terms = "% Shared match. Anybody may use it for anything (CC0 1.0). Servers' addresses and the event's name are left out.";

        /// <param name="Boards">The boards played in both rooms.</param>
        /// <param name="Print">The same each time the same match is shared.</param>
        public sealed record Match(string Text, string Home, string Away, int Boards, string Print);

        private const RegexOptions Plain = RegexOptions.CultureInvariant | RegexOptions.Compiled;

        private static readonly HashSet<string> Tags = new(StringComparer.Ordinal)
        {
            "Date", "Board", "Room", "HomeTeam", "VisitTeam", "North", "East", "South", "West", "Dealer", "Vulnerable", "Deal", "Declarer",
            "Contract", "Result", "Score", "ScoreIMP", "Auction", "Play", "Note", "AuctionTimeTable", "PlayTimeTable",
        };
        /// <summary>Known, and left out: they say who arranged the match and where.</summary>
        private static readonly HashSet<string> LeftOut = new(StringComparer.Ordinal) { "Event", "Site", "Tournament", "Round", "Stage" };

        private static readonly Regex Tag = new(@"^\[([A-Za-z0-9]+) ""(.*)""\]$", Plain);
        /// <summary>One word in a row of an auction, of the play or of a table of times.</summary>
        private static readonly Regex Word = new(@"^(?:=\d+=|\$\d+|[1-7](?:[CDHS]|NT?)|Pass|XX?|AP|[CDHS][2-9TJQKA]|\d+(?:\.\d+)?|[-+*])[!?]{0,2}$", Plain | RegexOptions.IgnoreCase);
        private static readonly Regex Team = new(@"^% (?:Home|Away) team: .+$", Plain);
        private static readonly Regex Fact = new(@"^%   (Robot|Build|Plays|Reads|Sent): +(.+)$", Plain);
        private static readonly Regex Number = new(@"^% (?:Times v\d+ \(seconds with tenths; dummy's cards are declarer's time\)|TimeUsed NS [\d.]+; EW [\d.]+|BoardNumber \d+)$", Plain);
        private static readonly Regex Writer = new(@"^% Written by ABRA [\w.+-]+ - Aagaard's Bridge Robot Arena\.", Plain);
        private static readonly Regex Parameter = new(@"^(?:matchtype|scoring|tournament|ourSystem|theirSystem|ourCarding|theirCarding|playEngine|(?:system|carding)_[^=]+)=", Plain | RegexOptions.IgnoreCase);

        /// <summary>Where the robot is, in "Lia at http://host:1; answered as ...".</summary>
        private static readonly Regex At = new(@" at [A-Za-z][A-Za-z0-9+.-]*://[^\s;]+", Plain);
        /// <summary>
        /// An address in a text: a link, e-mail, a computer on a local network, a number with a port, a file on a computer. A version
        /// such as 2.1.0.0 is none of these.
        /// </summary>
        private static readonly Regex Address = new(
            @"[A-Za-z][A-Za-z0-9+.-]*://[^\s""]+|[^\s@<>""]+@[^\s@<>""]+\.[A-Za-z]{2,}"
            + @"|\b(?:10|127)(?:\.\d{1,3}){3}\b(?::\d+)?|\b192\.168(?:\.\d{1,3}){2}\b(?::\d+)?|\b172\.(?:1[6-9]|2\d|3[01])(?:\.\d{1,3}){2}\b(?::\d+)?"
            + @"|\b\d{1,3}(?:\.\d{1,3}){3}:\d+|\b[A-Za-z]:\\[^\s""]+", Plain);

        internal static string WithoutAddresses(string text) => Address.Replace(text, "(address)");

        /// <summary>The match as it may be shared; null with the reason when the file is not a match ABRA has played.</summary>
        public static (Match? Match, string? Why) From(string pbn)
        {
            var head = new StringBuilder("% PBN 2.1\n% EXPORT\n");
            var boards = new StringBuilder();
            var rooms = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            string? home = null, away = null, board = null;
            bool written = false, inBoards = false, blank = false;
            int line = 0;
            foreach (var raw in pbn.TrimStart('\uFEFF').Split('\n'))
            {
                line++;
                string s = raw.TrimEnd();
                if (s.Length == 0)
                {
                    if (inBoards && !blank) boards.Append('\n');
                    blank = true;
                    continue;
                }
                if (s[0] == '%')
                {
                    if (inBoards)
                    {
                        if (Number.IsMatch(s)) { boards.Append(s).Append('\n'); blank = false; }
                    }
                    else if (!written && Writer.Match(s) is { Success: true } by)
                    {
                        head.Append(by.Value).Append(" Results are PLAYED at the table, not double-dummy.\n").Append(Terms).Append('\n');
                        written = true;
                    }
                    else if (Team.IsMatch(s)) head.Append("%\n").Append(WithoutAddresses(s)).Append('\n');
                    else if (Fact.Match(s) is { Success: true } fact && Told(fact.Groups[1].Value, fact.Groups[2].Value) is { Length: > 0 } told)
                        head.Append("%   ").Append((fact.Groups[1].Value + ":").PadRight(9)).Append(told).Append('\n');
                    continue;
                }
                (inBoards, blank) = (true, false);
                if (s[0] == '[')
                {
                    if (Tag.Match(s) is not { Success: true } tag) return (null, $"Line {line} is not a PBN tag.");
                    string name = tag.Groups[1].Value, value = WithoutAddresses(tag.Groups[2].Value);
                    if (LeftOut.Contains(name)) continue;
                    if (!Tags.Contains(name)) return (null, $"Line {line} has the tag {name}, which ABRA does not write.");
                    if (name == "Board") board = value;
                    else if (name == "HomeTeam") home ??= value;
                    else if (name == "VisitTeam") away ??= value;
                    else if (name == "Room" && board != null)
                        (rooms.TryGetValue(board, out var set) ? set : rooms[board] = new(StringComparer.Ordinal)).Add(value);
                    boards.Append('[').Append(name).Append(" \"").Append(value).Append("\"]\n");
                    continue;
                }
                if (!s.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => Word.IsMatch(w)))
                    return (null, $"Line {line} is not a part of an auction, the play or the times.");
                boards.Append(s).Append('\n');
            }
            if (!written) return (null, "The file does not say that ABRA wrote it.");
            int both = rooms.Values.Count(r => r.Contains("Open") && r.Contains("Closed"));
            if (string.IsNullOrWhiteSpace(home) || string.IsNullOrWhiteSpace(away) || both == 0) return (null, "The file has no board played in both rooms.");
            string played = boards.ToString().TrimEnd('\n') + "\n";
            string print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(played))).ToLowerInvariant();
            return (new(head.Append("%\n").Append(played).ToString(), home, away, both, print), null);
        }

        private static string Told(string label, string value) => label switch
        {
            "Robot" => WithoutAddresses(At.Replace(value, "")),
            // Only the parameters of the Seat Robot API: one of the robot's own may be a key.
            "Sent" => WithoutAddresses(string.Join(" ", value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => Parameter.IsMatch(p)))),
            _ => WithoutAddresses(value),
        };

        /// <summary>"Redoublet-vs-Brill-1a2b3c4d5e6f": letters, digits, - and _ only, so it is safe as a file name anywhere.</summary>
        public static string FileName(Match match) => $"{Safe(match.Home)}-vs-{Safe(match.Away)}-{match.Print[..12]}";

        private static string Safe(string name)
            => new(name.Take(40).Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
    }
}
