using NINA.Core.Enum;
using NINA.Core.Model;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using NINA.WPF.Base.Interfaces.Mediator;
using Nina.Plugin.TargetStatus.Session;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    /// <summary>What the recorder sees between frames, when NINA's list of running items is empty.</summary>
    [Collection("PlanMonitor")]
    public class RecorderTests {

        // Named as NINA's and Target Scheduler's own types, which are recognised by name.
        private sealed class AutofocusAfterFilterChange : SequenceTrigger {
            public AutofocusAfterFilterChange() { Name = "AF After Filter Change"; }
            public override Task Execute(ISequenceContainer context, IProgress<ApplicationStatus> progress, CancellationToken token) => Task.CompletedTask;
            public override bool ShouldTrigger(ISequenceItem previousItem, ISequenceItem nextItem) => false;
            public override object Clone() => new AutofocusAfterFilterChange();
        }

        private sealed class PlanTakeExposure : SequenceItem {
            public override Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) => Task.CompletedTask;
            public override object Clone() => new PlanTakeExposure();
        }

        private sealed class TargetSchedulerContainer : SequentialContainer, IDeepSkyObjectContainer {
            public NINA.Astrometry.InputTarget Target { get; set; }
            public NINA.Astrometry.NighttimeData NighttimeData => null;
        }

        [Fact]
        public void BetweenFrames_SavingPlanningAndTriggerWork_AreToldApart() {
            var folder = Path.Combine(Path.GetTempPath(), "TargetStatusTests", Guid.NewGuid().ToString("N"));
            Exception failure = null;
            var thread = new Thread(() => {
                try {
                    var scheduler = new TargetSchedulerContainer { Status = SequenceEntityStatus.RUNNING };
                    var autofocus = new AutofocusAfterFilterChange();
                    var block = new SequentialContainer { Name = "Imaging", Status = SequenceEntityStatus.RUNNING };
                    block.Add(autofocus);
                    block.Add(scheduler);
                    var root = new SequentialContainer { Status = SequenceEntityStatus.RUNNING };
                    root.Add(block);

                    var running = new List<ISequenceItem>();
                    var sequencer = ForecastTests.Fake.Of<ISequenceMediator>((name, _) => name switch {
                        "IsAdvancedSequenceRunning" => true,
                        "GetAdvancedSequencerCurrentRunningItems" => running.ToList(),
                        "GetAllTargetsInAdvancedSequence" => new List<IDeepSkyObjectContainer> { scheduler },
                        _ => null,
                    });
                    Delegate saved = null;
                    var images = ForecastTests.Fake.Of<IImageSaveMediator>((name, args) => {
                        if (name == "add_ImageSaved") { saved = (Delegate)args[0]; }
                        return null;
                    });

                    using var recorder = new SessionRecorder(null, sequencer, null, images, null, null, new SessionStore(folder));
                    (ActivityKind, string) Now() { recorder.Sample(); var a = recorder.Log.Activities[^1]; return (a.Kind, a.Label); }

                    Assert.Equal((ActivityKind.Other, ActivityClassifier.Planning), Now());

                    var exposure = new PlanTakeExposure { Status = SequenceEntityStatus.RUNNING };
                    exposure.AttachNewParent(scheduler);
                    running.Add(exposure);
                    Assert.Equal(ActivityKind.Exposing, Now().Item1);

                    // The frame is done but not saved: Target Scheduler waits.
                    running.Clear();
                    Assert.Equal((ActivityKind.Saving, ActivityClassifier.SavingFrame), Now());

                    // Saved: it plans the next one.
                    saved.DynamicInvoke(null, new ImageSavedEventArgs());
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Assert.Equal((ActivityKind.Other, ActivityClassifier.Planning), Now());

                    // Only a trigger runs: NINA lists nothing.
                    autofocus.Status = SequenceEntityStatus.RUNNING;
                    Assert.Equal((ActivityKind.Focusing, "Autofocus (AF After Filter Change)"), Now());
                } catch (Exception ex) {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (Directory.Exists(folder)) { Directory.Delete(folder, true); }
            if (failure != null) { throw new Exception("recorder test failed", failure); }
        }
    }
}
