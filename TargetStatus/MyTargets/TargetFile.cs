using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>
    /// Reads the targets in an observing list of Stellarium's (see <see cref="StellariumList"/>), or in a file NINA saved: a target or a whole sequence of the advanced sequencer (.json), or a target or target set
    /// of the simple one (.xml, .ninaTargetSet). A frame sent from Framing to a sequencer has its position and rotation in these.
    /// </summary>
    public static class TargetFile {
        /// <summary>For a file dialog.</summary>
        public const string Filter = "Targets, sequences and observing lists|*.json;*.xml;*.ninaTargetSet;*.sol;*.ol|NINA targets and sequences|*.json;*.xml;*.ninaTargetSet|Stellarium observing lists|*.sol;*.ol;*.json|All files|*.*";

        /// <summary>Every target with a position, each once; one without a name gets the file's. Those left at 0h, 0° are placeholders, as in templates. Those of an observing list that can't be used have a problem instead of a position.</summary>
        /// <param name="find">Looks a name up, for an observing list without positions.</param>
        /// <exception cref="FormatException">It isn't such a file.</exception>
        public static IReadOnlyList<ImportedTarget> Read(string path, Func<string, CatalogueAnswer> find) {
            string text = File.ReadAllText(path).TrimStart();
            List<ImportedTarget> found;
            try {
                found = (text.StartsWith('<') ? FromXml(XDocument.Parse(text)) : FromJson(text, find)).ToList();
            } catch (Exception ex) when (ex is JsonException or XmlException or InvalidOperationException or FormatException) {
                throw new FormatException("It isn't a target or sequence file saved by NINA, or an observing list of Stellarium's.", ex);
            }
            string fallback = Path.GetFileNameWithoutExtension(path);
            return found.Where(t => t.Problem != null || t.RaHours is >= 0 and < 24 && t.DecDegrees is >= -90 and <= 90 && (t.RaHours != 0 || t.DecDegrees != 0))
                        .Select(t => t with { Name = string.IsNullOrWhiteSpace(t.Name) ? fallback : t.Name.Trim() }).Distinct().ToList();
        }

        private static ImportedTarget Target(string name, double ra, double dec, double? positionAngle, double? oldRotation) {
            // Older files have the rectangle's rotation, which turns the other way round.
            double rotation = (positionAngle ?? 360 - oldRotation ?? 0) % 360;
            return new ImportedTarget(name, ra, dec) { Rotation = !double.IsFinite(rotation) ? 0 : rotation < 0 ? rotation + 360 : rotation };
        }

        /// <summary>The sign is of the whole declination: −0° 30′ has it only in <paramref name="negative"/>.</summary>
        private static double Sexagesimal(double whole, double minutes, double seconds, bool negative = false) =>
            (negative || whole < 0 ? -1 : 1) * (Math.Abs(whole) + Math.Abs(minutes) / 60 + Math.Abs(seconds) / 3600);

        #region Advanced sequencer

        private static List<ImportedTarget> FromJson(string text, Func<string, CatalogueAnswer> find) {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 1000 }); // sequences are deeply nested
            if (StellariumList.IsOne(document.RootElement)) { return StellariumList.Read(document.RootElement, find); }
            var found = new List<ImportedTarget>();
            void Walk(JsonElement e) {
                if (e.ValueKind == JsonValueKind.Array) { foreach (var item in e.EnumerateArray()) { Walk(item); } }
                if (e.ValueKind != JsonValueKind.Object) { return; }
                if (e.TryGetProperty("TargetName", out var name) && e.TryGetProperty("InputCoordinates", out var c) && c.ValueKind == JsonValueKind.Object) {
                    double N(string p) => Number(c, p) ?? 0;
                    found.Add(Target(name.ValueKind == JsonValueKind.String ? name.GetString() : null, Sexagesimal(N("RAHours"), N("RAMinutes"), N("RASeconds")),
                        Sexagesimal(N("DecDegrees"), N("DecMinutes"), N("DecSeconds"), c.TryGetProperty("NegativeDec", out var n) && n.ValueKind == JsonValueKind.True),
                        Number(e, "PositionAngle"), Number(e, "Rotation")));
                    return;
                }
                foreach (var p in e.EnumerateObject()) { Walk(p.Value); }
            }
            Walk(document.RootElement);
            return found;
        }

        private static double? Number(JsonElement e, string property) => e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        #endregion

        #region Simple sequencer

        private static IEnumerable<ImportedTarget> FromXml(XDocument document) {
            var lists = document.Descendants("CaptureSequenceList").ToList();
            if (lists.Count == 0) { throw new FormatException(); }
            return lists.Select(e => {
                double? N(string attribute) => (string)e.Attribute(attribute) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : null;
                // The position itself, RA in hours. NINA can save the separate fields without the sign when it is within a degree of the equator.
                double? C(string element) => (double?)e.Element("Coordinates")?.Element(element);
                return Target((string)e.Attribute("TargetName"), C("RA") ?? Sexagesimal(N("RAHours") ?? 0, N("RAMinutes") ?? 0, N("RASeconds") ?? 0),
                    C("Dec") ?? Sexagesimal(N("DecDegrees") ?? 0, N("DecMinutes") ?? 0, N("DecSeconds") ?? 0, string.Equals((string)e.Attribute("NegativeDec"), "true", StringComparison.OrdinalIgnoreCase)),
                    N("PositionAngle"), N("Rotation"));
            });
        }

        #endregion
    }
}
