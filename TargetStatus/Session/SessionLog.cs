using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nina.Plugin.TargetStatus.Session {

    /// <summary>What the observatory was doing. Everything except <see cref="Exposing"/> is time not spent on light frames.</summary>
    public enum ActivityKind {
        Exposing,
        Slewing,
        Centering,
        Focusing,
        MeridianFlip,
        Guiding,
        Dithering,
        Calibration,
        Camera,
        /// <summary>A frame is done and NINA is measuring and saving it; Target Scheduler waits for that before it goes on.</summary>
        Saving,
        Waiting,
        Unsafe,
        Other,
        /// <summary>No advanced sequence was running.</summary>
        Stopped,
    }

    /// <summary>One saved light frame. Times are local.</summary>
    public sealed class ExposureRecord {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Target { get; set; }
        public string Project { get; set; }
        public string Filter { get; set; }
        public double ExposureSeconds { get; set; }
        public double? Hfr { get; set; }
        public int? Stars { get; set; }
        /// <summary>Guiding RMS during the exposure, in arcseconds; null when not guided or unknown.</summary>
        public double? RmsArcsec { get; set; }
    }

    /// <summary>A stretch of time doing one thing, sampled from the running sequence. <see cref="End"/> grows while it lasts.</summary>
    public sealed class ActivitySpan {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public ActivityKind Kind { get; set; }
        /// <summary>The instruction's own name, or a description ("Waiting for M 31 until 23:40").</summary>
        public string Label { get; set; }
        /// <summary>For <see cref="ActivityKind.Exposing"/>: what is being taken, where known.</summary>
        public string Filter { get; set; }
        public string Target { get; set; }
        public string Project { get; set; }
        public double? ExposureSeconds { get; set; }

        public TimeSpan Duration => End - Start;

        internal bool SameAs(ActivitySample s) =>
            Kind == s.Kind && Label == s.Label && Filter == s.Filter && Target == s.Target && ExposureSeconds == s.ExposureSeconds;
    }

    /// <summary>What the sequence was doing at one moment.</summary>
    public sealed record ActivitySample(ActivityKind Kind, string Label, string Filter = null, string Target = null, string Project = null, double? ExposureSeconds = null);

    /// <summary>A period the safety monitor reported unsafe.</summary>
    public sealed class TimeRange {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
    }

    /// <summary>One visit (or wait) of Target Scheduler's plan, kept with the night so plan and outcome can be compared later.</summary>
    public sealed class PlannedVisit {
        public string Target { get; set; }
        public string Project { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public bool IsWait { get; set; }
        public List<PlannedFilter> Filters { get; set; } = new();
    }

    public sealed class PlannedFilter {
        public string Filter { get; set; }
        public double ExposureSeconds { get; set; }
        public int Count { get; set; }
    }

    /// <summary>
    /// Everything recorded about one night, noon to noon. Not thread-safe: the recorder changes it on the UI thread only.
    /// The methods return whether something the chart shows changed shape (a span merely growing doesn't count).
    /// </summary>
    public sealed class SessionLog {
        /// <summary>A sample this close to the last one continues it; a longer silence (NINA closed, PC asleep) leaves a hole.</summary>
        internal static readonly TimeSpan MaxHole = TimeSpan.FromSeconds(20);

        /// <summary>The date the evening of the night falls on.</summary>
        public DateTime Night { get; set; }
        public string ProfileName { get; set; }
        /// <summary>Where the night was imaged, so twilight and the moon are drawn for that site when the night is looked at later.</summary>
        public ObserverSite Site { get; set; }
        public List<ExposureRecord> Exposures { get; set; } = new();
        public List<ActivitySpan> Activities { get; set; } = new();
        public List<TimeRange> Unsafe { get; set; } = new();
        public List<PlannedVisit> Planned { get; set; } = new();
        /// <summary>Humidity, temperature and dew point from the power box and NINA's Weather device, as read through the night.</summary>
        public List<ConditionsSample> Conditions { get; set; } = new();

        /// <summary>The night a moment belongs to: a session runs from noon to noon, so after midnight it is still the evening's date.</summary>
        public static DateTime NightOf(DateTime at) => at.AddHours(-12).Date;

        /// <summary>Whether anything worth keeping has been recorded (an idle NINA writes nothing).</summary>
        [JsonIgnore]
        public bool HasContent => Exposures.Count > 0 || Unsafe.Count > 0 || Activities.Any(a => a.Kind != ActivityKind.Stopped);

        public void AddExposure(ExposureRecord e) {
            int i = Exposures.Count;
            while (i > 0 && Exposures[i - 1].Start > e.Start) { i--; }
            Exposures.Insert(i, e);
        }

        /// <summary>Extends the current span if the sample matches it, otherwise starts a new one where the last ended.</summary>
        public bool Record(DateTime at, ActivitySample s) {
            var last = Activities.Count > 0 ? Activities[^1] : null;
            bool continuous = last != null && at - last.End <= MaxHole && at >= last.End;
            if (continuous && last.SameAs(s)) {
                last.End = at;
                return false;
            }
            Activities.Add(new ActivitySpan {
                Start = continuous ? last.End : at, End = at, Kind = s.Kind, Label = s.Label, Filter = s.Filter, Target = s.Target, Project = s.Project, ExposureSeconds = s.ExposureSeconds,
            });
            return true;
        }

        /// <summary>The safety monitor's state at a moment; null when none is connected (treated as safe).</summary>
        public bool RecordSafety(DateTime at, bool? safe) {
            if (safe != false) { return false; }
            var last = Unsafe.Count > 0 ? Unsafe[^1] : null;
            if (last != null && at - last.End <= MaxHole && at >= last.End) {
                last.End = at;
                return false;
            }
            Unsafe.Add(new TimeRange { Start = at, End = at });
            return true;
        }

        /// <summary>Keeps a reading of the conditions, in time order; a second reading from the same source within a few seconds is dropped.</summary>
        public bool RecordConditions(ConditionsSample sample) {
            if (sample == null || string.IsNullOrEmpty(sample.Source)) { return false; }
            if (Conditions.Skip(Math.Max(0, Conditions.Count - 8)).Any(c => c.Source == sample.Source && Math.Abs((c.Time - sample.Time).TotalSeconds) < 5)) { return false; }
            int i = Conditions.Count;
            while (i > 0 && Conditions[i - 1].Time > sample.Time) { i--; }
            Conditions.Insert(i, sample);
            return true;
        }

        /// <summary>
        /// Takes a fresh copy of Target Scheduler's plan. Visits that ended before the fresh plan starts are kept, so the log
        /// holds the whole night's plan even across NINA restarts.
        /// </summary>
        public bool SetPlan(IReadOnlyList<PlannedVisit> fresh, DateTime at) {
            if (fresh == null || fresh.Count == 0) { return false; }
            var first = fresh.Min(v => v.Start);
            var kept = Planned.Where(v => v.End <= first && v.End <= at);
            Planned = kept.Concat(fresh.OrderBy(v => v.Start)).ToList();
            return true;
        }
    }

    /// <summary>Saves each night as a JSON file, so a restart of NINA keeps what was recorded and past nights can be looked at again.</summary>
    public sealed class SessionStore {
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Converters = { new JsonStringEnumConverter() } };
        private readonly string folder;

        public SessionStore(string folder = null) {
            this.folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "TargetStatus", "Sessions");
        }

        private string PathOf(DateTime night) => Path.Combine(folder, $"{night:yyyy-MM-dd}.json");

        public static string Serialize(SessionLog log) => JsonSerializer.Serialize(log, Json);

        public static SessionLog Deserialize(string json) => JsonSerializer.Deserialize<SessionLog>(json, Json);

        /// <summary>Writes a copy made with <see cref="Serialize"/>; replaces the file in one step so a crash never leaves half a file.</summary>
        public void Write(DateTime night, string json) {
            Directory.CreateDirectory(folder);
            var path = PathOf(night);
            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }

        public SessionLog Load(DateTime night) {
            var path = PathOf(night);
            return File.Exists(path) ? Deserialize(File.ReadAllText(path)) : null;
        }

        /// <summary>Nights with a file, oldest first.</summary>
        public List<DateTime> Nights() {
            if (!Directory.Exists(folder)) { return new List<DateTime>(); }
            return Directory.EnumerateFiles(folder, "????-??-??.json")
                .Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : (DateTime?)null)
                .Where(d => d != null).Select(d => d.Value).OrderBy(d => d).ToList();
        }

        /// <summary>The folder the nights are kept in.</summary>
        public string Folder => folder;

        /// <summary>
        /// Moves a night's file that can't be read out of the way ("2026-12-21.unreadable-…json"), so the recorder can start
        /// afresh without overwriting it. Returns the new name, or null if there was nothing to move.
        /// </summary>
        public string SetAside(DateTime night) {
            var path = PathOf(night);
            if (!File.Exists(path)) { return null; }
            var aside = Path.Combine(folder, $"{night:yyyy-MM-dd}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Move(path, aside);
            return aside;
        }

        /// <summary>Deletes nights older than <paramref name="keep"/>.</summary>
        public void Prune(TimeSpan keep, DateTime today) {
            foreach (var night in Nights().Where(n => today - n > keep)) {
                try { File.Delete(PathOf(night)); } catch { /* in use or read-only: try again next time */ }
            }
        }
    }
}
