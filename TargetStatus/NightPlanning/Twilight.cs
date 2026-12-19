using NINA.Astrometry;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    public enum TwilightKind { Civil, Nautical, Astronomical }

    /// <summary>Observing site, from a NINA profile. Degrees and metres.</summary>
    public sealed record ObserverSite(double Latitude, double Longitude, double Elevation) {
        public bool IsNear(ObserverSite other) =>
            other != null && Math.Abs(Latitude - other.Latitude) < 0.05 && Math.Abs(Longitude - other.Longitude) < 0.05;
    }

    /// <summary>One dusk-to-dawn period.</summary>
    public sealed record DarkPeriod(DateTime Dusk, DateTime Dawn);

    /// <summary>The same night's civil, nautical and astronomical darkness; null where it doesn't get that dark.</summary>
    public sealed record NightTwilight(DarkPeriod Civil, DarkPeriod Nautical, DarkPeriod Astronomical) {
        public static readonly NightTwilight None = new(null, null, null);

        public DarkPeriod For(TwilightKind kind) => kind switch {
            TwilightKind.Civil => Civil,
            TwilightKind.Nautical => Nautical,
            _ => Astronomical,
        };
    }

    /// <summary>Finds the night a moment belongs to, with NINA's own twilight calculation.</summary>
    public sealed class TwilightCalculator {
        /// <summary>Dusk and dawn within the 24 h that start at the given local time.</summary>
        public delegate (DateTime? Dusk, DateTime? Dawn) Events(TwilightKind kind, DateTime from, ObserverSite site);

        private readonly Events events;

        public TwilightCalculator(Events events = null) { this.events = events ?? FromNina; }

        private static (DateTime?, DateTime?) FromNina(TwilightKind kind, DateTime from, ObserverSite s) {
            var e = kind switch {
                TwilightKind.Civil => AstroUtil.GetCivilNightTimes(from, s.Latitude, s.Longitude, s.Elevation),
                TwilightKind.Nautical => AstroUtil.GetNauticalNightTimes(from, s.Latitude, s.Longitude, s.Elevation),
                _ => AstroUtil.GetNightTimes(from, s.Latitude, s.Longitude, s.Elevation),
            };
            return (e?.Set, e?.Rise);
        }

        /// <summary>The night <paramref name="at"/> falls in, or the next one if it is daytime.</summary>
        public NightTwilight NightOf(DateTime at, ObserverSite site, TwilightKind kind) {
            var chosen = Find(kind, at, site);
            // Anchor the others to the middle of the chosen night, so all three describe the same one.
            var anchor = chosen == null ? at : chosen.Dusk + (chosen.Dawn - chosen.Dusk) / 2;
            DarkPeriod Get(TwilightKind k) => k == kind ? chosen : Find(k, anchor, site);
            return new NightTwilight(Get(TwilightKind.Civil), Get(TwilightKind.Nautical), Get(TwilightKind.Astronomical));
        }

        private DarkPeriod Find(TwilightKind kind, DateTime at, ObserverSite site) {
            // Three consecutive days of events, paired by time rather than by calendar day: the PC's clock may be in
            // another time zone than the site, and then a night doesn't run from one local noon to the next.
            var dusks = new List<DateTime>();
            var dawns = new List<DateTime>();
            for (int d = -1; d <= 1; d++) {
                var (dusk, dawn) = events(kind, at.Date.AddDays(d).AddHours(12), site);
                if (dusk is DateTime s) { dusks.Add(s); }
                if (dawn is DateTime r) { dawns.Add(r); }
            }
            return Pick(dusks, dawns, at);
        }

        internal static DarkPeriod Pick(IReadOnlyList<DateTime> dusks, IReadOnlyList<DateTime> dawns, DateTime at) {
            foreach (var dawn in dawns.Where(x => x > at).OrderBy(x => x)) {
                var before = dusks.Where(x => x < dawn && dawn - x < TimeSpan.FromHours(24)).ToList();
                if (before.Count == 0) { continue; }
                var dusk = before.Max();
                // No darkness within a day of the request: report none rather than a night days away.
                return dusk - at < TimeSpan.FromHours(24) ? new DarkPeriod(dusk, dawn) : null;
            }
            return null;
        }
    }
}
