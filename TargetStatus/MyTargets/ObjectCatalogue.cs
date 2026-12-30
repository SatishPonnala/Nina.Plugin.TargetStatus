using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>An object of NINA's catalogue (J2000).</summary>
    public sealed record CatalogueObject(string Id, double RaHours, double DecDegrees, string Type, string Constellation) {
        /// <summary>"Sh2-155, bright nebula in CEP".</summary>
        public string Text => $"{Id}, {TypeText}{(string.IsNullOrEmpty(Constellation) ? "" : $" in {Constellation}")}";

        private string TypeText => Type switch {
            "GALXY" => "galaxy", "GALCL" => "galaxy cluster", "BRTNB" => "bright nebula", "DRKNB" => "dark nebula", "PLNNB" => "planetary nebula",
            "OPNCL" => "open cluster", "GLOCL" => "globular cluster", "CL+NB" => "cluster with nebula", "SNREM" => "supernova remnant", _ => "object",
        };
    }

    /// <summary>The object found, or why none was.</summary>
    public sealed record CatalogueAnswer(CatalogueObject Object, string Problem);

    /// <summary>
    /// Finds objects by designation or common name in the catalogue NINA installs (NINA.sqlite, some 17,000 objects), read once and
    /// read-only. Works offline. "Sh2-155 Cave Nebula" is found by the designation in it.
    /// </summary>
    public sealed class ObjectCatalogue {
        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "NINA.sqlite");

        private readonly Lazy<Dictionary<string, List<CatalogueObject>>> index;

        public ObjectCatalogue(string path = null) {
            // PublicationOnly: a failure (a locked file) isn't kept, and the next lookup tries again.
            index = new(() => Load(path ?? DefaultPath), System.Threading.LazyThreadSafetyMode.PublicationOnly);
        }

        /// <summary>Reads the catalogue on first use, so not on the UI thread. Throws if it can't be read.</summary>
        public CatalogueAnswer Find(string text) {
            var words = Regex.Split(Alias((text ?? "").Trim()), @"\s+").Where(w => w.Length > 0).ToList();
            if (words.Count == 0) { return new CatalogueAnswer(null, "Nothing to look up."); }
            // The whole text first, then the longest run of words in it with a number: "M 31" of "M 31 panel 2".
            var tries = new List<string> { string.Join(" ", words) };
            for (int start = 0; start < words.Count; start++) {
                for (int count = words.Count - start; count > 0; count--) {
                    var part = string.Join(" ", words.Skip(start).Take(count));
                    if (count < words.Count && part.Any(char.IsDigit) && part.Any(char.IsLetter)) { tries.Add(part); }
                }
            }
            foreach (var part in tries) {
                if (!index.Value.TryGetValue(Key(part), out var found) && !index.Value.TryGetValue(Key(Regex.Replace(part, @"^C\s*(?=\d)", "Caldwell ", RegexOptions.IgnoreCase)), out found)) { continue; }
                return found.Count == 1 ? new CatalogueAnswer(found[0], null)
                    : new CatalogueAnswer(null, $"\"{part}\" is the name of several objects ({string.Join(", ", found.Take(4).Select(o => o.Id))}). Use a designation.");
            }
            return new CatalogueAnswer(null, $"\"{text.Trim()}\" isn't in NINA's catalogue. Check the spelling, or give its coordinates.");
        }

        private static string Alias(string text) {
            text = Regex.Replace(text, @"\bMessier\s*(?=\d)", "M ", RegexOptions.IgnoreCase);
            return Regex.Replace(text, @"\bSharpless\s*(2\s*-\s*)?(?=\d)", "Sh2-", RegexOptions.IgnoreCase);
        }

        /// <summary>The same for "Sh2-155", "SH 2-155" and "sh2 155", and for "NGC 281", "ngc0281" and "NGC-281".</summary>
        internal static string Key(string name) {
            var s = name.Trim().ToLowerInvariant().Replace('\u2019', '\'').Replace('\u2013', '-').Replace('\u2212', '-');
            s = Regex.Replace(s, @"(?<=\d)[\s_-]+(?=\d)", "-");
            s = Regex.Replace(s, @"[\s_]+|(?<!\d)-|-(?!\d)", "");
            return Regex.Replace(s, @"(?<=[a-z])0+(?=\d)", "");
        }

        private static Dictionary<string, List<CatalogueObject>> Load(string path) {
            if (!File.Exists(path)) { throw new FileNotFoundException($"NINA's catalogue wasn't found: {path}"); }
            var objects = new Dictionary<string, CatalogueObject>();
            var index = new Dictionary<string, List<CatalogueObject>>();
            var ids = new HashSet<string>();
            void Add(string name, CatalogueObject o) {
                var key = Key(name);
                if (key.Length == 0 || ids.Contains(key)) { return; } // an object's own designation comes before another's alias
                if (!index.TryGetValue(key, out var list)) { index[key] = list = new List<CatalogueObject>(); }
                if (!list.Any(x => Near(x, o))) { list.Add(o); }
            }

            using var conn = new SQLiteConnection(new SQLiteConnectionStringBuilder { DataSource = path, ReadOnly = true, FailIfMissing = true }.ToString());
            conn.Open();
            var described = new List<(string Name, CatalogueObject Object)>();
            using (var cmd = conn.CreateCommand()) {
                cmd.CommandText = "SELECT id, ra, dec, IFNULL(dsotype, ''), IFNULL(constellation, ''), IFNULL(notes, '') FROM dsodetail WHERE ra IS NOT NULL AND dec IS NOT NULL";
                using var r = cmd.ExecuteReader();
                while (r.Read()) {
                    var o = new CatalogueObject(r.GetString(0), Convert.ToDouble(r.GetValue(1)) / 15, Convert.ToDouble(r.GetValue(2)), r.GetString(3), r.GetString(4));
                    objects[o.Id] = o;
                    Add(o.Id, o);
                    // Some common names are only in the notes: "Cave nebula; crescent shaped with …".
                    var first = r.GetString(5).Split(';')[0].Trim();
                    if (Regex.IsMatch(first, @"^(?!(In|Near|May|Not|Part|Possibly|Large|Small|Bright|Dark|Faint)\b)[A-Z][\w']*( [\w']+){0,2} ([Nn]ebula|[Gg]alaxy|[Cc]luster)$")) { described.Add((first, o)); }
                }
            }
            ids.UnionWith(index.Keys);
            using (var cmd = conn.CreateCommand()) {
                cmd.CommandText = "SELECT dsodetailid, catalogue, designation FROM cataloguenr WHERE designation IS NOT NULL";
                using var r = cmd.ExecuteReader();
                while (r.Read()) {
                    if (!objects.TryGetValue(r.GetString(0), out var o)) { continue; }
                    string catalogue = r.IsDBNull(1) ? "" : r.GetString(1), designation = Convert.ToString(r.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
                    Add(catalogue == "NAME" ? designation : $"{catalogue} {designation}", o);
                }
            }
            var named = index.Keys.ToHashSet();
            foreach (var (name, o) in described.Where(d => !named.Contains(Key(d.Name)))) { Add(name, o); }
            return index;
        }

        /// <summary>Within a tenth of a degree: the same object listed twice.</summary>
        private static bool Near(CatalogueObject a, CatalogueObject b) =>
            Math.Abs(a.DecDegrees - b.DecDegrees) < 0.1 && Math.Abs(a.RaHours - b.RaHours) * 15 * Math.Cos(a.DecDegrees * Math.PI / 180) < 0.1;
    }
}
