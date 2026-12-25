using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.Sequence;
using Nina.Plugin.TargetStatus.Session;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;

namespace Nina.Plugin.TargetStatus.Dockables {

    /// <summary>A choice in a combo box.</summary>
    public sealed record Choice<T>(T Value, string Label) {
        public override string ToString() => Label;
    }

    /// <summary>What a source last read, for the Options page.</summary>
    public sealed record ConditionsStatusLine(string Source, string Text, bool Ok, string At);

    /// <summary>
    /// The Session Timeline tab of the plugin's Options page: where the humidity strip reads from (the power box through its
    /// ASCOM driver or NINA's Switch device, and NINA's Weather device), and how often.
    /// </summary>
    public sealed class ConditionsOptionsVM : INotifyPropertyChanged, IDisposable {
        private readonly ConditionsMonitor monitor;

        public ConditionsOptionsVM(ConditionsSettings settings, ConditionsMonitor monitor) {
            Settings = settings;
            this.monitor = monitor;
            RefreshDriversCommand = new SimpleCommand(RefreshDrivers);
            SetupDriverCommand = new SimpleCommand(SetupDriver);
            ReadNowCommand = new SimpleCommand(() => monitor?.ReadNow());
            settings.PropertyChanged += OnSettingsChanged;
            if (monitor != null) { monitor.StatusChanged += OnStatusChanged; }
            RefreshDrivers();
            OnStatusChanged(this, EventArgs.Empty);
        }

        public ConditionsSettings Settings { get; }

        public IReadOnlyList<Choice<PowerBoxSource>> PowerBoxChoices { get; } = new[] {
            new Choice<PowerBoxSource>(PowerBoxSource.Off, "No: the Weather device is enough"),
            new Choice<PowerBoxSource>(PowerBoxSource.AscomDriver, "Yes, through its ASCOM ObservingConditions driver (read by this plugin)"),
            new Choice<PowerBoxSource>(PowerBoxSource.NinaSwitch, "Yes, through NINA's Switch device (its humidity gauge)"),
        };

        /// <summary>The power box's source, through the combo box.</summary>
        public PowerBoxSource PowerBox { get => Settings.PowerBox; set => Settings.PowerBox = value; }

        /// <summary>Installed ObservingConditions drivers; the first entry picks Pegasus's automatically.</summary>
        public ObservableCollection<Choice<string>> Drivers { get; } = new();

        /// <summary>The chosen driver's ProgID ("" for the automatic choice).</summary>
        public string Driver {
            get => Settings.PowerBoxDriver;
            set { if (value != null) { Settings.PowerBoxDriver = value; } }
        }

        public bool UsesDriver => Settings.PowerBox == PowerBoxSource.AscomDriver;
        public bool UsesSwitch => Settings.PowerBox == PowerBoxSource.NinaSwitch;

        public ObservableCollection<ConditionsStatusLine> Statuses { get; } = new();

        private string driverMessage;
        public string DriverMessage { get => driverMessage; private set { driverMessage = value; Raise(); } }

        public ICommand RefreshDriversCommand { get; }
        public ICommand SetupDriverCommand { get; }
        public ICommand ReadNowCommand { get; }

        private void RefreshDrivers() {
            var installed = Conditions.InstalledDrivers();
            var auto = Conditions.PickDriver(null, installed);
            Drivers.Clear();
            Drivers.Add(new Choice<string>("", auto == null ? "Automatic: the Pegasus driver (none installed)" : $"Automatic: {installed.First(d => d.ProgId == auto).Name}"));
            foreach (var (progId, name) in installed) { Drivers.Add(new Choice<string>(progId, name == progId ? progId : $"{name}  ({progId})")); }
            // A chosen driver that is no longer installed stays listed, so the choice isn't lost silently.
            if (!string.IsNullOrEmpty(Settings.PowerBoxDriver) && Drivers.All(d => !string.Equals(d.Value, Settings.PowerBoxDriver, StringComparison.OrdinalIgnoreCase))) {
                Drivers.Add(new Choice<string>(Settings.PowerBoxDriver, $"{Settings.PowerBoxDriver} (not installed)"));
            }
            DriverMessage = installed.Count == 0
                ? "No ASCOM ObservingConditions drivers are installed. Pegasus Unity installs one for the Ultimate Powerbox and Pocket Powerbox Advance."
                : auto == null && string.IsNullOrEmpty(Settings.PowerBoxDriver) ? "No Pegasus driver found: pick the power box's driver from the list." : null;
            Raise(nameof(Driver));
        }

        /// <summary>Opens the driver's own setup dialog (serial port, units…).</summary>
        private void SetupDriver() {
            var progId = Conditions.PickDriver(Settings.PowerBoxDriver, Conditions.InstalledDrivers());
            if (progId == null) { DriverMessage = "Pick a driver first."; return; }
            try {
                using var driver = new ASCOM.Com.DriverAccess.ObservingConditions(progId);
                driver.SetupDialog();
                monitor?.ReadNow();
            } catch (Exception ex) {
                DriverMessage = $"Could not open the setup of {progId}: {ex.GetBaseException().Message}";
                Logger.Warning($"TargetStatus: Conditions: {DriverMessage}");
            }
        }

        private void OnSettingsChanged(object sender, PropertyChangedEventArgs e) {
            Raise(nameof(PowerBox));
            Raise(nameof(Driver));
            Raise(nameof(UsesDriver));
            Raise(nameof(UsesSwitch));
        }

        private void OnStatusChanged(object sender, EventArgs e) {
            var lines = (monitor?.Statuses ?? Array.Empty<ConditionsStatus>())
                .Select(s => new ConditionsStatusLine(s.Source, s.Text, s.Ok, s.At.ToString("HH:mm:ss"))).ToList();
            if (monitor == null) { lines.Add(new ConditionsStatusLine("", "The conditions monitor isn't running; see NINA's log", false, "")); }
            void Apply() {
                Statuses.Clear();
                foreach (var l in lines) { Statuses.Add(l); }
                Raise(nameof(HasNoStatus));
            }
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) { Apply(); } else { dispatcher.BeginInvoke(new Action(Apply)); }
        }

        public bool HasNoStatus => Statuses.Count == 0;

        public void Dispose() {
            Settings.PropertyChanged -= OnSettingsChanged;
            if (monitor != null) { monitor.StatusChanged -= OnStatusChanged; }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
