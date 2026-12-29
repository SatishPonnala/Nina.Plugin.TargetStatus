using CommunityToolkit.Mvvm.Input;
using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using RelayCommand = CommunityToolkit.Mvvm.Input.RelayCommand;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>One day of the moon calendar; its moon (phase only) is that of the night that starts on it.</summary>
    public sealed record MoonDay(DateTime Date, bool InMonth, bool IsToday, bool IsSelected, MoonNight Moon) {
        public int Number => Date.Day;
        public string Name => Moon == null ? $"{Date:ddd d MMM yyyy}" : $"{Date:ddd d MMM yyyy}, {Moon.PhaseName} {Moon.PercentText}";
    }

    /// <summary>A day in full: moon and sun between its two midnights. The times are null until worked out.</summary>
    public sealed record MoonDayDetails(string Phase, string Age, string MoonFirst, string MoonSecond, string Sunrise, string Sunset, string DawnStart, string DuskEnd);

    /// <summary>
    /// A month of moon phases to pick a night from. The phases and a day's times are worked out in the background, with
    /// NINA's astronomy. UI thread only, except inside Task.Run.
    /// </summary>
    public sealed class MoonCalendarViewModel : BaseINPC {
        internal const double SynodicMonth = 29.530588;
        private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(80);
        private const int Cells = 42; // six weeks, so the calendar keeps its size

        private readonly Func<ObserverSite> site;
        private readonly MoonCalculator moonCalculator;
        private readonly Func<DateTime, ObserverSite, SkyPosition> moonPosition;
        private readonly Func<DateTime, ObserverSite, double> sunAltitude;
        private readonly Action<DateTime> pick;
        private readonly Func<DateTime> now;
        private readonly Dictionary<DateTime, MoonNight> phases = new();
        private readonly Dictionary<DateTime, MoonDayDetails> known = new();
        private ObserverSite phasesSite; // both are for this site
        private DateTime month, selected, described;
        private int monthGeneration, dayGeneration;

        /// <param name="site">The observing site; null while it isn't known, and the days then have no moon.</param>
        /// <param name="pick">Called with the day clicked.</param>
        public MoonCalendarViewModel(Func<ObserverSite> site, MoonCalculator moonCalculator, Func<DateTime, ObserverSite, SkyPosition> moonPosition,
                                     Func<DateTime, ObserverSite, double> sunAltitude, Action<DateTime> pick, Func<DateTime> now = null) {
            this.site = site;
            this.moonCalculator = moonCalculator;
            this.moonPosition = moonPosition;
            this.sunAltitude = sunAltitude;
            this.pick = pick;
            this.now = now ?? (() => DateTime.Now);
            PreviousCommand = new RelayCommand(() => _ = ShowMonthAsync(month.AddMonths(-1)));
            NextCommand = new RelayCommand(() => _ = ShowMonthAsync(month.AddMonths(1)));
            PreviousYearCommand = new RelayCommand(() => _ = ShowMonthAsync(month.AddYears(-1)));
            NextYearCommand = new RelayCommand(() => _ = ShowMonthAsync(month.AddYears(1)));
            TodayCommand = new RelayCommand(() => _ = SelectAsync(this.now().Date));
            SelectCommand = new RelayCommand<MoonDay>(day => { if (day != null) { _ = SelectAsync(day.Date); } });
        }

        public RelayCommand PreviousCommand { get; }
        public RelayCommand NextCommand { get; }
        public RelayCommand PreviousYearCommand { get; }
        public RelayCommand NextYearCommand { get; }
        public RelayCommand TodayCommand { get; }
        public RelayCommand<MoonDay> SelectCommand { get; }

        public string Title => $"{month:MMMM yyyy}";
        /// <summary>The day the lines under the month are about: the one under the pointer, else the chosen one.</summary>
        public string DescribedText => $"{described:ddd d MMM yyyy}";

        /// <summary>"SUN" to "SAT".</summary>
        public IReadOnlyList<string> WeekDays => Enumerable.Range(0, 7)
            .Select(i => CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)i).ToUpper(CultureInfo.CurrentCulture)).ToList();

        private IReadOnlyList<MoonDay> days = Array.Empty<MoonDay>();
        public IReadOnlyList<MoonDay> Days { get => days; private set { days = value; RaisePropertyChanged(); } }

        private MoonDayDetails details;
        /// <summary>Null until worked out.</summary>
        public MoonDayDetails Details { get => details; private set { details = value; RaisePropertyChanged(); } }

        /// <summary>Opens on a date, without picking it.</summary>
        public Task ShowAsync(DateTime date) {
            selected = date.Date;
            return Task.WhenAll(ShowMonthAsync(selected), DescribeAsync(selected));
        }

        internal Task SelectAsync(DateTime date) {
            var done = ShowAsync(date);
            pick(date.Date);
            return done;
        }

        private async Task ShowMonthAsync(DateTime date) {
            int mine = ++monthGeneration;
            month = new DateTime(date.Year, date.Month, 1);
            RaisePropertyChanged(nameof(Title));
            var place = site();
            if (!Equals(place, phasesSite)) { phases.Clear(); known.Clear(); phasesSite = place; }
            Fill();
            var missing = days.Where(d => d.Moon == null).Select(d => d.Date).ToList();
            if (place == null || moonCalculator == null || missing.Count == 0) { return; }
            try {
                // The middle of the night, as the phase shown above the chart.
                var found = await Task.Run(() => missing.Select(d => (Date: d, Moon: moonCalculator.Phase(d.AddDays(1), place))).ToList());
                if (!Equals(place, phasesSite)) { return; }
                foreach (var f in found) { phases[f.Date] = f.Moon; }
                if (mine == monthGeneration) { Fill(); }
            } catch (Exception ex) {
                Logger.Warning($"TargetStatus: Moon calendar: no phases for {month:yyyy-MM}: {ex.Message}");
            }
        }

        private void Fill() {
            var start = month.AddDays(-(int)month.DayOfWeek);
            var today = now().Date;
            Days = Enumerable.Range(0, Cells).Select(i => start.AddDays(i))
                .Select(d => new MoonDay(d, d.Month == month.Month, d == today, d == selected, phases.GetValueOrDefault(d))).ToList();
        }

        /// <summary>Describes the day under the pointer, or the chosen one again for null.</summary>
        public Task HoverAsync(MoonDay day) {
            var date = day?.Date ?? selected;
            return date == described ? Task.CompletedTask : DescribeAsync(date);
        }

        /// <summary>The phase at once when it is known, the times when they are worked out; days only passed over are skipped.</summary>
        private async Task DescribeAsync(DateTime date) {
            int mine = ++dayGeneration;
            described = date;
            RaisePropertyChanged(nameof(DescribedText));
            var place = site();
            if (place == null || moonCalculator == null) { Details = null; return; }
            if (known.TryGetValue(date, out var ready)) { Details = ready; return; }
            Details = phases.TryGetValue(date, out var phase) ? new MoonDayDetails(PhaseText(phase), AgeText(phase), null, null, null, null, null, null) : null;
            try {
                if (date != selected) { await Task.Delay(HoverDelay); }
                if (mine != dayGeneration) { return; }
                var found = await Task.Run(() => Describe(date, place));
                if (Equals(place, phasesSite)) { known[date] = found; }
                if (mine == dayGeneration) { Details = found; }
            } catch (Exception ex) {
                Logger.Warning($"TargetStatus: Moon calendar: no times for {date:yyyy-MM-dd}: {ex.Message}");
            }
        }

        private static string PhaseText(MoonNight moon) => $"{moon.PhaseName} {moon.PercentText}";
        private static string AgeText(MoonNight moon) => $"Moon age: {Age(moon):0} d";

        private MoonDayDetails Describe(DateTime date, ObserverSite place) {
            var next = date.AddDays(1);
            var moon = moonCalculator.Night(date, next, place);
            var phase = moonCalculator.Phase(next, place);
            string Moon(string name, DateTime? at, bool rising) => at is not { } t ? $"No {name.ToLowerInvariant()}"
                : $"{name}: {t:HH:mm}" + (moonPosition == null ? "" : $" ({Azimuth(moonPosition(t, place).DecDegrees, place.Latitude, MoonCalculator.Horizon, rising):0}°)");
            var events = new[] { (At: moon.Rise, Text: Moon("Moonrise", moon.Rise, true)), (At: moon.Set, Text: Moon("Moonset", moon.Set, false)) }.OrderBy(e => e.At ?? DateTime.MaxValue).ToList();

            var seen = new Dictionary<DateTime, double>(); // both tracks use the same moments
            double Sun(DateTime t) => seen.TryGetValue(t, out var a) ? a : seen[t] = sunAltitude(t, place);
            var day = SkyTrack.Of(date, next, Sun, -0.833);
            var dark = SkyTrack.Of(date, next, Sun, -18);
            string Time(string name, DateTime? at) => at is { } t ? $"{name}: {t:HH:mm}" : $"{name}: none";
            return new MoonDayDetails(PhaseText(phase), AgeText(phase), events[0].Text, events[1].Text,
                                      Time("Sunrise", day.Rise), Time("Sunset", day.Set), Time("Start", dark.Rise), Time("End", dark.Set));
        }

        /// <summary>Days since new moon, from the lit share: good to about a day, as the moon's speed varies.</summary>
        internal static double Age(MoonNight moon) {
            double half = Math.Acos(Math.Clamp(1 - 2 * moon.Illumination, -1, 1)) / (2 * Math.PI);
            return (moon.Waxing ? half : 1 - half) * SynodicMonth;
        }

        /// <summary>Degrees from north through east at which something at this declination rises or sets.</summary>
        internal static double Azimuth(double declination, double latitude, double altitude, bool rising) {
            double Rad(double degrees) => degrees * Math.PI / 180;
            double cos = (Math.Sin(Rad(declination)) - Math.Sin(Rad(latitude)) * Math.Sin(Rad(altitude))) / (Math.Cos(Rad(latitude)) * Math.Cos(Rad(altitude)));
            double east = Math.Acos(Math.Clamp(cos, -1, 1)) * 180 / Math.PI;
            return rising ? east : 360 - east;
        }
    }
}
