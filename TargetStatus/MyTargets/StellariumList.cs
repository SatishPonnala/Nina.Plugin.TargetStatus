using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>
    /// Stellarium's observing lists: one in a .sol file, or all of them in an .ol file or its observingList.json. An object has its
    /// position (J2000) only if Stellarium was set to store it; otherwise just its designation, which is looked up in NINA's catalogue.
    /// </summary>
    public static class StellariumList {
        private const string Lists = "observingLists", FilePrefix = "observingList_";

        /// <summary>
        /// Stellarium only finds names spelt like these. One with "marker" in it, it puts on the sky as a marker at the position in the
        /// list, and for any other it goes to the nearest star.
        /// </summary>
        private static readonly Regex Designation = new(@"\b((M|NGC|IC|C|B|VDB|RCW|LDN|LBN|CR|MEL|PGC|UGC|ARP)\s*\d+|SH\s*2-\s*\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private const string Marker = " (marker)";

        #region Reading

        internal static bool IsOne(JsonElement root) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(Lists, out var lists) && lists.ValueKind == JsonValueKind.Object;

        /// <summary>The objects of every list in the file; one that can't be used has its name and the reason.</summary>
        /// <param name="find">Looks a name up.</param>
        internal static List<ImportedTarget> Read(JsonElement root, Func<string, CatalogueAnswer> find) =>
            root.GetProperty(Lists).EnumerateObject().Where(l => l.Value.ValueKind == JsonValueKind.Object && l.Value.TryGetProperty("objects", out var o) && o.ValueKind == JsonValueKind.Array)
                .SelectMany(l => l.Value.GetProperty("objects").EnumerateArray()).Where(o => o.ValueKind == JsonValueKind.Object).Select(o => ReadObject(o, find)).ToList();

        private static ImportedTarget ReadObject(JsonElement o, Func<string, CatalogueAnswer> find) {
            string Text(string property) => o.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString().Trim() : "";
            string designation = Text("designation"), name = Text("name"), ra = Text("ra"), dec = Text("dec");
            if (designation.EndsWith(Marker, StringComparison.OrdinalIgnoreCase)) { designation = designation[..^Marker.Length]; }
            if (designation.Length == 0) { designation = name; }
            // "Sh2-155 Cave Nebula" says more than "Sh2-155"; "Andromeda Galaxy" wouldn't be recognised as "M 31".
            string shown = name.Contains(designation, StringComparison.OrdinalIgnoreCase) ? name : designation;
            if (shown.Length == 0) { shown = "Unnamed object"; }
            ImportedTarget Not(string why) => ImportedTarget.None(why) with { Name = shown };

            if (Text("type") is "Planet" or "Comet" or "MinorPlanet" or "Satellite") { return Not("it moves across the sky, so it has no fixed position"); }
            if (ra.Length > 0 && dec.Length > 0) {
                var read = TargetInput.Parse($"{ra}, {dec}");
                return read.Kind == InputKind.Coordinates ? new ImportedTarget(shown, read.RaHours, read.DecDegrees) : Not($"its position, {ra} {dec}, can't be read");
            }
            if (designation.Length == 0) { return Not("it has no position"); }
            return find(designation).Object is { } found ? new ImportedTarget(shown, found.RaHours, found.DecDegrees)
                : Not("the list has no position for it, and it isn't in NINA's catalogue");
        }

        #endregion

        #region Writing

        /// <summary>
        /// Writes targets as one list, named after the file. Replacing a file keeps its list's identity, so Stellarium offers to replace
        /// the list too when it is imported again. A list has no place for the rotation.
        /// </summary>
        /// <param name="find">Looks a name up.</param>
        public static void Write(string path, IEnumerable<ImportedTarget> targets, Func<string, CatalogueAnswer> find, DateTime now) {
            string name = Path.GetFileNameWithoutExtension(path), time = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (name.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase) && name.Length > FilePrefix.Length) { name = name[FilePrefix.Length..]; }
            var (id, created) = Existing(path) ?? (Guid.NewGuid().ToString("B"), time);
            var file = new Dictionary<string, object> {
                ["defaultListOlud"] = "",
                [Lists] = new Dictionary<string, object> {
                    [id] = new Dictionary<string, object> {
                        ["creation date"] = created, ["description"] = "", ["last edit"] = time, ["name"] = name,
                        ["objects"] = targets.Select(t => Object(t, find)).ToList(), ["sorting"] = "",
                    },
                },
                ["shortName"] = "Observing list for Stellarium",
                ["version"] = "2.1",
            };
            // Stellarium writes ° and accents as they are.
            string json = JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            File.WriteAllText(path + ".tmp", json);
            File.Move(path + ".tmp", path, overwrite: true);
        }

        private static (string Id, string Created)? Existing(string path) {
            try {
                if (!File.Exists(path)) { return null; }
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (!IsOne(document.RootElement)) { return null; }
                var list = document.RootElement.GetProperty(Lists).EnumerateObject().Single();
                return (list.Name, list.Value.GetProperty("creation date").GetString());
            } catch (Exception) { return null; } // it is replaced anyway
        }

        private static Dictionary<string, object> Object(ImportedTarget t, Func<string, CatalogueAnswer> find) {
            var (designation, o) = DesignationOf(t, find);
            return new Dictionary<string, object> {
                ["constellation"] = Constellation(o?.Constellation), ["dec"] = Dec(t.DecDegrees), ["designation"] = designation ?? (t.Name.Contains("marker", StringComparison.OrdinalIgnoreCase) ? t.Name : t.Name + Marker),
                ["fov"] = 5.0, // how far to zoom in, where Stellarium is set to use it
                ["isVisibleMarker"] = true, ["jd"] = 0, ["landscapeID"] = "", ["location"] = "", ["magnitude"] = "—",
                ["name"] = t.Name, ["nameI18n"] = t.Name, ["objtype"] = "", ["ra"] = Ra(t.RaHours), ["type"] = designation == null ? "CustomObject" : "Nebula",
            };
        }

        /// <summary>
        /// The designation Stellarium knows the target by; null where it is a place of its own, such as a mosaic panel. The object is
        /// the one in NINA's catalogue at that place, if any.
        /// </summary>
        private static (string Designation, CatalogueObject Object) DesignationOf(ImportedTarget t, Func<string, CatalogueAnswer> find) {
            var written = Designation.Match(t.Name);
            var o = find(t.Name).Object;
            if (o != null && TargetImport.Distance(t, new ImportedTarget(o.Id, o.RaHours, o.DecDegrees)) > 0.1) { o = null; }
            if (written.Success && written.Length == t.Name.Length) { return (t.Name, o); }
            if (o == null || IsPart(t.Name)) { return (null, o); }
            if (written.Success) { return (written.Value, o); }
            return (Designation.Match(o.Id) is { Success: true } id && id.Length == o.Id.Length ? o.Id : null, o);
        }

        /// <summary>The name is of a piece of the object, such as a mosaic panel: it says so, or has a number besides the designation's.</summary>
        private static bool IsPart(string name) =>
            Regex.IsMatch(name, @"\b(panel|tile|mosaic)", RegexOptions.IgnoreCase) || (Designation.Match(name) is { Success: true } m && name.Remove(m.Index, m.Length).Any(char.IsDigit));

        /// <summary>The designation in a name, if the name is of the whole object; otherwise null.</summary>
        internal static string ObjectIn(string name) => Designation.Match(name) is { Success: true } m && !IsPart(name) ? m.Value : null;

        /// <summary>"CEP" as "Cep", "CMA" as "CMa".</summary>
        private static string Constellation(string code) => code is not { Length: 3 } ? "" : code.ToUpperInvariant() switch {
            "CVN" => "CVn", "CMA" => "CMa", "CMI" => "CMi", "CRA" => "CrA", "CRB" => "CrB", "LMI" => "LMi", "PSA" => "PsA", "TRA" => "TrA", "UMA" => "UMa", "UMI" => "UMi",
            var c => c[0] + c[1..].ToLowerInvariant(),
        };

        /// <summary>"4h19m51.60s".</summary>
        private static string Ra(double hours) {
            long s = (long)Math.Round(hours * 360000) % (24 * 360000L);
            return string.Format(CultureInfo.InvariantCulture, "{0}h{1:00}m{2:00.00}s", s / 360000, s / 6000 % 60, s % 6000 / 100.0);
        }

        /// <summary>"+53°09'37.0"".</summary>
        private static string Dec(double degrees) {
            long s = (long)Math.Round(Math.Abs(degrees) * 36000);
            return string.Format(CultureInfo.InvariantCulture, "{0}{1:00}°{2:00}'{3:00.0}\"", degrees < 0 && s > 0 ? "-" : "+", s / 36000, s / 600 % 60, s % 600 / 10.0);
        }

        #endregion
    }
}
