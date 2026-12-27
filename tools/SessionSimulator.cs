using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Session;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Preview {

    /// <summary>One thing the observatory does from <see cref="Start"/> until <see cref="End"/> (null: until the next segment).</summary>
    public sealed class SimSegment {
        public DateTime Start { get; set; }
        public DateTime? End { get; set; }
        public ActivityKind Kind { get; set; }
        public string Label { get; set; }
        /// <summary>NINA isn't running: nothing is recorded.</summary>
        public bool Silence { get; set; }
        // Exposing only.
        public string Target { get; set; }
        public string Project { get; set; }
        public string Filter { get; set; }
        public double ExposureSeconds { get; set; }
        public int DitherEvery { get; set; } = 3;
    }

    /// <summary>A period the safety monitor reports unsafe (End null: still unsafe).</summary>
    public sealed class SimUnsafe {
        public DateTime Start { get; set; }
        public DateTime? End { get; set; }
    }

    /// <summary>Target Scheduler handing out a plan at a moment.</summary>
    public sealed record SimPlan(DateTime At, List<PlannedVisit> Visits);

    /// <summary>A night's script: what happens when, and the plans TS gives.</summary>
    public sealed class SimScript {
        public DateTime Night { get; init; }
        public NightTwilight Twilight { get; init; }
        public List<SimSegment> Segments { get; } = new();
        public List<SimUnsafe> Unsafe { get; } = new();
        public List<SimPlan> Plans { get; } = new();
    }

    public sealed record Scenario(string Name, string Description, Func<DateTime, SimScript> Build, Func<DateTime, DateTime> StartAt) {
        public override string ToString() => Name;
    }

    /// <summary>
    /// Plays a script into a real <see cref="SessionLog"/>, the way the plugin's recorder fills it in NINA: activity spans that
    /// grow and follow each other, a light frame saved after each exposure and its download, dithers between frames, unsafe
    /// periods and TS's plans. Replaying from the start for any "now" makes scrubbing the clock exact.
    /// </summary>
    public sealed class SessionSimulator {
        public static readonly TimeSpan Download = TimeSpan.FromSeconds(4);
        public static readonly TimeSpan Dither = TimeSpan.FromSeconds(20);

        public SimScript Script { get; private set; }

        public SessionSimulator(SimScript script) { Script = script; }

        public static DateTime T(DateTime night, int h, int m) => night.AddHours(h).AddMinutes(m);

        /// <summary>The record as it stands at <paramref name="until"/>.</summary>
        public SessionLog Replay(DateTime until) {
            var log = new SessionLog { Night = Script.Night, ProfileName = "Simulator" };
            var segments = Script.Segments.OrderBy(s => s.Start).ToList();
            DateTime lastFocus = Script.Night.AddHours(17);
            for (int i = 0; i < segments.Count; i++) {
                var s = segments[i];
                if (s.Start >= until) { break; }
                var end = Min(s.End ?? (i + 1 < segments.Count ? segments[i + 1].Start : DateTime.MaxValue), i + 1 < segments.Count ? segments[i + 1].Start : DateTime.MaxValue);
                if (end <= s.Start || s.Silence) { continue; }
                if (s.Kind == ActivityKind.Exposing) {
                    Frames(log, s, end, until, lastFocus);
                } else {
                    Put(log, s.Start, Min(end, until), new ActivitySample(s.Kind, s.Label));
                }
                if (s.Kind == ActivityKind.Focusing) { lastFocus = Min(end, until); }
            }
            foreach (var u in Script.Unsafe.Where(u => u.Start < until)) {
                log.Unsafe.Add(new TimeRange { Start = u.Start, End = Min(u.End ?? until, until) });
            }
            foreach (var p in Script.Plans.Where(p => p.At <= until).OrderBy(p => p.At)) { log.SetPlan(p.Visits, p.At); }
            Conditions(log, segments, until);
            return log;
        }

        public const string WeatherDevice = "PPBAdvance (simulated)", PowerBoxDevice = "Pegasus Astro UPBv3 (simulated)";

        /// <summary>
        /// Made-up readings from 17:00, every minute: NINA's Weather device (a power box's ObservingConditions driver, so
        /// temperature, humidity and dew point only), and a second power box for when one is read separately. Humidity climbs
        /// through the night towards dew (higher still while it is unsafe); nothing is read while NINA is closed.
        /// </summary>
        private void Conditions(SessionLog log, List<SimSegment> segments, DateTime until) {
            var silent = segments.Select((s, i) => (s, i)).Where(x => x.s.Silence)
                .Select(x => (x.s.Start, End: x.i + 1 < segments.Count ? segments[x.i + 1].Start : DateTime.MaxValue)).ToList();
            var start = Script.Night.AddHours(17);
            for (var t = start; t < until; t = t.AddMinutes(1)) {
                if (silent.Any(r => t >= r.Start && t < r.End)) { continue; }
                double progress = Math.Clamp((t - Script.Night.AddHours(18)).TotalHours / 11, 0, 1);
                double rise = progress * progress * (3 - 2 * progress);
                bool wet = Script.Unsafe.Any(u => t >= u.Start.AddMinutes(-20) && t < (u.End ?? DateTime.MaxValue).AddMinutes(20));
                double humidity = Math.Min(99, 52 + 36 * rise + 3 * Math.Sin((t - start).TotalMinutes / 37) + Noise(t, 7) * 2 + (wet ? 9 : 0));
                double temperature = 11 - 8 * rise + Noise(t, 9) * 0.4;
                log.Conditions.Add(new ConditionsSample {
                    Time = t, Source = Session.Conditions.Weather, Device = WeatherDevice,
                    Humidity = Math.Round(humidity, 1), Temperature = Math.Round(temperature, 1), DewPoint = Math.Round(Session.Conditions.DewPointOf(temperature, humidity) ?? 0, 1),
                });
                double h2 = Math.Min(99, humidity + 3 + Noise(t, 11) * 1.5), t2 = temperature - 0.6;
                log.Conditions.Add(new ConditionsSample {
                    Time = t, Source = Session.Conditions.PowerBox, Device = PowerBoxDevice,
                    Humidity = Math.Round(h2, 1), Temperature = Math.Round(t2, 1), DewPoint = Session.Conditions.DewPointOf(t2, h2),
                });
            }
        }

        /// <summary>Back-to-back frames with downloads and dithers; a frame is saved once its download is done.</summary>
        private static void Frames(SessionLog log, SimSegment s, DateTime end, DateTime until, DateTime lastFocus) {
            var sample = new ActivitySample(ActivityKind.Exposing, "Exposing", s.Filter, s.Target, s.Project, s.ExposureSeconds);
            var at = s.Start;
            int n = 0;
            while (at < end && at < until) {
                var frameEnd = at.AddSeconds(s.ExposureSeconds);
                var done = frameEnd + Download;
                if (done > end) { done = end; }
                Put(log, at, Min(Min(frameEnd, done), until), sample);
                Put(log, frameEnd, Min(done, until), new ActivitySample(ActivityKind.Saving, ActivityClassifier.SavingFrame));
                if (done > until || frameEnd + Download > end) { break; } // still exposing, or cut short by what came next
                log.AddExposure(new ExposureRecord {
                    Start = at, End = frameEnd, Target = s.Target, Project = s.Project, Filter = s.Filter, ExposureSeconds = s.ExposureSeconds,
                    Hfr = Hfr(s.Filter, at, lastFocus), Stars = 800 + (int)(Noise(at, 3) * 900), RmsArcsec = Math.Round(0.45 + Noise(at, 5) * 0.35, 2),
                });
                at = done;
                if (s.DitherEvery > 0 && ++n % s.DitherEvery == 0 && at < end) {
                    var ditherEnd = Min(at + Dither, end);
                    Put(log, at, Min(ditherEnd, until), new ActivitySample(ActivityKind.Dithering, "Dither"));
                    at = ditherEnd;
                }
            }
        }

        /// <summary>Focus drifts by about 0.15 px an hour after an autofocus; narrowband stars look a little softer.</summary>
        private static double Hfr(string filter, DateTime at, DateTime lastFocus) =>
            Math.Round(1.9 + Math.Max(0, (at - lastFocus).TotalHours) * 0.15 + (filter is "Ha" or "OIII" or "SII" or "Dualband" ? 0.25 : 0) + Noise(at, 1) * 0.18, 2);

        /// <summary>Repeatable pseudo-random 0..1 for a moment.</summary>
        private static double Noise(DateTime t, int salt) {
            ulong x = (ulong)(t.Ticks / TimeSpan.TicksPerSecond) * 2654435761UL + (ulong)salt * 40503UL;
            x ^= x >> 13; x *= 0x5bd1e995UL; x ^= x >> 15;
            return (x & 0xFFFF) / 65535.0;
        }

        /// <summary>As the recorder does: continue the last span if it is the same activity and touches, else start a new one.</summary>
        private static void Put(SessionLog log, DateTime from, DateTime to, ActivitySample s) {
            if (to <= from) { return; }
            var last = log.Activities.Count > 0 ? log.Activities[^1] : null;
            if (last != null && last.End == from && last.Kind == s.Kind && last.Label == s.Label && last.Filter == s.Filter && last.Target == s.Target && last.ExposureSeconds == s.ExposureSeconds) {
                last.End = to;
                return;
            }
            log.Activities.Add(new ActivitySpan { Start = from, End = to, Kind = s.Kind, Label = s.Label, Filter = s.Filter, Target = s.Target, Project = s.Project, ExposureSeconds = s.ExposureSeconds });
        }

        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

        #region Acting at "now"

        /// <summary>From <paramref name="now"/> on, the script is replaced by what you do: the segment running is cut there, everything later dropped.</summary>
        public void Act(DateTime now, SimSegment next) {
            DropFuture(now);
            next.Start = now;
            next.End = null;
            Script.Segments.Add(next);
        }

        /// <summary>The safety monitor goes unsafe (or safe again) now.</summary>
        public void SetUnsafe(DateTime now, bool on) {
            DropFuture(now);
            var open = Script.Unsafe.FirstOrDefault(u => u.Start <= now && (u.End == null || u.End > now));
            if (on && open == null) { Script.Unsafe.Add(new SimUnsafe { Start = now }); }
            if (!on && open != null) { open.End = now; }
        }

        public bool IsUnsafe(DateTime now) => Script.Unsafe.Any(u => u.Start <= now && (u.End == null || u.End > now));

        /// <summary>Target Scheduler re-plans now: the visits it still had in mind, moved so the first one starts now.</summary>
        public void Replan(DateTime now) {
            var last = Script.Plans.Where(p => p.At <= now).OrderBy(p => p.At).LastOrDefault();
            if (last == null) { return; }
            var ahead = last.Visits.Where(v => v.End > now).OrderBy(v => v.Start).ToList();
            if (ahead.Count == 0) { return; }
            var shift = now - (ahead[0].Start > now ? ahead[0].Start : now);
            var moved = ahead.Select(v => new PlannedVisit {
                Target = v.Target, Project = v.Project, IsWait = v.IsWait, Start = (v.Start > now ? v.Start : now) + shift, End = v.End + shift, Filters = v.Filters,
            }).Where(v => v.End > v.Start).ToList();
            Script.Plans.RemoveAll(p => p.At >= now);
            Script.Plans.Add(new SimPlan(now, moved));
        }

        private void DropFuture(DateTime now) {
            Script.Segments.RemoveAll(s => s.Start >= now);
            foreach (var s in Script.Segments.Where(s => (s.End ?? DateTime.MaxValue) > now)) { s.End = now; }
            Script.Unsafe.RemoveAll(u => u.Start > now);
            Script.Plans.RemoveAll(p => p.At > now);
        }

        /// <summary>What the recorder would see now, in words.</summary>
        public string Describe(DateTime now) {
            var s = Script.Segments.Where(x => x.Start <= now).OrderBy(x => x.Start).LastOrDefault();
            string doing = s == null ? "nothing recorded yet"
                : s.Silence ? "nothing (NINA isn't running)"
                : s.Kind == ActivityKind.Exposing ? $"exposing {s.Filter} {s.ExposureSeconds:0}s on {s.Target}"
                : s.Label;
            return $"Recorder sees: {doing}" + (IsUnsafe(now) ? "\nSafety monitor: UNSAFE" : "\nSafety monitor: safe");
        }

        #endregion

        #region Scenarios

        /// <summary>December twilight: civil 17:50–06:55, nautical 18:20–06:25, astronomical 18:50–05:55.</summary>
        public static NightTwilight SampleTwilight(DateTime night) => new(
            new DarkPeriod(T(night, 17, 50), T(night, 30, 55)), new DarkPeriod(T(night, 18, 20), T(night, 30, 25)), new DarkPeriod(T(night, 18, 50), T(night, 29, 55)));

        public static readonly IReadOnlyList<Scenario> Scenarios = new[] {
            new Scenario("Typical night (mid-session)",
                "Waits for darkness, then the Wizard nebula in SHO, M 31 in LRGB, M 42 with a meridian flip, NGC 7380 again and M 81 until dawn. " +
                "Overheads (slews, centering, autofocus, dithers) make it run later than TS's plan: compare the bars with the thin plan lines.",
                n => Typical(n), n => T(n, 23, 40)),
            new Scenario("Clouded out (unsafe)",
                "Clouds roll in during M 31: the safety monitor goes unsafe, the mount parks and the sequence waits until safe for 75 minutes. " +
                "Afterwards it unparks, re-acquires and TS re-plans the rest of the night.",
                n => Clouded(n), n => T(n, 24, 30)),
            new Scenario("NINA restarted mid-night",
                "NINA crashes during M 31 and is restarted 25 minutes later: a hole with nothing recorded, then the sequence starts over.",
                n => Restarted(n), n => T(n, 23, 50)),
            new Scenario("Just after dusk",
                "The session has just begun: camera cooling, waiting for darkness. Almost everything on the chart is still TS's plan.",
                n => Typical(n), n => T(n, 19, 5)),
            new Scenario("Morning review (09:20)",
                "The whole night is done and parked; it is 09:20 the next morning. Still 'tonight' until noon.",
                n => Typical(n), n => T(n, 33, 20)),
            new Scenario("Sequence stopped by an error",
                "An instruction fails at 01:10 and the sequence stops; nobody notices until 03:00. The idle dark time shows as a gap.",
                n => Errored(n), n => T(n, 27, 0)),
            new Scenario("Build your own",
                "Nothing has happened yet; TS has a plan. Play the clock and use the buttons below to decide what the observatory does.",
                n => Own(n), n => T(n, 18, 40)),
        };

        /// <summary>Writes a script with a moving cursor.</summary>
        private sealed class Builder {
            public readonly SimScript Script;
            public DateTime At;
            private readonly DateTime night;

            public Builder(DateTime night) {
                this.night = night;
                Script = new SimScript { Night = night, Twilight = SampleTwilight(night) };
                At = T(night, 17, 0);
            }

            public DateTime Time(int h, int m) => T(night, h, m);

            public Builder Do(ActivityKind kind, string label, double minutes) {
                Script.Segments.Add(new SimSegment { Start = At, End = At.AddMinutes(minutes), Kind = kind, Label = label });
                At = At.AddMinutes(minutes);
                return this;
            }

            public Builder WaitUntil(int h, int m, string label) => Do(ActivityKind.Waiting, label, Math.Max(0, (Time(h, m) - At).TotalMinutes));
            public Builder Acquire() => Do(ActivityKind.Slewing, "Slewing", 1.2).Do(ActivityKind.Centering, "Plate solve and center", 1.8).Do(ActivityKind.Guiding, "Start Guiding", 1);
            public Builder Focus() => Do(ActivityKind.Focusing, "Autofocus", 4.5);
            public Builder Flip() => Do(ActivityKind.MeridianFlip, "Meridian flip", 4).Do(ActivityKind.Centering, "Plate solve and center", 1.5);

            public Builder Expose(string target, string project, string filter, double seconds, int count, int ditherEvery = 3) {
                var length = TimeSpan.FromSeconds(seconds * count) + Download * count + (ditherEvery > 0 ? Dither * (count / ditherEvery) : TimeSpan.Zero);
                Script.Segments.Add(new SimSegment { Start = At, End = At + length, Kind = ActivityKind.Exposing, Label = "Exposing", Target = target, Project = project, Filter = filter, ExposureSeconds = seconds, DitherEvery = ditherEvery });
                At += length;
                return this;
            }

            public Builder Clouds(double minutes) {
                Do(ActivityKind.Slewing, "Parking", 1.5);
                Script.Unsafe.Add(new SimUnsafe { Start = At.AddMinutes(-1.6), End = At.AddMinutes(minutes) });
                return Do(ActivityKind.Unsafe, "Waiting until safe", minutes).Do(ActivityKind.Slewing, "Unparking", 0.5);
            }

            public Builder Silence(double minutes) {
                Script.Segments.Add(new SimSegment { Start = At, End = At.AddMinutes(minutes), Silence = true, Label = "NINA not running" });
                At = At.AddMinutes(minutes);
                return this;
            }

            /// <summary>Lasts until something else happens.</summary>
            public void Open(ActivityKind kind, string label) => Script.Segments.Add(new SimSegment { Start = At, End = null, Kind = kind, Label = label });

            public Builder Plan(DateTime at, params (string Target, string Project, DateTime? Start, (string Filter, double Seconds, int Count)[] Filters)[] visits) {
                var list = new List<PlannedVisit>();
                var cursor = at;
                foreach (var v in visits) {
                    var start = v.Start ?? cursor;
                    if (v.Target == null) { list.Add(new PlannedVisit { IsWait = true, Start = cursor, End = start }); cursor = start; continue; }
                    var visit = new PlannedVisit { Target = v.Target, Project = v.Project, Start = start, End = start.AddSeconds(v.Filters.Sum(f => f.Seconds * f.Count)) };
                    visit.Filters.AddRange(v.Filters.Select(f => new PlannedFilter { Filter = f.Filter, ExposureSeconds = f.Seconds, Count = f.Count }));
                    list.Add(visit);
                    cursor = visit.End;
                }
                Script.Plans.Add(new SimPlan(at, list));
                return this;
            }
        }

        private const string Wizard = "Wizard nebula", Andromeda = "Andromeda mosaic", Orion = "Orion", Galaxies = "Galaxies";

        /// <summary>TS's plan for the whole night, handed out at 18:00.</summary>
        private static void NightPlan(Builder b) => b.Plan(b.Time(18, 0),
            (null, null, b.Time(18, 50), null),
            ("NGC 7380", Wizard, b.Time(18, 50), new[] { ("SII", 300.0, 10), ("Ha", 300.0, 10), ("OIII", 300.0, 10) }),
            (null, null, b.Time(22, 0), null),
            ("M 31 panel 2", Andromeda, b.Time(22, 0), new[] { ("L", 60.0, 45), ("R", 60.0, 15), ("G", 60.0, 15), ("B", 60.0, 15) }),
            ("M 42", Orion, null, new[] { ("Ha", 300.0, 24) }),
            (null, null, b.Time(26, 0), null),
            ("NGC 7380", Wizard, b.Time(26, 0), new[] { ("Ha", 600.0, 4) }),
            ("M 81", Galaxies, null, new[] { ("L", 120.0, 30), ("Dualband", 300.0, 26) }));

        private static Builder Evening(DateTime night) {
            var b = new Builder(night);
            NightPlan(b);
            b.Do(ActivityKind.Stopped, "Sequence not running", 75)
             .Do(ActivityKind.Camera, "Cool Camera", 9)
             .WaitUntil(18, 50, "Target Scheduler waiting for NGC 7380 until 18:50")
             .Acquire().Focus()
             .Expose("NGC 7380", Wizard, "SII", 300, 10).Expose("NGC 7380", Wizard, "Ha", 300, 10).Expose("NGC 7380", Wizard, "OIII", 300, 10)
             .WaitUntil(22, 0, "Target Scheduler waiting for M 31 panel 2 until 22:00")
             .Acquire().Focus();
            return b;
        }

        private static void Finish(Builder b) {
            b.Acquire().Focus().Expose("M 42", Orion, "Ha", 300, 10).Flip().Expose("M 42", Orion, "Ha", 300, 14)
             .WaitUntil(26, 25, "Target Scheduler waiting for NGC 7380 until 02:25")
             .Acquire().Expose("NGC 7380", Wizard, "Ha", 600, 4, ditherEvery: 1)
             .Acquire().Focus().Expose("M 81", Galaxies, "L", 120, 30, ditherEvery: 4).Expose("M 81", Galaxies, "Dualband", 300, 15)
             .Do(ActivityKind.Slewing, "Parking", 1.5)
             .Open(ActivityKind.Stopped, "Sequence not running");
        }

        private static SimScript Typical(DateTime night) {
            var b = Evening(night);
            b.Expose("M 31 panel 2", Andromeda, "L", 60, 45, ditherEvery: 5).Expose("M 31 panel 2", Andromeda, "R", 60, 15, ditherEvery: 5)
             .Expose("M 31 panel 2", Andromeda, "G", 60, 15, ditherEvery: 5).Expose("M 31 panel 2", Andromeda, "B", 60, 15, ditherEvery: 5);
            Finish(b);
            return b.Script;
        }

        private static SimScript Clouded(DateTime night) {
            var b = Evening(night);
            b.Expose("M 31 panel 2", Andromeda, "L", 60, 30, ditherEvery: 5).Clouds(75).Acquire().Focus();
            // TS plans the rest of the night again.
            b.Plan(b.At,
                ("M 31 panel 2", Andromeda, b.At, new[] { ("L", 60.0, 15), ("R", 60.0, 10) }),
                ("M 42", Orion, null, new[] { ("Ha", 300.0, 20) }),
                ("M 81", Galaxies, null, new[] { ("L", 120.0, 30), ("Dualband", 300.0, 15) }));
            b.Expose("M 31 panel 2", Andromeda, "L", 60, 15, ditherEvery: 5).Expose("M 31 panel 2", Andromeda, "R", 60, 10, ditherEvery: 5)
             .Acquire().Focus().Expose("M 42", Orion, "Ha", 300, 8).Flip().Expose("M 42", Orion, "Ha", 300, 12)
             .Acquire().Focus().Expose("M 81", Galaxies, "L", 120, 30, ditherEvery: 4).Expose("M 81", Galaxies, "Dualband", 300, 10)
             .Do(ActivityKind.Slewing, "Parking", 1.5).Open(ActivityKind.Stopped, "Sequence not running");
            return b.Script;
        }

        private static SimScript Restarted(DateTime night) {
            var b = Evening(night);
            b.Expose("M 31 panel 2", Andromeda, "L", 60, 25, ditherEvery: 5).Silence(25)
             .Do(ActivityKind.Stopped, "Sequence not running", 4).Do(ActivityKind.Camera, "Cool Camera", 3).Acquire().Focus()
             .Expose("M 31 panel 2", Andromeda, "L", 60, 20, ditherEvery: 5).Expose("M 31 panel 2", Andromeda, "R", 60, 15, ditherEvery: 5);
            Finish(b);
            return b.Script;
        }

        private static SimScript Errored(DateTime night) {
            var b = Evening(night);
            b.Expose("M 31 panel 2", Andromeda, "L", 60, 45, ditherEvery: 5).Expose("M 31 panel 2", Andromeda, "R", 60, 15, ditherEvery: 5)
             .Acquire().Focus().Expose("M 42", Orion, "Ha", 300, 9)
             .Do(ActivityKind.Other, "Switch Filter (failed)", 0.5)
             .Open(ActivityKind.Stopped, "Sequence not running");
            return b.Script;
        }

        private static SimScript Own(DateTime night) {
            var b = new Builder(night);
            NightPlan(b);
            b.Open(ActivityKind.Stopped, "Sequence not running");
            return b.Script;
        }

        #endregion
    }
}
