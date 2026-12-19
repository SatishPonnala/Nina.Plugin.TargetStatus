using NINA.Plugin.Interfaces;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.Messaging;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class MessageAndRowTests {

        private sealed class FakeMessage : IMessage {
            public Guid SenderId { get; set; } = TsMessageListener.TargetSchedulerSenderId;
            public string Sender { get; set; } = "Target Scheduler";
            public DateTimeOffset SentAt { get; set; } = DateTimeOffset.Now;
            public Guid MessageId { get; set; } = Guid.NewGuid();
            public DateTimeOffset? Expiration { get; set; }
            public Guid? CorrelationId { get; set; }
            public int Version { get; set; } = 2;
            public IDictionary<string, object> CustomHeaders { get; set; } = new Dictionary<string, object>();
            public string Topic { get; set; }
            public object Content { get; set; }
        }

        [Fact]
        public void TargetStart_ParsesProjectTargetFilterExposure() {
            var msg = new FakeMessage {
                Topic = TsMessageListener.TopicTargetStart,
                Content = "M 31",
                Expiration = new DateTimeOffset(2026, 12, 9, 5, 0, 0, TimeSpan.Zero),
                CustomHeaders = new Dictionary<string, object> {
                    ["ProjectName"] = "M31", ["TargetName"] = "M 31",
                    ["ExposureFilterName"] = "Ha", ["ExposureLength"] = 300.0,
                },
            };
            var e = TsMessageListener.Parse(msg);
            Assert.Equal(TsEventKind.TargetStart, e.Kind);
            Assert.Equal("M31", e.Target.ProjectName);
            Assert.Equal("M 31", e.Target.TargetName);
            Assert.Equal("Ha", e.Target.FilterName);
            Assert.Equal(300.0, e.Target.ExposureSeconds);
            Assert.NotNull(e.TargetEndTime);
        }

        [Fact]
        public void NewTargetStart_TreatedAsTargetStart() {
            var msg = new FakeMessage { Topic = TsMessageListener.TopicNewTargetStart, Content = "X" };
            Assert.Equal(TsEventKind.TargetStart, TsMessageListener.Parse(msg).Kind);
        }

        [Fact]
        public void MissingHeaders_FallBackToContent_NoThrow() {
            var msg = new FakeMessage { Topic = TsMessageListener.TopicTargetStart, Content = "NGC 7000", CustomHeaders = null };
            var e = TsMessageListener.Parse(msg);
            Assert.Equal("NGC 7000", e.Target.TargetName);
            Assert.Null(e.Target.ProjectName);
            Assert.Null(e.Target.ExposureSeconds);
        }

        [Fact]
        public void UnknownTopic_Ignored() {
            Assert.Null(TsMessageListener.Parse(new FakeMessage { Topic = "Something-Else" }));
        }

        [Fact]
        public void WaitStart_ParsesNextTargetAndTime() {
            var until = new DateTime(2026, 12, 9, 21, 30, 0);
            var msg = new FakeMessage {
                Topic = TsMessageListener.TopicWaitStart, Content = until,
                CustomHeaders = new Dictionary<string, object> { ["ProjectName"] = "P", ["TargetName"] = "T" },
            };
            var e = TsMessageListener.Parse(msg);
            Assert.Equal(TsEventKind.WaitStart, e.Kind);
            Assert.Equal(until, e.WaitUntil);
            Assert.Equal("T", e.Target.TargetName);
        }

        [Fact]
        public void BuildRows_HighlightsActiveFilter_AndAddsTotal() {
            var plans = new List<ExposurePlanRow> {
                new(1, "L", 60, 10, 5, 5),
                new(2, "Ha", 300, 10, 2, 2),
                new(3, "Ha", 600, 10, 0, 0),
            };
            var progress = new TargetProgress("P", "T", false, new CompletionSettings(100, 0), plans);
            var rows = TargetStatusVM.BuildRows(progress,
                new CurrentTarget("P", "T", "ha", 600, TargetSource.TargetStartMessage));

            Assert.Equal(4, rows.Count);
            Assert.Equal(new[] { false, false, true, false }, rows.Select(r => r.IsActive));
            var total = rows.Last();
            Assert.True(total.IsTotal);
            Assert.Equal(30, total.Desired);
            Assert.Equal(7, total.Acquired);
            Assert.Equal((50 + 20 + 0) / 3.0, total.Percent, 6);
        }

        [Fact]
        public void BuildRows_Remaining_PerPlanAndTotal() {
            var plans = new List<ExposurePlanRow> {
                new(1, "S", 300, 100, 102, 100),  // done
                new(2, "H", 300, 100, 61, 40),    // grading: 100 - 40 accepted
            };
            var progress = new TargetProgress("P", "T", true, new CompletionSettings(), plans);
            var rows = TargetStatusVM.BuildRows(progress, null);

            Assert.Equal(new[] { 0, 60, 60 }, rows.Select(r => r.Remaining));
        }

        [Fact]
        public void Settings_DefaultsAndChangeNotification() {
            var settings = Nina.Plugin.TargetStatus.TargetStatusSettings.InMemory();
            Assert.True(settings.ShowExposure);
            // Everything is on by default.
            Assert.All(typeof(Nina.Plugin.TargetStatus.TargetStatusSettings).GetProperties().Where(p => p.PropertyType == typeof(bool)),
                       p => Assert.True((bool)p.GetValue(settings), p.Name));

            var changed = new List<string>();
            settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            settings.ShowExposure = false;
            settings.ShowRemaining = false;

            Assert.False(settings.ShowExposure);
            Assert.False(settings.ShowRemaining);
            Assert.Equal(new[] { "ShowExposure", "ShowRemaining" }, changed);
        }

        [Fact]
        public void FindActivePlan_NoFilter_NoHighlight() {
            var plans = new List<ExposurePlanRow> { new(1, "L", 60, 10, 5, 5) };
            Assert.Null(TargetStatusVM.FindActivePlan(plans, null, null));
        }
    }
}
