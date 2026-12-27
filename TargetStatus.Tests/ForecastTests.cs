using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces.Mediator;
using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    /// <summary>Target Scheduler's plan of the night: reading its preview, and when it is fetched.</summary>
    [Collection("PlanMonitor")] // shares PlanMonitor.Instance
    public class ForecastTests {

        [Fact]
        public void Forecast_ParsesTsPreview_AndProjects() {
            // Shape from Target Scheduler's API docs (GET /ts/v0/profiles/{id}/preview).
            const string json = @"[
              { ""Id"": null, ""Name"": null, ""WaitPeriod"": true, ""StartTime"": ""2026-12-11T21:00:00"", ""EndTime"": ""2026-12-11T22:00:00"", ""ExposurePlan"": [] },
              { ""Id"": ""a"", ""Name"": ""M 31"", ""WaitPeriod"": false, ""StartTime"": ""2026-12-11T22:00:00"", ""EndTime"": ""2026-12-11T23:40:00"",
                ""ExposurePlan"": [ { ""FilterName"": ""Ha"", ""Exposure"": 300, ""Count"": 20 }, { ""FilterName"": ""OIII"", ""Exposure"": 300.0, ""Count"": 10 } ],
                ""NewFieldTsMightAdd"": 1 },
              { ""Id"": ""b"", ""Name"": ""NGC 7380"", ""WaitPeriod"": false, ""StartTime"": ""2026-12-11T23:40:00"", ""EndTime"": ""2026-12-12T02:15:00"",
                ""ExposurePlan"": [ { ""FilterName"": ""R"", ""Exposure"": 60, ""Count"": 30 } ] }
            ]";
            var entries = TsForecast.ParsePreview(json);
            Assert.Equal(new[] { "Wait", "M 31", "NGC 7380" }, entries.Select(e => e.Name));
            Assert.True(entries[0].IsWait);
            Assert.Equal("a", entries[1].TargetId);
            Assert.Equal("Ha 20×300s · OIII 10×300s", entries[1].Exposures);
            Assert.Equal(new DateTime(2026, 12, 12, 2, 15, 0), entries[2].End);

            // Projects API: GET /profiles/{id}/projects, then /projects/{id}/targets for the active ones.
            const string projects = @"[ { ""Id"": ""P1"", ""Name"": ""Andromeda"", ""State"": ""Active"" },
                                         { ""Id"": ""P2"", ""Name"": ""Wizard"", ""State"": ""Active"" },
                                         { ""Id"": ""P3"", ""Name"": ""Old"", ""State"": ""Closed"" } ]";
            var asked = new List<string>();
            var map = TsForecast.ParseTargetProjects(projects, id => {
                asked.Add(id);
                return id == "P1" ? @"[ { ""Id"": ""A"", ""Name"": ""M 31"" } ]" : @"[ { ""Id"": ""b"", ""Name"": ""NGC 7380"" } ]";
            });
            Assert.Equal(new[] { "P1", "P2" }, asked);
            entries = entries.Select(e => e.TargetId != null && map.TryGetValue(e.TargetId, out var p) ? e.WithProject(p) : e).ToList();
            Assert.Equal("Andromeda", entries[1].Project); // ids compare case-insensitively
        }

        [Fact]
        public void PreviewUrl_PassesNowAsStartTime() {
            var url = TsPreviewClient.PreviewUrl(8188, "ca1c068d-86ad-4972-a4b3-6a14477a1d95", new DateTime(2026, 12, 12, 0, 29, 5));
            Assert.Equal("http://localhost:8188/ts/v0/profiles/ca1c068d-86ad-4972-a4b3-6a14477a1d95/preview?startTime=2026-12-12T00%3A29%3A05", url);
        }

        [Fact]
        public void Forecast_Merge_DropsAPreviewOfTheWrongNight() {
            // A preview that started tomorrow afternoon (TS's default without startTime) is replaced, not kept.
            var now = new DateTime(2026, 12, 12, 0, 30, 0);
            var wrong = TsForecast.Empty(null).Merge(new[] { new ForecastEntry("M 31", false, now.AddHours(16), now.AddHours(17), null) }, now);
            var right = wrong.Merge(new[] { new ForecastEntry("M 45", false, now, now.AddHours(2), null) }, now.AddMinutes(1));
            Assert.Equal(new[] { "M 45" }, right.Entries.Select(e => e.Name));
        }

        [Fact]
        public void Forecast_Merge_KeepsEarlierPartOfTheNight() {
            var t = new DateTime(2026, 12, 11, 21, 0, 0);
            var first = TsForecast.Empty(null).Merge(new[] {
                new ForecastEntry("A", false, t, t.AddHours(1), null),
                new ForecastEntry("B", false, t.AddHours(1), t.AddHours(3), null),
            }, t);
            // Later preview (TS re-planned at 22:10): starts now, so A (done) is kept and B is replaced.
            var second = first.Merge(new[] {
                new ForecastEntry("B", false, t.AddMinutes(70), t.AddHours(2.5), null),
                new ForecastEntry("C", false, t.AddHours(2.5), t.AddHours(4), null),
            }, t.AddMinutes(70));
            Assert.Equal(new[] { "A", "B", "C" }, second.Entries.Select(e => e.Name));
            Assert.Null(second.Message);
        }

        #region When it is fetched

        /// <summary>Stands in for a NINA interface: answers what it is told to, and nothing else.</summary>
        public class Fake : DispatchProxy {
            public Func<string, object[], object> Answer;
            public static T Of<T>(Func<string, object[], object> answer) where T : class {
                var proxy = Create<T, Fake>();
                ((Fake)(object)proxy).Answer = answer;
                return proxy;
            }
            protected override object Invoke(MethodInfo method, object[] args) {
                var answer = Answer(method.Name, args);
                return answer ?? (method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null);
            }
        }

        /// <summary>Named as Target Scheduler's container, which the monitor looks for.</summary>
        private sealed class TargetSchedulerContainer : SequentialContainer, IDeepSkyObjectContainer {
            public NINA.Astrometry.InputTarget Target { get; set; }
            public NINA.Astrometry.NighttimeData NighttimeData => null;
        }

        /// <summary>A sequencer that isn't ready until told, as in NINA's startup.</summary>
        private sealed class Sequencer {
            public bool Ready;
            public Func<object, EventArgs, Task> Starting;
            public List<IDeepSkyObjectContainer> Targets = new();
            public ISequenceMediator Mediator => Fake.Of<ISequenceMediator>((name, args) => {
                if (!Ready) { throw new InvalidOperationException("not registered"); }
                switch (name) {
                    case "add_SequenceStarting": Starting += (Func<object, EventArgs, Task>)args[0]; return null;
                    case "remove_SequenceStarting": Starting -= (Func<object, EventArgs, Task>)args[0]; return null;
                    case "GetAllTargetsInAdvancedSequence": return Targets;
                    default: return null;
                }
            });
        }

        private static void Pump(Func<bool> until) {
            var give = DateTime.Now.AddSeconds(5);
            while (!until() && DateTime.Now < give) {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Thread.Sleep(5);
            }
            Assert.True(until());
        }

        private static void OnSta(Action test) {
            Exception failure = null;
            var thread = new Thread(() => { try { test(); } catch (Exception ex) { failure = ex; } });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) { throw new Exception("plan monitor test failed", failure); }
        }

        private static PlanMonitor Monitor(Sequencer sequencer, Func<string, Task<List<ForecastEntry>>> fetch) =>
            new(Fake.Of<IProfileService>((_, _) => null), sequencer.Mediator, Fake.Of<IMessageBroker>((_, _) => null), fetch);

        private static List<ForecastEntry> OneVisit() => new() { new ForecastEntry("M 31", false, DateTime.Now, DateTime.Now.AddHours(1), null) };

        [Fact]
        public void Plan_IsFetchedAtSequenceStart_WhenTheSequencerIsReadyLate() => OnSta(() => {
            var sequencer = new Sequencer();
            int fetches = 0;
            using var monitor = Monitor(sequencer, _ => { fetches++; return Task.FromResult(OneVisit()); });
            monitor.Poll(); // nothing to hook yet
            Assert.Null(sequencer.Starting);

            sequencer.Ready = true;
            monitor.Poll();
            monitor.Poll();
            Assert.Single(sequencer.Starting.GetInvocationList());
            Assert.Equal(0, fetches); // no Target Scheduler container loaded

            sequencer.Starting(null, EventArgs.Empty);
            Pump(() => monitor.Forecast.Entries.Count == 1);
            Assert.Null(monitor.Forecast.Message);
            Assert.Equal(1, fetches);
        });

        [Fact]
        public void Plan_IsFetchedOnce_WhenASchedulerContainerIsLoaded() => OnSta(() => {
            var sequencer = new Sequencer { Ready = true };
            sequencer.Targets.Add(new TargetSchedulerContainer());
            int fetches = 0;
            using var monitor = Monitor(sequencer, _ => { fetches++; return Task.FromResult(OneVisit()); });
            monitor.Poll();
            Pump(() => monitor.Forecast.Entries.Count == 1);
            monitor.Poll();
            Assert.Equal(1, fetches);
        });

        [Fact]
        public void Plan_Failure_IsExplained_AndDoesNotHoldUpTheNextFetch() => OnSta(() => {
            var sequencer = new Sequencer { Ready = true };
            bool apiOn = false;
            using var monitor = Monitor(sequencer, _ => apiOn ? Task.FromResult(OneVisit()) : throw new NightPlanException("turn on the API"));
            monitor.Poll();
            sequencer.Starting(null, EventArgs.Empty);
            Pump(() => monitor.Forecast.Message == "turn on the API");

            apiOn = true;
            sequencer.Starting(null, EventArgs.Empty); // well within the 5 minutes between automatic fetches
            Pump(() => monitor.Forecast.Entries.Count == 1);
            Assert.Null(monitor.Forecast.Message);
        });

        #endregion
    }
}
