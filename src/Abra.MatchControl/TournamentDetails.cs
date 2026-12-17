using System.Globalization;
using System.Text.RegularExpressions;

namespace Abra.MatchControl
{
    /// <summary>
    /// What a match needs to know about the tournament it is part of, as the form or another program gives it
    /// (docs/MatchApi.md). ABRA plays the match; who meets whom, and what a result means, is decided elsewhere, so
    /// any format will do.
    /// </summary>
    public static class TournamentDetails
    {
        private static readonly Regex EventKey = new("^[A-Za-z0-9][A-Za-z0-9-]{1,79}$", RegexOptions.CultureInvariant);

        /// <summary>Puts the fields on <paramref name="job"/>; returns why not, or null.</summary>
        /// <param name="field">A field of the form by its name; empty when it is not there.</param>
        public static string? Read(Func<string, string?> field, MatchJob job, bool hasBridgerezToken)
        {
            string F(string name) => (field(name) ?? "").Trim();
            static bool On(string s) => s is "on" or "true" or "1";

            foreach (string name in new[] { "tournament", "stage", "homeTeam", "awayTeam" })
                if (F(name).Length > 60 || F(name).IndexOfAny(new[] { '"', '\r', '\n', '[', ']' }) >= 0)
                    return $"\"{name}\" can be at most 60 characters, without quotes and square brackets.";

            if (F("reference") is { Length: > 0 } reference)
            {
                if (reference.Length > 100 || reference.Any(char.IsControl)) return "The reference can be at most 100 characters.";
                job.Reference = reference;
            }
            if (F("round") is { Length: > 0 } r)
            {
                if (!int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out int round) || round is < 1 or > 999) return "The round is a number from 1 to 999.";
                job.Round = round;
            }
            if (F("tournament") is { Length: > 0 } tournament) job.Tournament = tournament;
            if (F("tournamentUrl") is { Length: > 0 } page)
            {
                if (page.Length > 500 || !Uri.TryCreate(page, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return "\"tournamentUrl\" is a web address.";
                job.TournamentUrl = u.AbsoluteUri;
            }
            if (F("stage") is { Length: > 0 } stage) job.TournamentStage = Stage(stage);

            string homeTeam = F("homeTeam"), awayTeam = F("awayTeam");
            if (homeTeam.Length > 0 || awayTeam.Length > 0)
            {
                // One name given: the other team goes by its robot's.
                job.TournamentHomeName = homeTeam.Length > 0 ? homeTeam : job.Home;
                job.TournamentAwayName = awayTeam.Length > 0 ? awayTeam : job.Away;
                if (job.TournamentHomeName.Equals(job.TournamentAwayName, StringComparison.OrdinalIgnoreCase)) return "The two teams need different names.";
            }

            if (!Carry(F("homeCarry"), out decimal home) || !Carry(F("awayCarry"), out decimal away))
                return "The carry-over is IMPs from 0 to 1000, for example 12.5.";
            (job.CarryHome, job.CarryAway) = (home, away);

            if (BridgerezEvent(F("bridgerezEvent"), hasBridgerezToken, out string? key) is { } error) return error;
            job.BridgerezEvent = key;
            job.LastMatch = On(F("lastMatch"));
            if (job.LastMatch && key == null) return "\"Last match\" tells BridgeRez that the tournament is over, so it needs a BridgeRez event.";
            return null;
        }

        /// <summary>The BridgeRez event as it is written in the address; null for none. Returns why it cannot be used, or null.</summary>
        public static string? BridgerezEvent(string? text, bool hasToken, out string? key)
        {
            key = (text ?? "").Trim() is { Length: > 0 } t ? t : null;
            if (key == null) return null;
            if (!EventKey.IsMatch(key)) return "A BridgeRez event is letters, digits and hyphens, for example robots-my-cup.";
            return hasToken ? null : "There is no BridgeRez token. Put BRIDGEREZ_TOKEN in .env and start ABRA again (docker compose up -d).";
        }

        /// <summary>A stage as BridgeRez reads it ("Semi-final" -> "semifinal", "Round robin" -> "round_robin"); any other in small letters.</summary>
        public static string Stage(string text)
        {
            string s = Regex.Replace(text.Trim().ToLowerInvariant(), @"[\s-]+", "_");
            return s switch
            {
                "quarter_final" or "quarter_finals" or "quarterfinals" => "quarterfinal",
                "semi_final" or "semi_finals" or "semifinals" => "semifinal",
                "finals" => "final",
                _ => s,
            };
        }

        /// <summary>A stage as people read it: "round_robin" -> "Round robin".</summary>
        public static string StageText(string stage)
        {
            string s = stage switch { "quarterfinal" => "quarter-final", "semifinal" => "semi-final", _ => stage.Replace('_', ' ') };
            return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
        }

        /// <summary>"Winter Cup, Swiss, round 3: A v B", the title of a match that was given none. Null when it is in no tournament.</summary>
        public static string? Title(MatchJob job)
        {
            if (job.Tournament == null) return null;
            return job.Tournament + (job.TournamentStage is { } s ? ", " + StageText(s) : "") + (job.Round > 0 ? $", round {job.Round}" : "")
                + $": {job.TournamentHomeName ?? job.Home} v {job.TournamentAwayName ?? job.Away}";
        }

        /// <summary>The result with the carry-over in it, as every page shows it: "23.5 - 10".</summary>
        public static string Score(MatchJob job)
            => string.Create(CultureInfo.InvariantCulture, $"{(job.HomeImps ?? 0) + job.CarryHome:0.##} - {(job.AwayImps ?? 0) + job.CarryAway:0.##}");

        private static bool Carry(string text, out decimal imps)
        {
            imps = 0;
            if (text.Length == 0) return true;
            return decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out imps) && imps is >= 0 and <= 1000;
        }
    }
}
