using NINA.Astrometry;
using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Altitudes {

    /// <summary>How dark Target Scheduler's exposure templates need the sky, as TS numbers its twilight levels.</summary>
    public enum TwilightLevel { Nighttime = 0, Astronomical = 1, Nautical = 2, Civil = 3 }

    /// <summary>One exposure template of a target: when its filter may be used, as Target Scheduler stores it.</summary>
    public sealed record FilterPlan(string FilterName, string TemplateName) {
        public TwilightLevel Twilight { get; init; } = TwilightLevel.Nighttime;
        /// <summary>Minutes TS moves the twilight boundary by for this template.</summary>
        public int MinutesOffset { get; init; }
        public bool MoonAvoidance { get; init; }
        public double MoonSeparation { get; init; }
        public int MoonWidth { get; init; }
        public double MoonRelaxScale { get; init; }
        public double MoonRelaxMaxAltitude { get; init; }
        public double MoonRelaxMinAltitude { get; init; }
        public bool MoonDownEnabled { get; init; }

        /// <summary>"Ha", or "Ha · Ha short" when the target uses the same filter with another template too.</summary>
        public string Label { get; init; }

        /// <summary>"full darkness · moon avoidance 60° (width 7)".</summary>
        public string RulesText {
            get {
                string dark = AltitudeSkyCalculator.Darkness(Twilight) + (MinutesOffset != 0 ? $" {MinutesOffset:+0;-0} min" : "");
                if (!MoonAvoidance) { return $"{dark} · no moon avoidance"; }
                string relax = MoonRelaxScale > 0 ? $", relaxed below {MoonRelaxMaxAltitude:0}° moon altitude" : "";
                string down = MoonDownEnabled ? ", ignored while the moon is down" : "";
                return $"{dark} · moon avoidance {MoonSeparation:0}° (width {MoonWidth}){relax}{down}";
            }
        }
    }

    /// <summary>
    /// A target of date (JNOW) with the rules that decide when Target Scheduler may image it: its project's altitude limits,
    /// custom horizon, meridian window and minimum time, and its exposure templates' darkness and moon avoidance.
    /// </summary>
    public sealed record SkyTarget(string Name, string Project, double RaHours, double DecDegrees) {
        /// <summary>Null when the target and its project are active; otherwise why TS won't image it ("project inactive").</summary>
        public string Inactive { get; init; }
        public bool IsActive => Inactive == null;
        /// <summary>One of the user's own targets, which Target Scheduler doesn't know.</summary>
        public bool IsMine { get; init; }
        public double MinAltitude { get; init; }
        /// <summary>0: no maximum.</summary>
        public double MaxAltitude { get; init; }
        public bool UseCustomHorizon { get; init; }
        public double HorizonOffset { get; init; }
        /// <summary>Minutes either side of the meridian; 0: none.</summary>
        public double MeridianWindowMinutes { get; init; }
        /// <summary>A window shorter than this many minutes is too short for TS.</summary>
        public double MinimumMinutes { get; init; }
        /// <summary>The darkness needed when the target has no exposure plans.</summary>
        public TwilightLevel Twilight { get; init; } = TwilightLevel.Nighttime;
        /// <summary>Its enabled exposure templates; empty when it has none.</summary>
        public IReadOnlyList<FilterPlan> Filters { get; init; } = Array.Empty<FilterPlan>();

        /// <summary>As stored in TS (catalogue epoch), for TS's own moon calculation.</summary>
        public double CatalogRaHours { get; init; }
        public double CatalogDecDegrees { get; init; }
        public int EpochCode { get; init; } = 2;
        /// <summary>Position angle in degrees, for Framing.</summary>
        public double Rotation { get; init; }
    }

    /// <summary>A target at one moment; <see cref="Blocked"/> says why it can't be imaged then (null: at least one filter can).</summary>
    public sealed record SkyMoment(DateTime Time, double Altitude, double Azimuth, double Floor, double MoonAngle, string Blocked) {
        public bool InWindow => Blocked == null;
    }

    /// <summary>A stretch of time the target can be imaged. Too short: under the project's minimum time, so TS won't use it.</summary>
    public sealed record ImagingWindow(DateTime Start, DateTime End, bool TooShort) {
        public TimeSpan Length => End - Start;
    }

    /// <summary>One filter of a target over the night: why it can't be used at each of the target's moments (null: it can), and its windows.</summary>
    public sealed record FilterNight(FilterPlan Plan, IReadOnlyList<string> Blocked, IReadOnlyList<ImagingWindow> Windows) {
        public IEnumerable<ImagingWindow> Usable => Windows.Where(w => !w.TooShort);
        public TimeSpan WindowTime => TimeSpan.FromTicks(Usable.Sum(w => w.Length.Ticks));
        public bool HasWindow => Usable.Any();
    }

    /// <summary>One target over the night; its windows are when at least one of its filters can be used.</summary>
    public sealed record TargetNight(SkyTarget Target, IReadOnlyList<SkyMoment> Moments, IReadOnlyList<ImagingWindow> Windows) {
        /// <summary>One per exposure template; empty when the target has no exposure plans.</summary>
        public IReadOnlyList<FilterNight> Filters { get; init; } = Array.Empty<FilterNight>();

        public SkyMoment Highest => Moments.MaxBy(m => m.Altitude);
        public IEnumerable<ImagingWindow> Usable => Windows.Where(w => !w.TooShort);
        public TimeSpan WindowTime => TimeSpan.FromTicks(Usable.Sum(w => w.Length.Ticks));
        public bool HasWindow => Usable.Any();
        public bool EverUp => Moments.Any(m => m.Altitude > 0);

        public int IndexAt(DateTime time) =>
            Moments.Count == 0 || time < Moments[0].Time || time > Moments[^1].Time ? -1
            : Math.Clamp((int)Math.Round((time - Moments[0].Time) / AltitudeSkyCalculator.Step), 0, Moments.Count - 1);

        /// <summary>The moment nearest a time; null outside the night.</summary>
        public SkyMoment At(DateTime time) => IndexAt(time) is int i and >= 0 ? Moments[i] : null;

        /// <summary>The moon's smallest angle from the target while it can be imaged; null without a window.</summary>
        public double? ClosestMoon => Moments.Where(m => m.InWindow && Usable.Any(w => m.Time >= w.Start && m.Time <= w.End)).Select(m => (double?)m.MoonAngle).Min();
    }

    /// <summary>Every target over one night, with the night's twilight and moon, and where the filters' rules came from.</summary>
    public sealed record AltitudeSky(DateTime Evening, DateTime From, DateTime To, NightTwilight Twilight, MoonNight Moon, IReadOnlyList<TargetNight> Targets) {
        /// <summary>"Target Scheduler 5.11.0.0", or null when the built-in darkness check was used and moon avoidance isn't known.</summary>
        public string RulesSource { get; init; }
        /// <summary>Whether moon avoidance was applied (false in the quick first pass, or without Target Scheduler).</summary>
        public bool HasMoonAvoidance { get; init; }
        public ObserverSite Site { get; init; }
        /// <summary>Local sidereal time at <see cref="From"/>, in hours.</summary>
        public double SiderealAtFrom { get; init; }
    }

    /// <summary>
    /// A target on another evening while its peak is dragged, laid over the night on the chart: every time is the local clock
    /// time on that evening, given the date it has on the chart's night.
    /// </summary>
    /// <param name="Row">The row being dragged.</param>
    /// <param name="Shown">The same target on the evening reached.</param>
    /// <param name="Peak">Its transit; it may lie outside the chart.</param>
    /// <param name="MoonPending">Its windows don't take moon avoidance into account yet.</param>
    public sealed record PeakPreview(AltitudeRow Row, AltitudeRow Shown, DateTime Evening, NightTwilight Twilight, SkyPoint Peak, bool MoonPending);

    /// <summary>The moon avoidance verdict for an exposure at a moment, and the separation it needed then (if known).</summary>
    public sealed record MoonVerdict(bool Rejected, double? Needed);

    /// <summary>
    /// A filter's own rules: darkness and moon avoidance. Target Scheduler's implementation is <see cref="TsFilterRules"/>;
    /// a null answer means "not known", and the darkness check then falls back to the sun's altitude.
    /// </summary>
    public interface IFilterRules {
        string Source { get; }
        bool? DarkEnough(DateTime time, FilterPlan plan);
        MoonVerdict Moon(DateTime time, SkyTarget target, FilterPlan plan);
    }

    /// <summary>Another set of rules without its moon avoidance: for a quick first pass, the moon being the slow part.</summary>
    public sealed class WithoutMoon : IFilterRules {
        private readonly IFilterRules inner;
        public WithoutMoon(IFilterRules inner) { this.inner = inner; }
        public string Source => inner.Source;
        public bool? DarkEnough(DateTime time, FilterPlan plan) => inner.DarkEnough(time, plan);
        public MoonVerdict Moon(DateTime time, SkyTarget target, FilterPlan plan) => null;
    }

    /// <summary>
    /// Darkness from a night's known dusk and dawn, no moon avoidance: quick enough to follow the mouse. Leaves out the
    /// templates' minutes offsets, and estimates sunset from the length of twilight.
    /// </summary>
    internal sealed class TwilightOnly : IFilterRules {
        private readonly NightTwilight night;
        public TwilightOnly(NightTwilight night) { this.night = night; }
        public string Source => null;
        public MoonVerdict Moon(DateTime time, SkyTarget target, FilterPlan plan) => null;

        public bool? DarkEnough(DateTime time, FilterPlan plan) {
            var dark = plan.Twilight switch {
                TwilightLevel.Nighttime => night.Astronomical, TwilightLevel.Astronomical => night.Nautical, _ => night.Civil,
            };
            if (dark == null) { return false; }
            var margin = plan.Twilight != TwilightLevel.Civil ? TimeSpan.Zero
                       : night.Nautical is { } n ? (n.Dusk - dark.Dusk) * (5.167 / 6) : TimeSpan.FromMinutes(30);
            return time >= dark.Dusk - margin && time <= dark.Dawn + margin;
        }
    }

    /// <summary>
    /// Altitudes and imaging windows of all of Target Scheduler's targets over a night, per target and per filter. Display
    /// only: TS decides what to image, and also applies rules not modelled here (humidity, exposure plan completion).
    /// </summary>
    public static class AltitudeSkyCalculator {
        private const double SiderealRate = 1.00273790935;
        /// <summary>How much earlier a target transits each day: 3 min 56 s.</summary>
        internal static readonly TimeSpan DailyShift = TimeSpan.FromHours(24 - 24 / SiderealRate);
        internal static readonly TimeSpan Step = TimeSpan.FromMinutes(5);

        /// <summary>The sun's altitude at which each level's darkness starts: TS uses NINA's sunset and twilight times.</summary>
        public static double SunLimit(TwilightLevel level) => level switch {
            TwilightLevel.Civil => -0.833,
            TwilightLevel.Nautical => -6,
            TwilightLevel.Astronomical => -12,
            _ => -18,
        };

        public static string Darkness(TwilightLevel level) => level switch {
            TwilightLevel.Civil => "from sunset",
            TwilightLevel.Nautical => "nautical twilight",
            TwilightLevel.Astronomical => "astronomical twilight",
            _ => "full darkness",
        };

        /// <summary>
        /// From an hour before civil dusk to an hour after civil dawn on whole hours, as the Target Altitude panel; noon to
        /// noon where it doesn't get dark.
        /// </summary>
        public static (DateTime From, DateTime To) Range(DateTime evening, NightTwilight twilight) {
            var night = twilight?.Civil ?? twilight?.Nautical ?? twilight?.Astronomical;
            return night == null ? (evening.Date.AddHours(12), evening.Date.AddHours(36))
                                 : (AltitudeChart.Hour(night.Dusk.AddHours(-1), up: false), AltitudeChart.Hour(night.Dawn.AddHours(1), up: true));
        }

        /// <param name="horizon">The profile's custom horizon by azimuth; null: none.</param>
        /// <param name="moonPosition">The moon's position of date.</param>
        /// <param name="sunAltitude">The sun's altitude at a time, for darkness when <paramref name="rules"/> doesn't say.</param>
        /// <param name="rules">The filters' darkness and moon avoidance rules; null: darkness from the sun, no moon avoidance.</param>
        /// <param name="range">The times to cover; null: the night's own (<see cref="Range"/>).</param>
        public static AltitudeSky Compute(DateTime evening, IReadOnlyList<SkyTarget> targets, ObserverSite site, NightTwilight twilight, MoonNight moon,
                                          Func<double, double?> horizon, Func<DateTime, ObserverSite, SkyPosition> moonPosition,
                                          Func<DateTime, double> sunAltitude, Func<DateTime, double, double> siderealTime = null, IFilterRules rules = null,
                                          (DateTime From, DateTime To)? range = null) {
            siderealTime ??= (t, longitude) => AstroUtil.GetLocalSiderealTime(t, longitude);
            var (from, to) = range ?? Range(evening, twilight);
            var times = new List<DateTime>();
            for (var t = from; t <= to; t += Step) { times.Add(t); }
            double lst = siderealTime(from, site.Longitude);
            // UTC, so a clock change during the night doesn't bend the curves.
            var hours = times.Select(t => lst + SiderealRate * (t.ToUniversalTime() - from.ToUniversalTime()).TotalHours).ToArray();
            var moons = times.Select(t => moonPosition(t, site)).ToArray();
            var suns = times.Select(sunAltitude).ToArray();

            var nights = targets.Select(target => {
                // A target without exposure plans gets one unnamed plan at its own darkness, so it still has a window.
                bool named = target.Filters.Count > 0;
                var plans = named ? target.Filters : new[] { new FilterPlan("", "") { Twilight = target.Twilight } };
                var blocked = plans.Select(_ => new string[times.Count]).ToArray();
                // Filters with the same moon avoidance settings share TS's answers; each set is asked on a coarse grid (see MoonTimeline).
                var moonTimelines = new Dictionary<(double, int, double, double, double, bool), MoonTimeline>();
                MoonTimeline MoonOf(FilterPlan p) {
                    var key = (p.MoonSeparation, p.MoonWidth, p.MoonRelaxScale, p.MoonRelaxMaxAltitude, p.MoonRelaxMinAltitude, p.MoonDownEnabled);
                    if (!moonTimelines.TryGetValue(key, out var line)) { moonTimelines[key] = line = new MoonTimeline(i => rules?.Moon(times[i], target, p), times.Count); }
                    return line;
                }
                var moments = new List<SkyMoment>(times.Count);
                for (int i = 0; i < times.Count; i++) {
                    double ha = Normalize(15 * (hours[i] - target.RaHours));
                    double alt = AstroUtil.GetAltitude(ha, site.Latitude, target.DecDegrees);
                    double az = AstroUtil.GetAzimuth(ha, alt, site.Latitude, target.DecDegrees);
                    double floor = Math.Max(0, target.MinAltitude);
                    bool behindHorizon = false;
                    if (target.UseCustomHorizon && horizon?.Invoke(az) is double h && h + target.HorizonOffset > floor) {
                        floor = h + target.HorizonOffset;
                        behindHorizon = true;
                    }
                    double angle = TargetAltitude.AngleBetween(new SkyPosition(target.RaHours, target.DecDegrees), moons[i]);
                    string sky = Blocked(target, alt, floor, behindHorizon, ha);
                    for (int f = 0; f < plans.Count; f++) {
                        blocked[f][i] = sky ?? FilterBlocked(times[i], plans[f], suns[i], angle, rules, MoonOf(plans[f]), i);
                    }
                    moments.Add(new SkyMoment(times[i], alt, az, floor, angle, sky ?? Combined(blocked, i)));
                }
                var filters = plans.Select((p, f) => new FilterNight(p, blocked[f], Windows(blocked[f], times, target.MinimumMinutes, from, to))).ToList();
                return new TargetNight(target, moments, Windows(moments.Select(m => m.Blocked).ToList(), times, target.MinimumMinutes, from, to)) {
                    Filters = named ? filters : Array.Empty<FilterNight>(),
                };
            }).ToList();
            return new AltitudeSky(evening.Date, from, to, twilight ?? NightTwilight.None, moon, nights) {
                RulesSource = rules?.Source, HasMoonAvoidance = rules != null && rules is not WithoutMoon, Site = site, SiderealAtFrom = lst,
            };
        }

        /// <summary>How many days later a target peaks this much later in the night (negative: earlier in the year).</summary>
        public static int DaysFor(TimeSpan moved) => (int)Math.Round(-(moved / DailyShift));

        /// <summary>A target's transit some days from the night on the chart, at the clock time it has then.</summary>
        public static SkyPoint PeakOn(AltitudeSky sky, SkyTarget target, int days) {
            var from = sky.From.AddDays(days);
            double wait = ((target.RaHours - SiderealOn(sky, from)) % 24 + 24) % 24 / SiderealRate;
            var transit = from.ToUniversalTime().AddHours(wait).ToLocalTime().AddDays(-days);
            return new SkyPoint(DateTime.SpecifyKind(transit, sky.From.Kind), AstroUtil.GetAltitude(0, sky.Site.Latitude, target.DecDegrees));
        }

        /// <summary>Sidereal time worked out from the night's own, without asking NINA.</summary>
        private static double SiderealOn(AltitudeSky sky, DateTime t) =>
            sky.SiderealAtFrom + SiderealRate * (t.ToUniversalTime() - sky.From.ToUniversalTime()).TotalHours;

        /// <summary>
        /// One target some days from the night on the chart, with its windows, over the chart's hours and with the chart's dates.
        /// Without <paramref name="moonPosition"/> it is quick enough to follow the mouse: darkness comes from the twilight given, and
        /// moon avoidance and the moon's angle are left out.
        /// </summary>
        /// <param name="twilight">That evening's twilight, with its real dates.</param>
        public static TargetNight OnDate(AltitudeSky sky, SkyTarget target, int days, NightTwilight twilight, Func<double, double?> horizon,
                                         Func<DateTime, ObserverSite, SkyPosition> moonPosition = null, Func<DateTime, double> sunAltitude = null, IFilterRules rules = null) {
            bool quick = moonPosition == null;
            var night = Compute(sky.Evening.AddDays(days), new[] { target }, sky.Site, twilight, null, horizon, quick ? (_, _) => new SkyPosition(0, 0) : moonPosition,
                                quick ? _ => -90 : sunAltitude, (t, _) => SiderealOn(sky, t), quick ? new TwilightOnly(twilight) : rules,
                                (sky.From.AddDays(days), sky.To.AddDays(days))).Targets[0];
            List<ImagingWindow> Move(IReadOnlyList<ImagingWindow> windows) => windows.Select(w => w with { Start = w.Start.AddDays(-days), End = w.End.AddDays(-days) }).ToList();
            return new TargetNight(target, night.Moments.Select(m => m with { Time = m.Time.AddDays(-days) }).ToList(), Move(night.Windows)) {
                Filters = night.Filters.Select(f => f with { Windows = Move(f.Windows) }).ToList(),
            };
        }

        /// <summary>The same clock times, some days away.</summary>
        public static NightTwilight Shifted(NightTwilight twilight, int days) {
            DarkPeriod Move(DarkPeriod p) => p == null ? null : new DarkPeriod(p.Dusk.AddDays(days), p.Dawn.AddDays(days));
            return new NightTwilight(Move(twilight.Civil), Move(twilight.Nautical), Move(twilight.Astronomical));
        }

        /// <summary>Why the target can't be imaged at this moment whatever the filter, the first rule it fails; null if none.</summary>
        internal static string Blocked(SkyTarget t, double altitude, double floor, bool behindHorizon, double hourAngle) {
            if (altitude <= 0) { return "below the horizon"; }
            if (altitude < floor) { return behindHorizon ? $"behind the custom horizon ({floor:0}°)" : $"below the project's minimum altitude ({floor:0}°)"; }
            if (t.MaxAltitude > 0 && altitude > t.MaxAltitude) { return $"above the project's maximum altitude ({t.MaxAltitude:0}°)"; }
            if (t.MeridianWindowMinutes > 0 && Math.Abs(hourAngle) * 4 > t.MeridianWindowMinutes) { return $"outside the meridian window (±{t.MeridianWindowMinutes:0} min)"; }
            return null;
        }

        /// <summary>Why this filter can't be used now, the sky allowing the target: too bright, or the moon; null if it can.</summary>
        internal static string FilterBlocked(DateTime time, FilterPlan plan, double sun, double moonAngle, IFilterRules rules, MoonTimeline moonTimeline, int index) {
            bool dark = rules?.DarkEnough(time, plan) ?? sun <= SunLimit(plan.Twilight);
            if (!dark) { return $"too bright: needs {Darkness(plan.Twilight)}"; }
            if (plan.MoonAvoidance && rules != null && moonTimeline.At(index) is { Rejected: true } moon) {
                return moon.Needed is double needed ? $"moon {moonAngle:0}° away, needs {needed:0}°" : $"moon avoidance ({moonAngle:0}° away)";
            }
            return null;
        }

        /// <summary>
        /// Moon avoidance verdicts for one target and one set of moon settings, at the night's moments. Target Scheduler works
        /// the moon out afresh on every call, which is slow, and the verdict changes slowly, so it is asked only every
        /// <see cref="Grid"/> moments, lazily; where two neighbouring grid answers differ, the change is found by bisection to
        /// the single moment. A change and change back within one grid step can be missed.
        /// </summary>
        internal sealed class MoonTimeline {
            internal const int Grid = 12; // an hour
            private readonly Func<int, MoonVerdict> ask;
            private readonly int count;
            private readonly Dictionary<int, MoonVerdict> answers = new();

            public MoonTimeline(Func<int, MoonVerdict> ask, int count) { this.ask = ask; this.count = count; }

            /// <summary>How many times TS was asked.</summary>
            public int Asked => answers.Count;

            private MoonVerdict Ask(int i) => answers.TryGetValue(i, out var v) ? v : answers[i] = ask(i);

            public MoonVerdict At(int i) {
                int lo = i / Grid * Grid, hi = Math.Min(lo + Grid, count - 1);
                var a = Ask(lo);
                if (i == lo || a == null) { return a; }
                var b = Ask(hi);
                if (b == null || a.Rejected == b.Rejected) { return i - lo <= hi - i ? a : b; }
                // a holds from lo, b up to hi: find the first moment with b's verdict.
                while (hi - lo > 1) {
                    int mid = (lo + hi) / 2;
                    var m = Ask(mid);
                    if (m == null) { return i - lo <= hi - i ? a : b; }
                    if (m.Rejected == a.Rejected) { lo = mid; a = m; } else { hi = mid; b = m; }
                }
                return i <= lo ? a : b;
            }
        }

        /// <summary>Null if any filter can be used; otherwise their reason when they agree, or each filter's.</summary>
        private static string Combined(string[][] blocked, int i) {
            if (blocked.Any(b => b[i] == null)) { return null; }
            var reasons = blocked.Select(b => b[i]).Distinct().ToList();
            return reasons.Count == 1 ? reasons[0] : "no filter can be used";
        }

        /// <summary>Runs of moments with nothing blocking. Each edge is half a step from its moment, so a window is as long as its moments cover.</summary>
        internal static List<ImagingWindow> Windows(IReadOnlyList<string> blocked, IReadOnlyList<DateTime> times, double minimumMinutes, DateTime from, DateTime to) {
            var windows = new List<ImagingWindow>();
            var half = Step / 2;
            int start = -1;
            for (int i = 0; i <= blocked.Count; i++) {
                bool inside = i < blocked.Count && blocked[i] == null;
                if (inside && start < 0) { start = i; }
                if (!inside && start >= 0) {
                    var a = start == 0 ? from : times[start] - half;
                    var b = i == blocked.Count ? to : times[i - 1] + half;
                    windows.Add(new ImagingWindow(a, b, (b - a).TotalMinutes < minimumMinutes));
                    start = -1;
                }
            }
            return windows;
        }

        /// <summary>Degrees, -180 to 180.</summary>
        private static double Normalize(double degrees) {
            degrees %= 360;
            return degrees > 180 ? degrees - 360 : degrees < -180 ? degrees + 360 : degrees;
        }
    }
}
