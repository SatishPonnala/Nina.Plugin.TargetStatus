using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>A target of the user's own, not in Target Scheduler. J2000.</summary>
    public sealed record MyTarget(string Name, double RaHours, double DecDegrees) {
        public const double DefaultMinAltitude = 30;
        /// <summary>Its imaging window is above this altitude.</summary>
        public double MinAltitude { get; init; } = DefaultMinAltitude;
        public DateTime Added { get; init; }

        [System.Text.Json.Serialization.JsonIgnore]
        public string CoordinatesText => TargetInput.Format(RaHours, DecDegrees);
    }

    /// <summary>
    /// The user's own targets, in %LocalAppData%\NINA\TargetStatus\MyTargets.json: there for every NINA profile and session. The
    /// file is read again before each change, so two NINAs running don't undo each other's.
    /// </summary>
    public sealed class MyTargetStore {
        private sealed record Content(int Version, List<MyTarget> Targets);

        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
        private readonly object gate = new();
        private readonly string path;

        public MyTargetStore(string path = null) {
            this.path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "TargetStatus", "MyTargets.json");
        }

        /// <summary>In alphabetical order. A file that isn't readable as targets is kept under another name, and the list starts afresh.</summary>
        public IReadOnlyList<MyTarget> Load() {
            lock (gate) {
                if (!File.Exists(path)) { return Array.Empty<MyTarget>(); }
                string json = File.ReadAllText(path);
                try {
                    var targets = JsonSerializer.Deserialize<Content>(json, Json)?.Targets ?? throw new JsonException("no list of targets");
                    return targets.Where(t => !string.IsNullOrWhiteSpace(t?.Name) && t.RaHours is >= 0 and < 24 && t.DecDegrees is >= -90 and <= 90)
                                  .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                } catch (JsonException ex) {
                    var aside = Path.ChangeExtension(path, $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                    File.Move(path, aside);
                    Logger.Error($"TargetStatus: My targets: the file couldn't be read ({ex.Message}); kept as {aside}");
                    return Array.Empty<MyTarget>();
                }
            }
        }

        public static bool SameName(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.CurrentCultureIgnoreCase);

        /// <summary>False if there is a target of that name already.</summary>
        public bool Add(MyTarget target) {
            lock (gate) {
                var list = Load().ToList();
                if (list.Any(t => SameName(t.Name, target.Name))) { return false; }
                list.Add(target);
                Save(list);
                return true;
            }
        }

        public void Remove(string name) {
            lock (gate) {
                var list = Load().ToList();
                if (list.RemoveAll(t => SameName(t.Name, name)) > 0) { Save(list); }
            }
        }

        /// <summary>Replaces the file in one step, so a crash never leaves half of it.</summary>
        private void Save(List<MyTarget> targets) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Content(1, targets), Json));
            File.Move(temp, path, overwrite: true);
        }
    }
}
