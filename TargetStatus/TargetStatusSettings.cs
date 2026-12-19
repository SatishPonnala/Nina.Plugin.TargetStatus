using NINA.Profile;
using NINA.Profile.Interfaces;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nina.Plugin.TargetStatus {

    /// <summary>
    /// What the Target Status panel and the Target Scheduler block in NINA's Sequence panel display. Stored per NINA
    /// profile through PluginOptionsAccessor. Everything is on by default; the panel's gear button changes the columns and rows.
    /// </summary>
    public sealed class TargetStatusSettings : INotifyPropertyChanged {
        private readonly Func<string, bool, bool> read;
        private readonly Action<string, bool> write;

        public TargetStatusSettings(Func<string, bool, bool> read, Action<string, bool> write) {
            this.read = read;
            this.write = write;
        }

        /// <summary>Settings kept only in memory (preview app, tests).</summary>
        public static TargetStatusSettings InMemory() {
            var values = new Dictionary<string, bool>();
            return new TargetStatusSettings((k, d) => values.TryGetValue(k, out var v) ? v : d, (k, v) => values[k] = v);
        }

        private static readonly object gate = new();
        private static TargetStatusSettings shared;

        /// <summary>The shared, profile-backed instance. Safe to call from both the plugin and the panel.</summary>
        public static TargetStatusSettings ForNina(IProfileService profileService) {
            lock (gate) {
                if (shared == null) {
                    var accessor = new PluginOptionsAccessor(profileService, Guid.Parse(TargetStatusPlugin.PluginGuid));
                    shared = new TargetStatusSettings(
                        // The Seq… settings have no editor in NINA: a value saved by an earlier version must not stick.
                        (name, byDefault) => name.StartsWith("Seq", StringComparison.Ordinal) ? byDefault : accessor.GetValueBoolean(name, byDefault),
                        accessor.SetValueBoolean);
                    // The accessor always reads the active profile; just tell bindings to re-read.
                    profileService.ProfileChanged += (_, _) => shared.Reload();
                }
                return shared;
            }
        }

        #region Columns

        public bool ShowExposure { get => Get(true); set => Set(value); }
        public bool ShowDesired { get => Get(true); set => Set(value); }
        public bool ShowAcquired { get => Get(true); set => Set(value); }
        public bool ShowAccepted { get => Get(true); set => Set(value); }
        public bool ShowRemaining { get => Get(true); set => Set(value); }
        public bool ShowProgressBar { get => Get(true); set => Set(value); }

        #endregion

        #region Rows and footer

        public bool ShowTotalRow { get => Get(true); set => Set(value); }
        public bool ShowFooter { get => Get(true); set => Set(value); }

        #endregion

        #region Target Scheduler container in NINA's Sequence panel

        /// <summary>Show each container's conditions (loops) and triggers as rows.</summary>
        public bool SeqShowConditions { get => Get(true); set => Set(value); }
        /// <summary>Leave disabled instructions and containers out of the tree.</summary>
        public bool SeqHideDisabled { get => Get(true); set => Set(value); }
        /// <summary>Fold a container away once it has finished.</summary>
        public bool SeqCollapseFinished { get => Get(true); set => Set(value); }

        #endregion

        public void Reload() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

        private bool Get(bool defaultValue, [CallerMemberName] string name = null) {
            try { return read(name, defaultValue); } catch { return defaultValue; }
        }

        private void Set(bool value, [CallerMemberName] string name = null) {
            try { write(name, value); } catch { }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
