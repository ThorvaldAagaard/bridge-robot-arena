using System.Diagnostics.CodeAnalysis;

namespace Abra.Cli
{
    /// <summary>
    /// Command-line argument validation shared by every Brill CLI tool. Linked into each tool's
    /// project as source (<c>&lt;Compile Include="..\Shared\CliArgs.cs" /&gt;</c>) rather than
    /// shipped as an assembly, so it adds no reference or dependency to anything.
    ///
    /// <para>The rule it enforces: <b>a run that was asked for something we don't understand is
    /// refused, not reinterpreted.</b> Every tool here used to end its parse with a silent
    /// fall-through -- an unmatched token was simply dropped -- so a mistyped flag produced a
    /// successful-looking run that did something else entirely. `-training` (one dash) is not
    /// `--training`, so `Brill.ConsoleApp -n 200000 -training` bid 200,000 RANDOM deals with
    /// nothing in the output saying so; a typo'd `--dry-run` made RuleUpdater WRITE to the
    /// bidding JSON instead of previewing. A refused run costs a retype. A misread one costs
    /// the run, and sometimes the files it wrote.</para>
    ///
    /// <para>The same reasoning covers a known flag with a missing or malformed operand
    /// (`-n foo`, a trailing `--target`): a flag that cannot be honoured is an error, never a
    /// silent revert to the default.</para>
    /// </summary>
    public static class CliArgs
    {
        /// <summary>
        /// Exit code for a usage error, kept distinct from the 1 these tools already return for
        /// runtime failures (file not found, load failed) so a script can tell "you called me
        /// wrong" from "the work failed".
        /// </summary>
        public const int UsageExitCode = 2;

        /// <summary>
        /// The tool's usage printer, shown after the error message. Tools that set it get their
        /// own help text; the rest get a pointer to <c>--help</c>.
        /// </summary>
        public static Action? UsagePrinter { get; set; }

        /// <summary>Refuse the run. Reports the mistake before any work is done.</summary>
        [DoesNotReturn]
        public static void Fail(string message)
        {
            Console.Error.WriteLine($"Error: {message}");
            if (UsagePrinter is not null)
            {
                Console.Error.WriteLine();
                UsagePrinter();
            }
            else
            {
                Console.Error.WriteLine("Run with --help for usage.");
            }
            Environment.Exit(UsageExitCode);
            throw new InvalidOperationException(); // unreachable; keeps flow analysis happy
        }

        /// <summary>
        /// Does this token read as a flag rather than a value? A leading '-' followed by a digit
        /// is a negative number, not a flag. <paramref name="slashFlags"/> adds the Windows-style
        /// '/v' form -- opt-in, because a bare '/' otherwise makes a Unix-style path look like a flag.
        /// </summary>
        public static bool LooksLikeFlag(string token, bool slashFlags = false)
        {
            if (token.Length < 2) return false;
            // No flag name contains whitespace, so a token that does is one quoted operand -- an
            // argument line handed on to another program ("--type_of_game IMP" for
            // Abra.SeatMatch --away-exe-args), not the next flag.
            if (token.Any(char.IsWhiteSpace)) return false;
            if (token[0] == '-') return !char.IsDigit(token[1]);
            // A '/'-led token is only a flag if nothing about it says "path": '/v' is a flag,
            // '/tmp/rules.json' is a file. Without that test, enabling the Windows-style form
            // would make a POSIX path unusable as a positional.
            return slashFlags && token[0] == '/' && token.IndexOfAny(new[] { '/', '\\', '.' }, 1) < 0;
        }

        /// <summary>
        /// " Did you mean --training?", or "" when nothing is close. The case this exists for is a
        /// long flag given one dash; the dash- and case-insensitive comparison also catches `--n`
        /// and `--Training`.
        /// </summary>
        public static string NearestFlagHint(string arg, IEnumerable<string> knownFlags)
        {
            string bare = Normalize(arg);
            if (bare.Length == 0) return "";

            // Exact match once the dashes and case are stripped: `-training`/`--Training`/
            // `--dryrun` all land on their real flag.
            foreach (string flag in knownFlags)
            {
                if (Normalize(flag) == bare)
                    return $" Did you mean {flag}?";
            }
            // Then a single-character slip (`--engine` for `--engines`, `--stric` for `--strict`).
            foreach (string flag in knownFlags)
            {
                if (WithinOneEdit(Normalize(flag), bare))
                    return $" Did you mean {flag}?";
            }
            return "";

            static string Normalize(string s) =>
                s.TrimStart('-', '/').Replace("-", "").Replace("_", "").ToLowerInvariant();

            // True when `a` and `b` differ by at most one insertion, deletion or substitution.
            static bool WithinOneEdit(string a, string b)
            {
                if (a.Length < b.Length) (a, b) = (b, a);
                if (a.Length - b.Length > 1 || a.Length == 0) return false;

                int i = 0, j = 0;
                bool spent = false;
                while (i < a.Length && j < b.Length)
                {
                    if (a[i] == b[j]) { i++; j++; continue; }
                    if (spent) return false;
                    spent = true;
                    i++;                          // consume from the longer side...
                    if (a.Length == b.Length) j++; // ...and from both when it's a substitution
                }
                return true;
            }
        }

        /// <summary>
        /// One up-front pass over the whole command line: every token must be a known flag, the
        /// operand of a flag that takes one, or a permitted positional. Anything else refuses the
        /// run. Tools keep their existing parsing after this call -- the pass is a gate, not a
        /// replacement, so it can be added without restructuring a parser.
        /// </summary>
        /// <param name="comparer">
        /// How flag names are matched. Defaults to Ordinal (exact), which MUST match how the tool
        /// itself compares them: validating case-insensitively in front of a case-sensitive parser
        /// would accept `--Training` here and then silently drop it there -- the very bug this
        /// guards against. Pass OrdinalIgnoreCase only for tools that genuinely accept any case.
        /// </param>
        public static void Validate(
            string[] args,
            string[] knownFlags,
            string[]? flagsTakingValue = null,
            int maxPositionals = int.MaxValue,
            bool slashFlags = false,
            StringComparer? comparer = null)
        {
            comparer ??= StringComparer.Ordinal;
            int positionals = 0;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];

                if (!LooksLikeFlag(a, slashFlags))
                {
                    positionals++;
                    if (positionals > maxPositionals)
                    {
                        Fail(maxPositionals == 0
                            ? $"Unexpected argument '{a}' -- this command takes no positional arguments."
                            : $"Unexpected argument '{a}' -- this command takes at most {maxPositionals} "
                              + $"positional argument{(maxPositionals == 1 ? "" : "s")}.");
                    }
                    continue;
                }

                if (!knownFlags.Contains(a, comparer))
                    Fail($"Unknown argument '{a}'.{NearestFlagHint(a, knownFlags)}");

                if (flagsTakingValue is null || !flagsTakingValue.Contains(a, comparer))
                    continue;

                if (i + 1 >= args.Length)
                    Fail($"{a} requires a value.");
                if (LooksLikeFlag(args[i + 1], slashFlags))
                    Fail($"{a} requires a value, but is followed by '{args[i + 1]}'.");
                i++; // the operand is accounted for -- it is not a positional
            }
        }

        /// <summary>
        /// The operand of <c>args[i]</c>, advancing past it. Errors when the flag is last on the
        /// line or is followed by another flag (`-n --training` is a missing count, not a count
        /// of "--training").
        /// </summary>
        public static string RequireValue(string[] args, ref int i, bool slashFlags = false)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
                Fail($"{flag} requires a value.");
            string value = args[i + 1];
            if (LooksLikeFlag(value, slashFlags))
                Fail($"{flag} requires a value, but is followed by '{value}'.");
            i++;
            return value;
        }

        /// <summary>Integer operand of <c>args[i]</c>, within [min, max].</summary>
        public static int RequireInt(string[] args, ref int i, int min = int.MinValue, int max = int.MaxValue)
        {
            string flag = args[i];
            return ParseInt(flag, RequireValue(args, ref i), min, max);
        }

        /// <summary>
        /// <paramref name="value"/> as an integer within [min, max], or a refused run. For parsers
        /// that already have the operand in hand (an <c>Array.FindIndex</c> lookup, a positional).
        /// </summary>
        public static int ParseInt(string flag, string value, int min = int.MinValue, int max = int.MaxValue)
        {
            if (!int.TryParse(value, out int parsed))
                Fail($"{flag} expects a whole number, got '{value}'.");
            else if (parsed < min || parsed > max)
            {
                Fail(max == int.MaxValue
                    ? $"{flag} expects a value of {min} or more, got '{value}'."
                    : $"{flag} expects a value between {min} and {max}, got '{value}'.");
            }
            return parsed;
        }

        /// <summary>
        /// <paramref name="value"/> as a double, or a refused run. Parsed with the INVARIANT
        /// culture so "0.2" means two tenths on a machine whose locale uses the comma as the
        /// decimal separator -- a flag value is written the same way in every shell.
        /// </summary>
        public static double ParseDouble(string flag, string value,
            double min = double.NegativeInfinity, double max = double.PositiveInfinity)
        {
            if (!double.TryParse(value, System.Globalization.NumberStyles.Float,
                                 System.Globalization.CultureInfo.InvariantCulture, out double parsed))
                Fail($"{flag} expects a number, got '{value}'.");
            else if (parsed < min || parsed > max)
                Fail($"{flag} expects a value between {min} and {max}, got '{value}'.");
            return parsed;
        }

        /// <summary>
        /// <paramref name="value"/> as one of <paramref name="allowed"/> (case-insensitive), or a
        /// refused run listing what is accepted. For enum-ish operands (`--sort imp`, an engine
        /// name, a severity) whose parsers otherwise fall back to a default on a typo.
        /// </summary>
        public static string ParseChoice(string flag, string value, params string[] allowed)
        {
            foreach (string option in allowed)
            {
                if (string.Equals(option, value, StringComparison.OrdinalIgnoreCase))
                    return option;
            }
            Fail($"{flag} expects one of {string.Join(", ", allowed)}, got '{value}'.");
            return "";
        }

        /// <summary>
        /// Refuse a subcommand given the wrong number of operands -- the positional counterpart of
        /// <see cref="Validate"/>, for the `verb arg arg` tools.
        /// </summary>
        public static void RequireArgCount(string command, string[] operands, int min, int max, string usage)
        {
            if (operands.Length < min)
                Fail($"'{command}' requires {(min == max ? $"{min}" : $"at least {min}")} argument{(min == 1 ? "" : "s")}. Usage: {usage}");
            if (operands.Length > max)
                Fail($"'{command}' takes at most {max} argument{(max == 1 ? "" : "s")}, got {operands.Length}. Usage: {usage}");
        }
    }
}
