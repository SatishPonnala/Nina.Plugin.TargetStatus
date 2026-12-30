using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nina.Plugin.TargetStatus.MyTargets {

    public enum InputKind { Empty, Coordinates, Name, Invalid }

    /// <summary>What was typed: coordinates (J2000), a name still to be looked up, or something wrong and why.</summary>
    public sealed record TargetInput(InputKind Kind) {
        public double RaHours { get; init; }
        public double DecDegrees { get; init; }
        public string Name { get; init; }
        /// <summary>What is wrong, or a remark about how the coordinates were read.</summary>
        public string Message { get; init; }

        private static TargetInput Invalid(string why) => new(InputKind.Invalid) { Message = why };

        /// <summary>
        /// Reads "22h 57m 26s · +62° 33′ 25″", "22 57 26.4, +62 33 25.2", "22:57:26.4 +62:33:25.2" (hours), or "344.36, 62.557"
        /// (degrees). Anything that isn't made of numbers and their units is a name.
        /// </summary>
        public static TargetInput Parse(string text) {
            if (string.IsNullOrWhiteSpace(text)) { return new TargetInput(InputKind.Empty); }
            string c = Plain(text);
            if (!LooksLikeCoordinates(c)) {
                return Regex.IsMatch(c, @"^[\s\d.,+\-]+$") ? Invalid("Give both right ascension and declination, for example 344.36, 62.557.")
                                                             : new TargetInput(InputKind.Name) { Name = Regex.Replace(text.Trim(), @"\s+", " ") };
            }
            if (Regex.IsMatch(text, @"\bJNOW\b", RegexOptions.IgnoreCase)) { return Invalid("Give J2000 coordinates, not JNOW."); }
            var (ra, dec, problem) = Split(c);
            if (problem != null) { return Invalid(problem); }
            var (hours, inDegrees, raProblem) = Angle(ra, isRa: true);
            if (raProblem != null) { return Invalid(raProblem); }
            var (degrees, _, decProblem) = Angle(dec, isRa: false);
            if (decProblem != null) { return Invalid(decProblem); }
            return new TargetInput(InputKind.Coordinates) {
                RaHours = hours, DecDegrees = degrees,
                Message = inDegrees && hours * 15 <= 24 ? "Right ascension was read as degrees; for hours, write it as in 5.5h." : null,
            };
        }

        /// <summary>One character for each kind of mark, and no labels.</summary>
        private static string Plain(string text) {
            var s = Regex.Replace(text, "[\u2212\u2010-\u2015]", "-");
            s = Regex.Replace(s, "[\u2032\u2018\u2019\u02B9\u00B4`]", "'");
            s = Regex.Replace(s, "[\u2033\u201C\u201D\u02BA]", "\"").Replace("''", "\"");
            s = Regex.Replace(s, "[\u00BA\u02DA]", "\u00B0");
            s = Regex.Replace(s, "[\u00B7\u2022|;/]", ",");
            s = s.Replace('\u02B0', 'h').Replace('\u1D50', 'm').Replace('\u02E2', 's');
            s = Regex.Replace(s, @"^\s*(sexagesimal|decimal(\s+degrees)?|coordinates?|coords?|position)\s*[:=]?", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"[()\[\]]", " ");
            s = Regex.Replace(s, @"\b(J2000(\.0)?|JNOW|ICRS|FK5)\b", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"(\bRA\b|\u03B1)\s*[:=]?", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"(\b(Dec|Decl|DE)\b\.?|\u03B4)\s*[:=]?", ",", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ");
            return Regex.Replace(s, @"(\s*,\s*)+", ",").Trim(' ', ',');
        }

        /// <summary>Two numbers or more, and otherwise only marks and unit letters, each after its number.</summary>
        private static bool LooksLikeCoordinates(string c) =>
            Regex.IsMatch(c, @"^[+-]?\s*[\d.]") && Regex.IsMatch(c, "^[\\s\\d.,+\\-:\u00B0'\"hmsd]*$", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(c, @"(?<![\d.]\s*)[hmsd]", RegexOptions.IgnoreCase) && Regex.Matches(c, @"\d+(\.\d*)?|\.\d+").Count >= 2;

        private const string Number = "(?<sign>[+-]?)\\s*(?<value>\\d+(\\.\\d*)?|\\.\\d+)\\s*(?<unit>[hmsd\u00B0'\":]?)";

        /// <summary>Where right ascension ends: at a comma, at the declination's sign or degree mark, or else half way.</summary>
        private static (string Ra, string Dec, string Problem) Split(string c) {
            var parts = c.Split(',');
            if (parts.Length == 2) { return (parts[0], parts[1], null); }
            c = c.Replace(',', ' ');
            var numbers = Regex.Matches(c, Number, RegexOptions.IgnoreCase).ToList();
            var second = numbers.Skip(1).FirstOrDefault(m => m.Groups["sign"].Length > 0)
                      ?? numbers.Skip(1).FirstOrDefault(m => m.Groups["unit"].Value is "\u00B0" or "d" or "D")
                      ?? (numbers.Count % 2 == 0 ? numbers[numbers.Count / 2] : null);
            return second == null ? (null, null, "It isn't clear where right ascension ends. Put a comma before the declination.")
                                  : (c[..second.Index], c[second.Index..], null);
        }

        /// <returns>Hours for right ascension, degrees for declination.</returns>
        private static (double Value, bool InDegrees, string Problem) Angle(string text, bool isRa) {
            string what = isRa ? "Right ascension" : "Declination";
            (double, bool, string) Bad(string why) => (0, false, why);
            var numbers = Regex.Matches(text, Number, RegexOptions.IgnoreCase).ToList();
            if (numbers.Count == 0) { return Bad($"{what} is missing."); }
            if (Regex.Replace(text, Number, "", RegexOptions.IgnoreCase).Trim().Length > 0 || numbers.Skip(1).Any(n => n.Groups["sign"].Length > 0)) { return Bad($"{what} can't be read."); }
            if (numbers.Count > 3) { return Bad($"{what} has too many numbers. Use a dot for decimals and a comma only between the two coordinates."); }

            var units = numbers.Select(n => n.Groups["unit"].Value.ToLowerInvariant()).ToList();
            string[][] expected = { new[] { "", ":", "\u00B0", "d", "h" }, new[] { "", ":", "'", "m" }, new[] { "", "\"", "s" } };
            for (int i = 0; i < units.Count; i++) {
                if (!expected[i].Contains(units[i]) || (units[i] == "h" && !isRa)) { return Bad($"{what} has an unexpected \"{units[i]}\"."); }
            }
            var values = numbers.Select(n => double.Parse(n.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToList();
            if (numbers.Take(numbers.Count - 1).Any(n => n.Groups["value"].Value.Contains('.'))) { return Bad($"{what}: only its last number can have decimals."); }
            for (int i = 1; i < values.Count; i++) {
                if (values[i] >= 60) { return Bad($"{what}: {(i == 1 ? "minutes" : "seconds")} must be under 60."); }
            }

            bool negative = numbers[0].Groups["sign"].Value == "-";
            double value = values.Select((v, i) => v / Math.Pow(60, i)).Sum();
            if (!isRa) { return value > 90 ? Bad("Declination must be between \u221290\u00B0 and +90\u00B0.") : (negative ? -value : value, true, null); }
            if (negative) { return Bad("Right ascension can't be negative."); }
            bool degrees = units[0] is "\u00B0" or "d" || (values.Count == 1 && units[0] != "h");
            if (degrees) { return value >= 360 ? Bad("Right ascension must be under 360\u00B0.") : (value / 15, true, null); }
            return value >= 24 ? Bad("Right ascension must be under 24 hours. In degrees, give one number, for example 344.36.") : (value, false, null);
        }

        /// <summary>"22h 57m 26.40s · +62° 33′ 25.2″", which <see cref="Parse"/> reads back.</summary>
        public static string Format(double raHours, double decDegrees) {
            var inv = CultureInfo.InvariantCulture;
            long ra = (long)Math.Round(raHours * 360000) % (24 * 360000L), dec = (long)Math.Round(Math.Abs(decDegrees) * 36000);
            return string.Format(inv, "{0:00}h {1:00}m {2:00.00}s \u00B7 {3}{4:00}\u00B0 {5:00}\u2032 {6:00.0}\u2033", ra / 360000, ra / 6000 % 60, ra % 6000 / 100.0,
                                 decDegrees < 0 && dec > 0 ? "\u2212" : "+", dec / 36000, dec / 600 % 60, dec % 600 / 10.0);
        }

        /// <summary>"344.3600°, +62.5570°".</summary>
        public static string FormatDegrees(double raHours, double decDegrees) =>
            string.Format(CultureInfo.InvariantCulture, "{0:0.0000}\u00B0, {1:+0.0000;\u22120.0000}\u00B0", raHours * 15, decDegrees);
    }
}
