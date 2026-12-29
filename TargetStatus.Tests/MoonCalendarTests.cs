using Nina.Plugin.TargetStatus.Altitudes;
using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class MoonCalendarTests {
        private static readonly ObserverSite Site = new(31.5, -99.4, 600);
        private static readonly DateTime Today = new(2026, 12, 29);
        private static readonly DateTime NewMoon = new(2026, 12, 9);

        /// <summary>Phase from the days since the new moon of 9 December 2026.</summary>
        private static (double, bool) Phase(DateTime t, ObserverSite s) {
            double cycle = ((t - NewMoon).TotalDays / MoonCalendarViewModel.SynodicMonth % 1 + 1) % 1;
            return ((1 - Math.Cos(2 * Math.PI * cycle)) / 2, cycle < 0.5);
        }

        /// <summary>Highest at an hour of the day, up for half of it.</summary>
        private static double Wave(DateTime t, double hour, double height) => height * Math.Cos(2 * Math.PI * (t.TimeOfDay.TotalHours - hour) / 24);

        private static MoonCalendarViewModel Calendar(List<DateTime> picked, Func<ObserverSite> site = null) =>
            new(site ?? (() => Site), new MoonCalculator((t, _) => Wave(t, 5, 50), Phase), (_, _) => new SkyPosition(0, 0), (t, _) => Wave(t, 12, 40),
                d => picked.Add(d), () => Today.AddHours(20));

        [Fact]
        public async Task Month_StartsOnTheFirstWeekday_WithAMoonForEachNight() {
            var vm = Calendar(new());
            await vm.ShowAsync(Today);
            Assert.Equal(new DateTime(2026, 12, 1).ToString("MMMM yyyy"), vm.Title);
            Assert.Equal(42, vm.Days.Count);
            Assert.Equal(new DateTime(2026, 11, 29), vm.Days[0].Date);
            Assert.Equal(31, vm.Days.Count(d => d.InMonth));
            Assert.Equal(Today, Assert.Single(vm.Days, d => d.IsToday).Date);
            Assert.Equal(Today, Assert.Single(vm.Days, d => d.IsSelected).Date);
            Assert.All(vm.Days, d => Assert.NotNull(d.Moon));
            Assert.Equal("New moon", vm.Days.Single(d => d.Date == new DateTime(2026, 12, 8)).Moon.PhaseName);   // the night's middle is the 9th, 00:00
            Assert.Equal("Full moon", vm.Days.Single(d => d.Date == new DateTime(2026, 12, 23)).Moon.PhaseName);
        }

        [Fact]
        public async Task Details_AreTheChosenDaysTimes() {
            var vm = Calendar(new());
            await vm.ShowAsync(Today);
            var d = vm.Details;
            Assert.Equal("Moon age: 21 d", d.Age);
            Assert.StartsWith("Moonset: 11:0", d.MoonFirst);     // earlier in the day than moonrise
            Assert.EndsWith("(270°)", d.MoonFirst);
            Assert.StartsWith("Moonrise: 22:5", d.MoonSecond);
            Assert.Equal("Sunrise: 05:55", d.Sunrise);
            Assert.Equal("Sunset: 18:04", d.Sunset);
            Assert.Equal("Start: 04:13", d.DawnStart);
            Assert.Equal("End: 19:46", d.DuskEnd);
        }

        [Fact]
        public async Task HoveringADay_DescribesIt_AndLeavingGoesBackToTheChosenOne() {
            var picked = new List<DateTime>();
            var vm = Calendar(picked);
            await vm.ShowAsync(Today);
            var chosen = vm.Details;
            string text = vm.DescribedText;
            var full = vm.Days.Single(d => d.Date == new DateTime(2026, 12, 23));
            var passed = vm.HoverAsync(vm.Days[3]);
            var done = vm.HoverAsync(full);
            Assert.StartsWith("Full moon", vm.Details.Phase);     // at once, the times later
            Assert.Null(vm.Details.Sunrise);
            await Task.WhenAll(passed, done);
            Assert.Equal($"{full.Date:ddd d MMM yyyy}", vm.DescribedText);
            Assert.StartsWith("Full moon", vm.Details.Phase);
            Assert.Equal("Sunrise: 05:55", vm.Details.Sunrise);
            await vm.HoverAsync(null);
            Assert.Same(chosen, vm.Details);
            Assert.Equal(text, vm.DescribedText);
            Assert.Equal(Today, vm.Days.Single(d => d.IsSelected).Date);
            Assert.Empty(picked);
        }

        [Fact]
        public async Task ADayClicked_IsPicked_AndMonthsAndYearsOnlyBrowse() {
            var picked = new List<DateTime>();
            var vm = Calendar(picked);
            await vm.ShowAsync(Today);
            Assert.Empty(picked);
            vm.NextCommand.Execute(null);
            Assert.Equal(new DateTime(2027, 1, 1).ToString("MMMM yyyy"), vm.Title);
            vm.NextYearCommand.Execute(null);
            vm.PreviousCommand.Execute(null);
            Assert.Equal(new DateTime(2027, 12, 1).ToString("MMMM yyyy"), vm.Title);
            Assert.Empty(picked);
            await vm.SelectAsync(new DateTime(2028, 1, 1));      // a day of the next month shown at the end of this one
            Assert.Equal(new DateTime(2028, 1, 1), Assert.Single(picked));
            Assert.Equal(new DateTime(2028, 1, 1).ToString("MMMM yyyy"), vm.Title);
        }

        [Fact]
        public async Task WithoutASite_DaysCanStillBePicked() {
            var picked = new List<DateTime>();
            var vm = Calendar(picked, () => null);
            await vm.SelectAsync(Today);
            Assert.Equal(42, vm.Days.Count);
            Assert.All(vm.Days, d => Assert.Null(d.Moon));
            Assert.Null(vm.Details);
            Assert.Single(picked);
        }

        [Theory]
        [InlineData(0, 45, true, 90)]
        [InlineData(0, 45, false, 270)]
        [InlineData(23.44, 31.5, true, 62.2)]
        [InlineData(-23.44, 31.5, false, 242.2)]
        public void Azimuth_OfRisingAndSetting(double dec, double lat, bool rising, double expected) =>
            Assert.Equal(expected, MoonCalendarViewModel.Azimuth(dec, lat, 0, rising), 1);

        [Fact]
        public void TargetAltitudes_GoToTheDayPicked() {
            var vm = new AltitudeSkyViewModel(() => null, null, null, (_, _) => new SkyPosition(0, 0), (_, _) => -30, () => Today.AddHours(20));
            var raised = new List<string>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            vm.Calendar.SelectAsync(new DateTime(2027, 2, 3));
            Assert.Equal(new DateTime(2027, 2, 3), vm.Evening);
            Assert.Contains(nameof(vm.EveningText), raised);
            Assert.StartsWith("2027-02-03", vm.EveningText);
        }
    }
}
