using Nina.Plugin.TargetStatus.Data;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>A target of the user's own, not in Target Scheduler. J2000.</summary>
    public sealed record MyTarget(string Name, double RaHours, double DecDegrees) {
        public const double DefaultMinAltitude = 30;
        /// <summary>Its imaging window is above this altitude.</summary>
        public double MinAltitude { get; init; } = DefaultMinAltitude;
        /// <summary>The frame's position angle, degrees, for Framing.</summary>
        public double Rotation { get; init; }
        public DateTime Added { get; init; }

        [System.Text.Json.Serialization.JsonIgnore]
        public string CoordinatesText => TargetInput.Format(RaHours, DecDegrees);
        [System.Text.Json.Serialization.JsonIgnore]
        public string Details => Rotation == 0 ? CoordinatesText : $"{CoordinatesText} · rotation {Rotation:0.##}°";
    }

    /// <summary>
    /// The user's own targets, in %LocalAppData%\NINA\TargetStatus\MyTargets.json: there for every NINA profile and session. The
    /// file is read again before each change, so two NINAs running don't undo each other's.
    /// </summary>
    public sealed class MyTargetStore {
        private sealed record Content(int Version, List<MyTarget> Targets);

        private readonly object gate = new();
        private readonly string path;

        public MyTargetStore(string path = null) {
            this.path = path ?? JsonFile.PathOf("MyTargets.json");
        }

        /// <summary>In alphabetical order. A file that isn't readable as targets is kept under another name, and the list starts afresh.</summary>
        public IReadOnlyList<MyTarget> Load() {
            lock (gate) {
                return (JsonFile.Read<Content>(path, c => c.Targets != null)?.Targets ?? new())
                    .Where(t => !string.IsNullOrWhiteSpace(t?.Name) && t.RaHours is >= 0 and < 24 && t.DecDegrees is >= -90 and <= 90)
                    .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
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

        /// <summary>Adds a target, in place of the one of that name if there is one.</summary>
        public void Put(MyTarget target) {
            lock (gate) { Save(Load().Where(t => !SameName(t.Name, target.Name)).Append(target).ToList()); }
        }

        public void Remove(string name) {
            lock (gate) {
                var list = Load().ToList();
                if (list.RemoveAll(t => SameName(t.Name, name)) > 0) { Save(list); }
            }
        }

        private void Save(List<MyTarget> targets) => JsonFile.Write(path, new Content(1, targets));
    }
}
