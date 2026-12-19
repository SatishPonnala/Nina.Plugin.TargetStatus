using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    public sealed record SkyPoint(DateTime Time, double Altitude);

    /// <summary>Altitude of something in the sky over a time range, with its first rise and set in it (null if none).</summary>
    public sealed record SkyTrack(IReadOnlyList<SkyPoint> Points, DateTime? Rise, DateTime? Set) {
        private static readonly TimeSpan Step = TimeSpan.FromMinutes(10);

        /// <summary>The altitudes at which the target may be imaged.</summary>
        public double MinAltitude { get; init; }
        public double MaxAltitude { get; init; } = 90;

        /// <summary>The track above the horizon, cut wherever it enters or leaves the allowed altitudes. Neighbours share their end point.</summary>
        public List<(bool Allowed, List<SkyPoint> Points)> Pieces() {
            var pieces = new List<(bool Allowed, List<SkyPoint> Points)>();
            var levels = new[] { 0, MinAltitude, MaxAltitude }.Distinct().ToList();
            for (int i = 1; i < Points.Count; i++) {
                var (a, b) = (Points[i - 1], Points[i]);
                var ends = levels.Where(l => (a.Altitude - l) * (b.Altitude - l) < 0)
                    .Select(l => new SkyPoint(a.Time + (b.Time - a.Time) * ((l - a.Altitude) / (b.Altitude - a.Altitude)), l))
                    .OrderBy(p => p.Time).Append(b);
                var from = a;
                foreach (var to in ends) {
                    double middle = (from.Altitude + to.Altitude) / 2;
                    if (middle > 0) {
                        bool allowed = middle >= MinAltitude && middle <= MaxAltitude;
                        if (pieces.Count == 0 || pieces[^1].Allowed != allowed || pieces[^1].Points[^1] != from) { pieces.Add((allowed, new List<SkyPoint> { from })); }
                        pieces[^1].Points.Add(to);
                    }
                    from = to;
                }
            }
            return pieces;
        }

        public SkyPoint Highest => Points.MaxBy(p => p.Altitude);

        /// <summary>Degrees between this and the moon over the same time range; empty if unknown.</summary>
        public IReadOnlyList<SkyPoint> MoonAngles { get; init; } = Array.Empty<SkyPoint>();

        public double At(DateTime time) => At(Points, time);

        public double? MoonAngleAt(DateTime time) => MoonAngles.Count < 2 ? null : At(MoonAngles, time);

        internal static double At(IReadOnlyList<SkyPoint> points, DateTime time) {
            int i = 1;
            while (i < points.Count - 1 && points[i].Time < time) { i++; }
            var (a, b) = (points[i - 1], points[i]);
            return a.Altitude + (b.Altitude - a.Altitude) * Math.Clamp((time - a.Time) / (b.Time - a.Time), 0, 1);
        }

        public static SkyTrack Of(DateTime from, DateTime to, Func<DateTime, double> altitude, double horizon) {
            var track = new List<SkyPoint>();
            for (var t = from; t < to; t += Step) { track.Add(new SkyPoint(t, altitude(t))); }
            track.Add(new SkyPoint(to, altitude(to)));

            DateTime? rise = null, set = null;
            for (int i = 1; i < track.Count; i++) {
                var (a, b) = (track[i - 1], track[i]);
                if ((a.Altitude > horizon) == (b.Altitude > horizon)) { continue; }
                var at = a.Time + (b.Time - a.Time) * ((horizon - a.Altitude) / (b.Altitude - a.Altitude));
                if (b.Altitude > a.Altitude) { rise ??= at; } else { set ??= at; }
            }
            return new SkyTrack(track, rise, set);
        }
    }
}
