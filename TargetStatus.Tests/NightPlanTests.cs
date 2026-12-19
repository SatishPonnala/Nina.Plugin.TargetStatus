using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using NightPlan = Nina.Plugin.TargetStatus.NightPlanning.NightPlan;

namespace Nina.Plugin.TargetStatus.Tests {

    public class NightPlanTests {
        private static readonly DateTime Day = new(2026, 12, 13);
        private static readonly ObserverSite Site = new(30, -100, 0);
        /// <summary>Hours after midnight of 13 Dec: 18 = 18:00, 30 = 06:00 the next morning.</summary>
        private static DateTime H(double hours) => Day.AddHours(hours);
        private static readonly DarkPeriod Dark = new(H(18), H(30));

        private static PlanBlock Block(double from, double to, string name = "M 31", bool wait = false) =>
            new() { TargetName = name, Start = H(from), End = H(to), IsWait = wait };

        private static List<GapBlock> Gaps(double start, params PlanBlock[] blocks) => NightPlanBuilder.FindGaps(blocks, Dark, H(start));
        private static (DateTime, DateTime)[] Spans(IEnumerable<GapBlock> gaps) => gaps.Select(g => (g.Start, g.End)).ToArray();

        internal static string Fixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ts-preview.json"));

        #region Gaps

        [Fact]
        public void Gaps_DuskToFirst_Between_LastToDawn() {
            var gaps = Gaps(17, Block(17, 19, wait: true), Block(19, 21), Block(21, 22, wait: true), Block(22, 28, "M 42"));
            Assert.Equal(new[] { (H(18), H(19)), (H(21), H(22)), (H(28), H(30)) }, Spans(gaps));
            Assert.Contains("first target is M 31 at 19:00", gaps[0].Reason);
            Assert.Contains("Waiting for M 42 at 22:00", gaps[1].Reason);
            Assert.Contains("before dawn", gaps[2].Reason);
        }

        [Fact]
        public void Gaps_BackToBack_FullNight_None() => Assert.Empty(Gaps(18, Block(18, 22), Block(22, 30, "M 42")));

        [Fact]
        public void Gaps_OverlappingAndContainedBlocks_CountOnce() =>
            Assert.Equal(new[] { (H(25), H(30)) }, Spans(Gaps(18, Block(18, 24), Block(19, 20, "M 42"), Block(23, 25, "M 45"))));

        [Fact]
        public void Gaps_NoPlan_WholeNight() => Assert.Equal(new[] { (H(18), H(30)) }, Spans(Gaps(17)));

        [Fact]
        public void Gaps_BlocksOutsideDarkness_AreIgnored() =>
            Assert.Equal(new[] { (H(18), H(30)) }, Spans(Gaps(12, Block(16, 17), Block(31, 32))));

        [Fact]
        public void Gaps_PlanCrossingDuskAndDawn_None() => Assert.Empty(Gaps(17, Block(17.5, 30.5)));

        [Fact]
        public void Gaps_StartAfterDusk_NothingBeforeTheStart() =>
            Assert.Equal(new[] { (H(22), H(23)) }, Spans(Gaps(22, Block(23, 30))));

        [Fact]
        public void Gaps_WithoutDarknessOrStartAfterDawn_None() {
            Assert.Empty(NightPlanBuilder.FindGaps(new[] { Block(19, 20) }, null, H(18)));
            Assert.Empty(Gaps(31));
        }

        #endregion

        #region Building from TS's preview

        private static NightPlan BuildFixture() => NightPlanBuilder.Build(H(17), "Home",
            new NightPlanSourceResult(TsForecast.ParsePreview(Fixture()), "test", "5.11.0.0"), new NightTwilight(null, null, Dark), TwilightKind.Astronomical);

        [Fact]
        public void Fixture_MapsToBlocks_WithFilterTiming() {
            var plan = BuildFixture();
            Assert.Equal(new[] { true, false, false, true, false }, plan.Blocks.Select(b => b.IsWait));
            var m31 = plan.Blocks[1];
            Assert.Equal("M 31", m31.TargetName);
            Assert.Equal(new[] { "L", "Ha" }, m31.Filters.Select(f => f.FilterName));
            Assert.Equal(60, m31.Filters[0].Count);
            Assert.Equal(300, m31.Filters[1].ExposureSeconds);
            Assert.Equal((H(20), H(21)), (m31.Filters[1].Start.Value, m31.Filters[1].End.Value));
        }

        [Fact]
        public void Fixture_ExposuresNotFillingTheBlock_HaveNoTiming() => Assert.Null(BuildFixture().Blocks[4].Filters[0].Start);

        [Fact]
        public void Fixture_Totals() {
            var plan = BuildFixture();
            Assert.Equal(new[] { (H(18), H(19)), (H(22), H(23.5)), (H(28), H(30)) }, Spans(plan.Gaps));
            Assert.Equal(TimeSpan.FromHours(12), plan.DarkTime);
            Assert.Equal(TimeSpan.FromHours(7.5), plan.ImagingTime);
            Assert.Equal(TimeSpan.FromHours(4.5), plan.GapTime);
            Assert.Equal(37.5, plan.GapPercent, 3);
        }

        [Fact]
        public void ChartRange_IsDuskToDawnPlusMargin_WidenedToThePlan() {
            NightPlan Plan(DarkPeriod dark, params PlanBlock[] b) => new() { RequestedStart = H(17), Dusk = dark?.Dusk, Dawn = dark?.Dawn, Blocks = b.ToList() };
            Assert.Equal((H(17.5), H(30.5)), NightPlanBuilder.ChartRange(Plan(Dark, Block(12, 19, wait: true), Block(19, 20))));
            Assert.Equal((H(16), H(31)), NightPlanBuilder.ChartRange(Plan(Dark, Block(16, 31))));
            Assert.Equal((H(18.5), H(20.5)), NightPlanBuilder.ChartRange(Plan(null, Block(19, 20))));
            Assert.Equal((H(17), H(29)), NightPlanBuilder.ChartRange(Plan(null)));
        }

        #endregion

        #region Twilight

        /// <summary>Same dusk and dawn every day, at the given hours of the day.</summary>
        private static TwilightCalculator Sky(double duskHour, double dawnHour) => new((kind, from, _) => {
            double shift = kind == TwilightKind.Civil ? -1 : kind == TwilightKind.Nautical ? -0.5 : 0;
            DateTime Next(double h) { var t = from.Date.AddHours(h); return t < from ? t.AddDays(1) : t; }
            return (Next(duskHour + shift), Next(dawnHour - shift));
        });

        [Theory]
        [InlineData(12)]  // daytime: the coming night
        [InlineData(20)]  // during the night
        [InlineData(29)]  // after midnight, before dawn: still the same night
        public void Night_IsTheCurrentOrNextOne(double at) {
            var night = Sky(18, 6).NightOf(H(at), Site, TwilightKind.Astronomical);
            Assert.Equal(Dark, night.Astronomical);
            Assert.Equal(new DarkPeriod(H(17), H(31)), night.Civil);
        }

        [Fact]
        public void Night_BetweenAstronomicalAndCivilDawn_AllKindsDescribeTheChosenNight() {
            var night = Sky(18, 6).NightOf(H(30.5), Site, TwilightKind.Astronomical);
            Assert.Equal(new DarkPeriod(H(42), H(54)), night.Astronomical);
            Assert.Equal(new DarkPeriod(H(41), H(55)), night.Civil);
        }

        /// <summary>A PC clock far from the site's time zone: the night runs 05:30 to 18:00 local.</summary>
        [Fact]
        public void Night_AcrossLocalNoon_IsPairedCorrectly() =>
            Assert.Equal(new DarkPeriod(H(5.5), H(18)), Sky(5.5, 18).NightOf(H(13), Site, TwilightKind.Astronomical).Astronomical);

        [Fact]
        public void Night_NeverDark_IsNull() =>
            Assert.Null(new TwilightCalculator((_, _, _) => (null, null)).NightOf(H(20), Site, TwilightKind.Astronomical).Astronomical);

        #endregion

        #region REST source

        private sealed class FakeTs : HttpMessageHandler {
            public string Version = "\"5.11.0.0\"";
            public Exception Fail;
            public List<string> Requests { get; } = new();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
                if (Fail != null) { throw Fail; }
                string url = request.RequestUri.PathAndQuery;
                Requests.Add(url);
                string body = url.EndsWith("/version") ? Version
                    : url.Contains("/preview") ? Fixture()
                    : url.EndsWith("/projects") ? "[{\"Id\":\"p1\",\"Name\":\"Autumn\",\"State\":\"Active\"}]"
                    : "[{\"Id\":\"t-m31\",\"Name\":\"M 31\"}]";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
            }
        }

        private static async Task WithDatabase(int enabled, Func<string, Task> test) {
            string path = Path.Combine(Path.GetTempPath(), $"ts-{Guid.NewGuid():N}.sqlite");
            try {
                using (var conn = new SQLiteConnection($"Data Source={path};Pooling=False")) {
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = $"CREATE TABLE profilepreference (profileId TEXT, enableAPI INTEGER, apiPort INTEGER); INSERT INTO profilepreference VALUES ('active', {enabled}, 8188);";
                    cmd.ExecuteNonQuery();
                }
                await test(path);
            } finally { File.Delete(path); }
        }

        [Fact]
        public Task Rest_AsksForTheChosenDateAndProfile_AndAddsProjects() => WithDatabase(1, async path => {
            var ts = new FakeTs();
            var result = await new TsRestPlanSource(path, ts).GetPlanAsync("active", "other", new DateTime(2027, 5, 1, 21, 30, 0), CancellationToken.None);
            Assert.Contains("/ts/v0/profiles/other/preview?startTime=2027-05-01T21%3A30%3A00", ts.Requests);
            Assert.Equal("5.11.0.0", result.TsVersion);
            Assert.Equal("Autumn", result.Entries[1].Project);
            Assert.Null(result.Entries[2].Project);
        });

        [Fact]
        public Task Rest_OldVersion_IsRefusedBeforeAnyPreview() => WithDatabase(1, async path => {
            var ts = new FakeTs { Version = "\"5.10.3.0\"" };
            var ex = await Assert.ThrowsAsync<NightPlanException>(() => new TsRestPlanSource(path, ts).GetPlanAsync("active", "active", H(18), CancellationToken.None));
            Assert.Contains("5.10.3.0", ex.Message);
            Assert.DoesNotContain(ts.Requests, r => r.Contains("preview"));
        });

        [Fact]
        public Task Rest_ApiOff_And_Unreachable_And_NotInstalled_AreExplained() => WithDatabase(0, async off => {
            async Task<string> Message(string db, FakeTs ts) => (await Assert.ThrowsAsync<NightPlanException>(
                () => new TsRestPlanSource(db, ts).GetPlanAsync("active", "active", H(18), CancellationToken.None))).Message;
            Assert.Contains("API is off", await Message(off, new FakeTs()));
            Assert.Contains("isn't installed", await Message(off + ".missing", new FakeTs()));
            await WithDatabase(1, async on => Assert.Contains("isn't answering on port 8188", await Message(on, new FakeTs { Fail = new HttpRequestException("refused") })));
        });

        [Theory]
        [InlineData("5.9.5.0", false)]
        [InlineData("5.9.6.0", true)]
        [InlineData("5.10.3.0", false)]
        [InlineData("5.10.4.0", true)]
        [InlineData("5.11.0.0", true)]
        [InlineData("", false)]
        public void PreviewIsReadOnly_ByVersion(string version, bool expected) => Assert.Equal(expected, TsRestPlanSource.PreviewIsReadOnly(version));

        [Fact]
        public void ProfileSite_ReadsNinaProfileXml() {
            string path = Path.GetTempFileName();
            try {
                File.WriteAllText(path, "<Profile xmlns=\"http://schemas.datacontract.org/2004/07/NINA.Profile\"><AstrometrySettings>" +
                    "<Elevation>120</Elevation><Latitude>31.5</Latitude><Longitude>-99.25</Longitude></AstrometrySettings></Profile>");
                Assert.Equal(new ObserverSite(31.5, -99.25, 120), ProfileSite.FromFile(path));
            } finally { File.Delete(path); }
        }

        #endregion
    }
}
