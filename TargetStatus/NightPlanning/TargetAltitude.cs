using NINA.Astrometry;
using Nina.Plugin.TargetStatus.Data;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>A target's position of date (JNOW), and the altitudes its project allows (maximum 0: no limit).</summary>
    public sealed record SkyPosition(double RaHours, double DecDegrees, double MinAltitude = 0, double MaxAltitude = 0);

    /// <summary>
    /// Altitude over the night for the chart's target curves. Display only: the plan is TS's, and TS applies the
    /// limits itself, along with rules that aren't drawn (custom horizon, meridian window, moon).
    /// </summary>
    public sealed class TargetAltitude {
        /// <summary>Sidereal hours per clock hour.</summary>
        private const double SiderealRate = 1.00273790935;

        private readonly Func<DateTime, double, double> siderealTime;
        private readonly Func<IReadOnlyDictionary<string, SkyPosition>> loadPositions;
        private readonly Func<DateTime, ObserverSite, SkyPosition> moonPosition;

        /// <param name="loadPositions">Positions by TS target GUID.</param>
        /// <param name="siderealTime">Local sidereal time in hours for a local time and longitude.</param>
        /// <param name="moonPosition">The moon's position of date; null: no moon angles.</param>
        public TargetAltitude(Func<IReadOnlyDictionary<string, SkyPosition>> loadPositions, Func<DateTime, double, double> siderealTime = null,
                              Func<DateTime, ObserverSite, SkyPosition> moonPosition = null) {
            this.moonPosition = moonPosition;
            this.loadPositions = loadPositions;
            this.siderealTime = siderealTime ?? ((t, longitude) => AstroUtil.GetLocalSiderealTime(t, longitude));
        }

        /// <summary>Positions from TS's database (read-only), precessed to today by NINA.</summary>
        public static TargetAltitude FromTargetScheduler() => new(() => new TsDatabase().LoadCoordinates().ToDictionary(
            c => c.Key,
            c => {
                var now = new Coordinates(Angle.ByHours(c.Value.RaHours), Angle.ByDegree(c.Value.DecDegrees), (Epoch)c.Value.EpochCode).Transform(Epoch.JNOW);
                return new SkyPosition(now.RA, now.Dec, c.Value.MinAltitude, c.Value.MaxAltitude);
            }, StringComparer.OrdinalIgnoreCase), moonPosition: NinaMoon);

        /// <summary>The same NINA call TS uses for its moon separation.</summary>
        internal static SkyPosition NinaMoon(DateTime t, ObserverSite s) {
            var moon = AstroUtil.GetMoonPosition(t, AstroUtil.GetJulianDate(t), new ObserverInfo { Latitude = s.Latitude, Longitude = s.Longitude, Elevation = s.Elevation });
            return new SkyPosition(moon.RA, moon.Dec);
        }

        /// <summary>Degrees between two positions.</summary>
        internal static double AngleBetween(SkyPosition a, SkyPosition b) {
            double Rad(double degrees) => degrees * Math.PI / 180;
            double cos = Math.Sin(Rad(a.DecDegrees)) * Math.Sin(Rad(b.DecDegrees))
                       + Math.Cos(Rad(a.DecDegrees)) * Math.Cos(Rad(b.DecDegrees)) * Math.Cos(Rad(15 * (a.RaHours - b.RaHours)));
            return Math.Acos(Math.Clamp(cos, -1, 1)) * 180 / Math.PI;
        }

        public IReadOnlyDictionary<string, SkyPosition> LoadPositions() => loadPositions();

        /// <summary>Lane → altitude track, for every planned target whose position is known.</summary>
        public Dictionary<string, SkyTrack> Night(NightPlan plan, IReadOnlyDictionary<string, SkyPosition> positions, ObserverSite site) {
            var tracks = new Dictionary<string, SkyTrack>();
            var (from, to) = NightPlanBuilder.ChartRange(plan);
            double? sidereal = null;
            List<(DateTime Time, SkyPosition Position)> moon = null; // hourly: it moves half a degree an hour
            foreach (var b in plan.Blocks.Where(b => !b.IsWait && b.TargetId != null)) {
                if (tracks.ContainsKey(b.Lane) || !positions.TryGetValue(b.TargetId, out var p)) { continue; }
                moon ??= moonPosition == null ? new() : Enumerable.Range(0, (int)Math.Ceiling((to - from).TotalHours) + 1)
                    .Select(h => from.AddHours(h)).Select(t => (t, moonPosition(t, site))).ToList();
                double lst = sidereal ??= siderealTime(from, site.Longitude);
                tracks[b.Lane] = SkyTrack.Of(from, to, t => {
                    // UTC, so a clock change during the night doesn't bend the curve.
                    double hours = lst + SiderealRate * (t.ToUniversalTime() - from.ToUniversalTime()).TotalHours - p.RaHours;
                    return AstroUtil.GetAltitude(15 * hours, site.Latitude, p.DecDegrees);
                }, horizon: 0) with { MinAltitude = Math.Max(0, p.MinAltitude), MaxAltitude = p.MaxAltitude > 0 ? p.MaxAltitude : 90,
                    MoonAngles = moon.Select(m => new SkyPoint(m.Time, AngleBetween(p, m.Position))).ToList() };
            }
            return tracks;
        }
    }
}
