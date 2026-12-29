using NINA.Astrometry;
using System;
using System.Collections.Generic;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>The moon on one night: its phase, and its altitude over the chart's time range.</summary>
    public sealed class MoonNight {
        /// <summary>Lit share of the disc, 0 to 1.</summary>
        public double Illumination { get; init; }
        public bool Waxing { get; init; }
        /// <summary>Seen from the southern hemisphere the disc is upside down.</summary>
        public bool Southern { get; init; }
        public IReadOnlyList<SkyPoint> Track { get; init; } = Array.Empty<SkyPoint>();
        /// <summary>Within the chart's time range; null if it doesn't happen then.</summary>
        public DateTime? Rise { get; init; }
        public DateTime? Set { get; init; }

        public string PhaseName =>
            Illumination < 0.03 ? "New moon"
            : Illumination > 0.97 ? "Full moon"
            : Illumination is > 0.45 and < 0.55 ? (Waxing ? "First quarter" : "Last quarter")
            : (Waxing ? "Waxing " : "Waning ") + (Illumination < 0.5 ? "crescent" : "gibbous");

        public string PercentText => $"{100 * Illumination:0}%";

        /// <summary>"Waxing crescent 16% · sets 21:06".</summary>
        public string Text {
            get {
                string rise = Rise is DateTime r ? $"rises {r:HH:mm}" : null, set = Set is DateTime s ? $"sets {s:HH:mm}" : null;
                string when = rise != null && set != null ? (Rise < Set ? $"{rise}, {set}" : $"{set}, {rise}")
                            : rise ?? set ?? (Track.Count == 0 ? null : Track[0].Altitude > MoonCalculator.Horizon ? "up all night" : "down all night");
                return $"{PhaseName} {PercentText}" + (when == null ? "" : $" · {when}");
            }
        }
    }

    /// <summary>Moon phase, altitude, rise and set, from NINA's own astronomy.</summary>
    public sealed class MoonCalculator {
        /// <summary>Altitude of the moon's centre at rise and set (refraction and radius); agrees with NINA's rise and set times to about a minute.</summary>
        internal const double Horizon = -0.57;

        private readonly Func<DateTime, ObserverSite, double> altitude;
        private readonly Func<DateTime, ObserverSite, (double Illumination, bool Waxing)> phase;

        public MoonCalculator(Func<DateTime, ObserverSite, double> altitude = null, Func<DateTime, ObserverSite, (double, bool)> phase = null) {
            this.altitude = altitude ?? ((t, s) => AstroUtil.GetMoonAltitude(t, Observer(s)));
            this.phase = phase ?? ((t, s) => (AstroUtil.GetMoonIllumination(t, Observer(s)), AstroUtil.GetMoonPositionAngle(t, Observer(s)) > 0));
        }

        private static ObserverInfo Observer(ObserverSite s) => new() { Latitude = s.Latitude, Longitude = s.Longitude, Elevation = s.Elevation };

        public MoonNight Night(DateTime from, DateTime to, ObserverSite site) {
            var track = SkyTrack.Of(from, to, t => altitude(t, site), Horizon);
            var at = Phase(from + (to - from) / 2, site);
            return new MoonNight {
                Illumination = at.Illumination, Waxing = at.Waxing, Southern = at.Southern, Track = track.Points, Rise = track.Rise, Set = track.Set,
            };
        }

        /// <summary>Only the phase at a moment, without the altitudes, which take far longer.</summary>
        public MoonNight Phase(DateTime time, ObserverSite site) {
            var (illumination, waxing) = phase(time, site);
            return new MoonNight { Illumination = Math.Clamp(illumination, 0, 1), Waxing = waxing, Southern = site.Latitude < 0 };
        }
    }
}
