using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.Dockables;

namespace Nina.Plugin.TargetStatus.Preview {

    /// <summary>
    /// Stand-in for TargetStatusVM: exposes the same bindable properties the panel template uses,
    /// but its data comes from sample targets and buttons instead of NINA / Target Scheduler.
    /// Rows are built with the plugin's own TargetStatusVM.BuildRows, so % and provisional logic are real.
    /// </summary>
    public sealed class PreviewVM : INotifyPropertyChanged {

        public sealed record Sample(string Name, string Project, string Target, bool Grading, ExposurePlanRow[] Plans) {
            public override string ToString() => Name;
        }

        public static readonly IReadOnlyList<Sample> Samples = new[] {
            new Sample("Wizard nebula (SHO + RGB)", "NGC 7380 Wizard nebula", "NGC 7380 Wizard nebula", true, new[] {
                new ExposurePlanRow(1, "S", 300, 100, 102, 100),
                new ExposurePlanRow(2, "H", 300, 100, 61, 0),
                new ExposurePlanRow(3, "O", 600, 100, 100, 100),
                new ExposurePlanRow(4, "R", 30, 30, 30, 30),
                new ExposurePlanRow(5, "G", 30, 30, 32, 30),
                new ExposurePlanRow(6, "B", 30, 30, 31, 30),
            }),
            new Sample("Baby Eagle (LRGB + Ha)", "LBN777", "Baby Eagle Nebula", true, new[] {
                new ExposurePlanRow(1, "L", 120, 60, 60, 60),
                new ExposurePlanRow(2, "R", 120, 30, 22, 22),
                new ExposurePlanRow(3, "G", 120, 30, 22, 22),
                new ExposurePlanRow(4, "B", 120, 30, 20, 20),
                new ExposurePlanRow(5, "Ha", 300, 40, 13, 13),
            }),
            new Sample("Many filters (scroll test)", "Long project name to test trimming of the title", "M31 Andromeda Galaxy mosaic panel 3", false, new[] {
                new ExposurePlanRow(1, "L", 60, 200, 150, 150),
                new ExposurePlanRow(2, "R", 60, 60, 60, 60),
                new ExposurePlanRow(3, "G", 60, 60, 41, 41),
                new ExposurePlanRow(4, "B", 60, 60, 0, 0),
                new ExposurePlanRow(5, "Ha", 300, 50, 12, 12),
                new ExposurePlanRow(6, "Ha", 600, 20, 3, 3),
                new ExposurePlanRow(7, "OIII", 300, 50, 70, 70),
                new ExposurePlanRow(8, "SII", 300, 50, 25, 25),
            }),
            new Sample("Just started", "Test", "IC 1396 Elephant's Trunk", true, new[] {
                new ExposurePlanRow(1, "H", 300, 120, 0, 0),
                new ExposurePlanRow(2, "O", 300, 120, 0, 0),
            }),
        };

        private Sample sample;
        private List<ExposurePlanRow> plans = new();
        private bool grading;
        private int activeIndex;
        private string kind = "Idle";
        private string suffix = "Waiting for Target Scheduler";
        private readonly CompletionSettings settings = new();

        public PreviewVM() {
            LoadSample(Samples[0]);
            SetImaging();
        }

        #region Bindable state (same names as TargetStatusVM)

        public ObservableCollection<FilterRowVM> Rows { get; } = new();

        public TargetStatusSettings Settings { get; } = TargetStatusSettings.InMemory();

        /// <summary>Same as DockableVM.SettingsVisible: toggled by the gear in the panel title bar.</summary>
        private bool settingsVisible;
        public bool SettingsVisible { get => settingsVisible; set => Set(ref settingsVisible, value); }

        private string targetTitle = "No target";
        public string TargetTitle { get => targetTitle; private set => Set(ref targetTitle, value); }

        private string statusLabel = "Idle";
        public string StatusLabel { get => statusLabel; private set => Set(ref statusLabel, value); }

        private string statusKind = "Idle";
        public string StatusKind { get => statusKind; private set => Set(ref statusKind, value); }

        private string statusDetail;
        public string StatusDetail { get => statusDetail; private set => Set(ref statusDetail, value); }

        private string errorText;
        public string ErrorText {
            get => errorText;
            private set { Set(ref errorText, value); OnChanged(nameof(HasError)); }
        }
        public bool HasError => !string.IsNullOrEmpty(errorText);

        private bool hasProvisional;
        public bool HasProvisional { get => hasProvisional; private set => Set(ref hasProvisional, value); }

        private string gradingText;
        public string GradingText { get => gradingText; private set => Set(ref gradingText, value); }

        private string lastUpdated;
        public string LastUpdated { get => lastUpdated; private set => Set(ref lastUpdated, value); }

        #endregion

        #region Actions (called from the preview controls)

        public void LoadSample(Sample s) {
            sample = s;
            plans = s.Plans.ToList();
            grading = s.Grading;
            activeIndex = Math.Max(0, plans.FindIndex(p => Percent(p) < 100));
            ErrorText = null;
            Rebuild("target start");
        }

        public void SetImaging() => SetStatus("Imaging", "Imaging", $"ends {DateTime.Now.AddHours(2.5):HH:mm}");
        public void SetWaiting() => SetStatus("Waiting", "Waiting", $"until {DateTime.Now.AddMinutes(40):HH:mm} · next target shown");
        public void SetComplete() => SetStatus("Complete", "Complete", "target complete");
        public void SetStopped() => SetStatus("Stopped", "Stopped", "Target Scheduler stopped");
        public void SetIdle() => SetStatus("Idle", "Idle", "Waiting for Target Scheduler");
        /// <summary>What the plugin does on NINA's SequenceFinished event.</summary>
        public void SequenceFinished() => SetStatus("Idle", "Finished", $"sequence ended {DateTime.Now:HH:mm}");

        /// <summary>One more frame for the active filter (as if NINA saved an image).</summary>
        public void ImageSaved() {
            var p = plans[activeIndex];
            int accepted = grading ? p.Accepted : p.Accepted + 1;
            plans[activeIndex] = p with { Acquired = p.Acquired + 1, Accepted = accepted };
            Rebuild("image save");
        }

        /// <summary>Simulates Target Scheduler's delayed grading accepting the active filter's frames.</summary>
        public void GradeActive() {
            var p = plans[activeIndex];
            plans[activeIndex] = p with { Accepted = Math.Min(p.Acquired, (int)Math.Round(p.Acquired * 0.9)) };
            Rebuild("periodic check");
        }

        public void NextFilter() {
            activeIndex = (activeIndex + 1) % plans.Count;
            Rebuild("image save");
        }

        public void ToggleGrading() {
            grading = !grading;
            Rebuild("periodic check");
        }

        public void ToggleError() {
            ErrorText = HasError ? null : "Progress unavailable: Target Scheduler database not found (schedulerdb.sqlite)";
        }

        #endregion

        private double Percent(ExposurePlanRow p) => new CompletionCalculator(grading, settings).PercentComplete(p);

        private void SetStatus(string k, string label, string sfx) {
            kind = k;
            suffix = sfx;
            StatusKind = k;
            StatusLabel = label;
            UpdateDetail();
        }

        private void UpdateDetail() {
            var parts = new List<string>();
            if (kind == "Imaging" && plans.Count > 0) {
                var p = plans[activeIndex];
                parts.Add(p.FilterName);
                parts.Add(FilterRowVM.FormatExposure(p.ExposureSeconds));
            }
            if (!string.IsNullOrEmpty(suffix)) { parts.Add(suffix); }
            StatusDetail = string.Join(" · ", parts);
        }

        private void Rebuild(string reason) {
            var progress = new TargetProgress(sample.Project, sample.Target, grading, settings, plans);
            var active = plans[activeIndex];
            var current = new CurrentTarget(sample.Project, sample.Target, active.FilterName, active.ExposureSeconds,
                                            TargetSource.TargetStartMessage);
            var rows = TargetStatusVM.BuildRows(progress, current);

            TargetTitle = $"{sample.Project} / {sample.Target}";
            Rows.Clear();
            foreach (var r in rows) { Rows.Add(r); }
            HasProvisional = rows.Any(r => r.IsProvisional);
            GradingText = grading
                ? "Grading on · accepted / desired"
                : $"Grading off · acquired / desired · {settings.ExposureThrottlePercent:0}% throttle";
            UpdateDetail();
            LastUpdated = $"Updated {DateTime.Now:HH:mm:ss} after {reason}";
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnChanged([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        private void Set<T>(ref T field, T value, [CallerMemberName] string name = null) {
            if (EqualityComparer<T>.Default.Equals(field, value)) { return; }
            field = value;
            OnChanged(name);
        }
    }
}
