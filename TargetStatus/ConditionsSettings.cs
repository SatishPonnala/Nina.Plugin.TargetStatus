using NINA.Profile;
using NINA.Profile.Interfaces;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Nina.Plugin.TargetStatus {

    /// <summary>Where the power box's humidity comes from.</summary>
    public enum PowerBoxSource {
        /// <summary>Not read.</summary>
        Off,
        /// <summary>Its ASCOM ObservingConditions driver (Pegasus Unity installs one), read directly by the plugin.</summary>
        AscomDriver,
        /// <summary>The humidity gauge of NINA's connected Switch device (the power box's Switch driver).</summary>
        NinaSwitch,
    }

    /// <summary>
    /// The Session Timeline's settings: what its chart shows (the plan, the moon, the HFR and humidity strips, and the
    /// strips' heights), and where the humidity strip reads from and how often. Stored per NINA
    /// profile through PluginOptionsAccessor, edited on the plugin's Options page (Plugins → Target Status → Session Timeline).
    /// </summary>
    public sealed class ConditionsSettings : INotifyPropertyChanged {
        public const int MinPollSeconds = 10, MaxPollSeconds = 900;
        private readonly Func<string, string, string> read;
        private readonly Action<string, string> write;

        public ConditionsSettings(Func<string, string, string> read, Action<string, string> write) {
            this.read = read;
            this.write = write;
        }

        /// <summary>Settings kept only in memory (preview app, tests).</summary>
        public static ConditionsSettings InMemory() {
            var values = new Dictionary<string, string>();
            return new ConditionsSettings((k, d) => values.TryGetValue(k, out var v) ? v : d, (k, v) => values[k] = v);
        }

        private static readonly object gate = new();
        private static ConditionsSettings shared;

        /// <summary>The shared, profile-backed instance: the plugin's monitor, the panel and the Options page all use it.</summary>
        public static ConditionsSettings ForNina(IProfileService profileService) {
            lock (gate) {
                if (shared == null) {
                    var accessor = new PluginOptionsAccessor(profileService, Guid.Parse(TargetStatusPlugin.PluginGuid));
                    shared = new ConditionsSettings(accessor.GetValueString, accessor.SetValueString);
                    // The accessor always reads the active profile; tell everyone to re-read.
                    profileService.ProfileChanged += (_, _) => shared.Reload();
                }
                return shared;
            }
        }

        /// <summary>
        /// Also read the power box separately: through its own ASCOM driver, NINA's Switch device, or not at all (the default:
        /// NINA's Weather device is the source, and a power box is usually connected there).
        /// </summary>
        public PowerBoxSource PowerBox {
            get => Enum.TryParse<PowerBoxSource>(Get(nameof(PowerBoxSource.Off)), out var v) && Enum.IsDefined(v) ? v : PowerBoxSource.Off;
            set => Set(value.ToString());
        }

        /// <summary>
        /// The ASCOM ObservingConditions driver's ProgID ("ASCOM.PegasusAstro.UPBv2.ObservingConditions"…); empty: the first
        /// installed driver with "Pegasus" in its name.
        /// </summary>
        public string PowerBoxDriver { get => Get("") ?? ""; set => Set(value?.Trim() ?? ""); }

        /// <summary>Read NINA's Weather device: whatever is connected there (a power box's ObservingConditions driver, a weather station, a plugin's source).</summary>
        public bool UseWeather { get => Get("true") != "false"; set => Set(value ? "true" : "false"); }

        /// <summary>How often the sources are read, in seconds.</summary>
        public int PollSeconds {
            get => int.TryParse(Get("60"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, MinPollSeconds, MaxPollSeconds) : 60;
            set => Set(Math.Clamp(value, MinPollSeconds, MaxPollSeconds).ToString(CultureInfo.InvariantCulture));
        }


        /// <summary>Timeline chart: Target Scheduler's plan (the panel's Plan button).</summary>
        public bool ShowPlan { get => Get("true") != "false"; set => Set(value ? "true" : "false"); }

        /// <summary>Timeline chart: the moon's altitude behind the bars (the panel's moon button).</summary>
        public bool ShowMoon { get => Get("true") != "false"; set => Set(value ? "true" : "false"); }

        /// <summary>The HFR strip under the lanes (the panel's HFR button).</summary>
        public bool ShowHfr { get => Get("true") != "false"; set => Set(value ? "true" : "false"); }

        /// <summary>The humidity strip at the bottom (the panel's RH button). Readings are taken whether or not it shows.</summary>
        public bool ShowHumidity { get => Get("true") != "false"; set => Set(value ? "true" : "false"); }

        public const double MinStripPixels = 30, MaxStripPixels = 400;

        /// <summary>The HFR strip's height in the Session Timeline, in pixels (dragged with its splitter).</summary>
        public double HfrStripPixels { get => Pixels(Get("80"), 80); set => Set(Math.Round(Math.Clamp(value, MinStripPixels, MaxStripPixels)).ToString(CultureInfo.InvariantCulture)); }

        /// <summary>The humidity strip's height in the Session Timeline, in pixels (dragged with its splitter).</summary>
        public double HumidityStripPixels { get => Pixels(Get("70"), 70); set => Set(Math.Round(Math.Clamp(value, MinStripPixels, MaxStripPixels)).ToString(CultureInfo.InvariantCulture)); }

        /// <summary>Settings that only change how the chart looks, not what is read.</summary>
        public static bool IsChartOnly(string property) =>
            property is nameof(HfrStripPixels) or nameof(HumidityStripPixels) or nameof(ShowPlan) or nameof(ShowMoon) or nameof(ShowHfr) or nameof(ShowHumidity);

        private static double Pixels(string text, double fallback) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && !double.IsNaN(v) ? Math.Clamp(v, MinStripPixels, MaxStripPixels) : fallback;

        public void Reload() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

        private string Get(string defaultValue, [CallerMemberName] string name = null) {
            try { return read("Conditions." + name, defaultValue); } catch { return defaultValue; }
        }

        private void Set(string value, [CallerMemberName] string name = null) {
            try { write("Conditions." + name, value); } catch { }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
