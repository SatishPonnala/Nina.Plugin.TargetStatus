using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace Nina.Plugin.TargetStatus.Session {

    /// <summary>One reading of the conditions, kept in the night's record. Times are local; missing values are null.</summary>
    public sealed class ConditionsSample {
        public DateTime Time { get; set; }
        /// <summary>Where it came from: "Weather" (NINA's Weather device) or "Power box". One line on the chart per source.</summary>
        public string Source { get; set; }
        /// <summary>The device's own name ("PPBAdvance PPBA9KGL4JA").</summary>
        public string Device { get; set; }
        /// <summary>Relative humidity, %.</summary>
        public double? Humidity { get; set; }
        /// <summary>°C.</summary>
        public double? Temperature { get; set; }
        /// <summary>°C, as the device reports it.</summary>
        public double? DewPoint { get; set; }
        /// <summary>Whatever else the device reports (most report none of these): hPa.</summary>
        public double? Pressure { get; set; }
        /// <summary>%.</summary>
        public double? CloudCover { get; set; }
        /// <summary>°C.</summary>
        public double? SkyTemperature { get; set; }
        /// <summary>mag/arcsec².</summary>
        public double? SkyQuality { get; set; }
        /// <summary>m/s.</summary>
        public double? WindSpeed { get; set; }
        /// <summary>m/s.</summary>
        public double? WindGust { get; set; }
        /// <summary>mm/h.</summary>
        public double? RainRate { get; set; }
    }

    /// <summary>What a source reads at one moment: humidity, temperature and dew point, and whatever else the device reports.</summary>
    public sealed record ConditionsReading(string Device, double? Humidity, double? Temperature, double? DewPoint) {
        public double? Pressure { get; init; }
        public double? CloudCover { get; init; }
        public double? SkyTemperature { get; init; }
        public double? SkyQuality { get; init; }
        public double? WindSpeed { get; init; }
        public double? WindGust { get; init; }
        public double? RainRate { get; init; }

        public bool IsEmpty => Humidity == null && Temperature == null && DewPoint == null && Pressure == null && CloudCover == null && SkyTemperature == null
                               && SkyQuality == null && WindSpeed == null && WindGust == null && RainRate == null;

        /// <summary>The extras, cleaned: NaN and impossible values dropped.</summary>
        public ConditionsReading WithExtras(double? pressure, double? cloudCover, double? skyTemperature, double? skyQuality, double? windSpeed, double? windGust, double? rainRate) =>
            this with {
                Pressure = Conditions.Clean(pressure, 300, 1100), CloudCover = Conditions.Clean(cloudCover, 0, 100), SkyTemperature = Conditions.Clean(skyTemperature, -100, 80),
                SkyQuality = Conditions.Clean(skyQuality, 5, 25), WindSpeed = Conditions.Clean(windSpeed, 0, 100), WindGust = Conditions.Clean(windGust, 0, 150),
                RainRate = Conditions.Clean(rainRate, 0, 500),
            };
    }

    /// <summary>A source's state, for the Options page: what it last read, or why it read nothing.</summary>
    public sealed record ConditionsStatus(string Source, string Text, bool Ok, DateTime At);

    /// <summary>Something that reads humidity (and temperature, dew point).</summary>
    public interface IConditionsSource : IDisposable {
        /// <summary>"Power box" or "Weather".</summary>
        string Name { get; }
        /// <summary>A reading; null when there is nothing to read now (device not connected), with the reason in <see cref="State"/>. Throws when reading fails.</summary>
        ConditionsReading Read();
        /// <summary>Why the last <see cref="Read"/> returned null.</summary>
        string State { get; }
    }

    public static class Conditions {
        public const string PowerBox = "Power box", Weather = "Weather";

        /// <summary>The extras a sample has, as short text lines ("Pressure 1012 hPa", "Wind 3.2 m/s, gusts 6.0").</summary>
        public static List<string> Extras(ConditionsSample s) {
            var lines = new List<string>();
            if (s == null) { return lines; }
            if (s.CloudCover is double c) { lines.Add($"Cloud cover {c:0}%"); }
            if (s.SkyTemperature is double st) { lines.Add($"Sky temperature {st:0.0} °C"); }
            if (s.SkyQuality is double q) { lines.Add($"Sky quality {q:0.00} mag/arcsec²"); }
            if (s.WindSpeed is double w) { lines.Add(s.WindGust is double g ? $"Wind {w:0.0} m/s, gusts {g:0.0}" : $"Wind {w:0.0} m/s"); } else if (s.WindGust is double g2) { lines.Add($"Gusts {g2:0.0} m/s"); }
            if (s.RainRate is double r && r > 0) { lines.Add($"Rain {r:0.0} mm/h"); }
            if (s.Pressure is double p) { lines.Add($"Pressure {p:0} hPa"); }
            return lines;
        }

        /// <summary>A sample of a reading, at a time, from a source.</summary>
        public static ConditionsSample Sample(DateTime time, string source, ConditionsReading r) => new() {
            Time = time, Source = source, Device = r.Device, Humidity = r.Humidity, Temperature = r.Temperature, DewPoint = r.DewPoint,
            Pressure = r.Pressure, CloudCover = r.CloudCover, SkyTemperature = r.SkyTemperature, SkyQuality = r.SkyQuality,
            WindSpeed = r.WindSpeed, WindGust = r.WindGust, RainRate = r.RainRate,
        };

        /// <summary>A plausible value or null: NaN, infinities and out-of-range numbers mean "not reported".</summary>
        public static double? Clean(double? v, double min, double max) =>
            v is double d && !double.IsNaN(d) && !double.IsInfinity(d) && d >= min && d <= max ? Math.Round(d, 2) : null;

        public static double? Humidity(double? v) => Clean(v, 0, 100);
        public static double? Celsius(double? v) => Clean(v, -80, 80);

        /// <summary>The dew point from temperature and relative humidity (Magnus formula, good to about ±0.4 °C here).</summary>
        public static double? DewPointOf(double? celsius, double? humidity) {
            if (celsius is not double t || humidity is not double rh || rh <= 0) { return null; }
            const double a = 17.62, b = 243.12;
            double g = Math.Log(rh / 100) + a * t / (b + t);
            return Math.Round(b * g / (a - g), 2);
        }

        /// <summary>
        /// The power box's values among a Switch device's read-only gauges, by name: "Humidity", "Dew point"/"Dewpoint",
        /// "Temperature" (not a dew heater, CPU or board temperature).
        /// </summary>
        public static ConditionsReading FromGauges(string device, IEnumerable<(string Name, double Value)> gauges) {
            double? humidity = null, temperature = null, dewPoint = null;
            foreach (var (name, value) in gauges ?? Enumerable.Empty<(string, double)>()) {
                var n = (name ?? "").ToLowerInvariant().Replace(" ", "").Replace("_", "");
                if (n.Contains("humid")) {
                    humidity ??= Humidity(value);
                } else if (n.Contains("dewpoint") || n == "dew") {
                    dewPoint ??= Celsius(value);
                } else if ((n.Contains("temp") || n == "ambient") && !n.Contains("dew") && !n.Contains("heater") && !n.Contains("cpu") && !n.Contains("board") && !n.Contains("mcu")) {
                    temperature ??= Celsius(value);
                }
            }
            return new ConditionsReading(device, humidity, temperature, dewPoint);
        }

        /// <summary>The installed ASCOM ObservingConditions drivers: ProgID and name. Empty if ASCOM isn't installed.</summary>
        public static List<(string ProgId, string Name)> InstalledDrivers() {
            try {
                return ASCOM.Com.Profile.GetDrivers(ASCOM.Common.DeviceTypes.ObservingConditions)
                    .Select(d => (d.ProgID, string.IsNullOrWhiteSpace(d.Name) ? d.ProgID : d.Name)).OrderBy(d => d.Item2, StringComparer.OrdinalIgnoreCase).ToList();
            } catch (Exception ex) {
                Logger.Debug($"TargetStatus: Conditions: no ASCOM drivers listed: {ex.Message}");
                return new List<(string, string)>();
            }
        }

        /// <summary>The driver to use: the one chosen, else the first installed one that is Pegasus's.</summary>
        public static string PickDriver(string chosen, IEnumerable<(string ProgId, string Name)> installed) {
            if (!string.IsNullOrWhiteSpace(chosen)) { return chosen.Trim(); }
            return installed?.FirstOrDefault(d => (d.ProgId + " " + d.Name).Contains("Pegasus", StringComparison.OrdinalIgnoreCase)).ProgId;
        }
    }

    /// <summary>
    /// The power box's ASCOM ObservingConditions driver, read directly (Pegasus Unity's driver serves several programs at once,
    /// so NINA keeps its own connection). Connects on the first read; leaves the device connected if it already was. Must be
    /// used from one STA thread.
    /// </summary>
    public sealed class AscomConditionsSource : IConditionsSource {
        private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);
        private readonly string progId;
        private ASCOM.Com.DriverAccess.ObservingConditions driver;
        private bool connectedByUs;
        private string device;
        private DateTime nextTry = DateTime.MinValue;
        private string lastError;

        private readonly Func<bool> readElsewhere;

        /// <param name="readElsewhere">True while the driver is already read as NINA's Weather device: then it isn't read twice.</param>
        public AscomConditionsSource(string progId, Func<bool> readElsewhere = null) {
            this.progId = progId;
            this.readElsewhere = readElsewhere;
        }

        public string Name => Conditions.PowerBox;
        public string State { get; private set; }
        public string ProgId => progId;

        public ConditionsReading Read() {
            bool elsewhere;
            try { elsewhere = readElsewhere?.Invoke() == true; } catch { elsewhere = false; }
            if (elsewhere) {
                Drop();
                State = $"{progId} is NINA's Weather device: read there, not twice";
                return null;
            }
            if (driver == null) {
                if (DateTime.Now < nextTry) { throw new InvalidOperationException($"{lastError} (trying again at {nextTry:HH:mm})"); }
                try {
                    driver = new ASCOM.Com.DriverAccess.ObservingConditions(progId);
                    if (!driver.Connected) {
                        driver.Connected = true;
                        connectedByUs = true;
                    }
                    try { device = driver.Name; } catch { device = null; }
                    if (string.IsNullOrWhiteSpace(device)) { device = progId; }
                } catch (Exception ex) {
                    Drop();
                    lastError = $"could not connect to {progId}: {ex.GetBaseException().Message}";
                    nextTry = DateTime.Now + RetryAfter;
                    throw new InvalidOperationException(lastError, ex);
                }
            }
            Exception failure = null;
            double? Value(Func<double> get) {
                try { return get(); } catch (Exception ex) {
                    // Not implemented is normal (not every driver has a dew point); anything else may mean the device went away.
                    if (!ex.GetType().Name.Contains("NotImplemented")) { failure ??= ex; }
                    return null;
                }
            }
            var reading = new ConditionsReading(device, Conditions.Humidity(Value(() => driver.Humidity)), Conditions.Celsius(Value(() => driver.Temperature)),
                                                Conditions.Celsius(Value(() => driver.DewPoint)))
                .WithExtras(Value(() => driver.Pressure), Value(() => driver.CloudCover), Value(() => driver.SkyTemperature), Value(() => driver.SkyQuality),
                            Value(() => driver.WindSpeed), Value(() => driver.WindGust), Value(() => driver.RainRate));
            if (reading.IsEmpty && failure != null) {
                Drop();
                throw new InvalidOperationException($"{device} stopped answering: {failure.GetBaseException().Message}", failure);
            }
            return reading;
        }

        private void Drop() {
            var d = driver;
            driver = null;
            if (d == null) { return; }
            try { if (connectedByUs) { d.Connected = false; } } catch { }
            try { d.Dispose(); } catch { }
            connectedByUs = false;
        }

        public void Dispose() => Drop();
    }

    /// <summary>The humidity gauge of NINA's connected Switch device: how a power box shows up when it is connected in NINA as a Switch.</summary>
    public sealed class NinaSwitchConditionsSource : IConditionsSource {
        private readonly ISwitchMediator switches;
        public NinaSwitchConditionsSource(ISwitchMediator switches) { this.switches = switches; }

        public string Name => Conditions.PowerBox;
        public string State { get; private set; }

        public ConditionsReading Read() {
            var info = switches?.GetInfo();
            if (info?.Connected != true) { State = "NINA's Switch device isn't connected"; return null; }
            var gauges = (info.ReadonlySwitches ?? Enumerable.Empty<NINA.Equipment.Interfaces.ISwitch>()).Where(s => s != null).Select(s => (s.Name, s.Value)).ToList();
            var reading = Conditions.FromGauges(info.Name, gauges);
            if (reading.IsEmpty) { State = $"{info.Name} has no humidity or temperature gauge"; return null; }
            return reading;
        }

        public void Dispose() { }
    }

    /// <summary>
    /// NINA's Weather device (Equipment → Weather): whatever is connected there (a power box's ObservingConditions driver, a
    /// weather station, a source a plugin adds), and whatever it reports.
    /// </summary>
    public sealed class NinaWeatherConditionsSource : IConditionsSource {
        private readonly IWeatherDataMediator weather;

        public NinaWeatherConditionsSource(IWeatherDataMediator weather) { this.weather = weather; }

        public string Name => Conditions.Weather;
        public string State { get; private set; }

        public ConditionsReading Read() {
            var info = weather?.GetInfo();
            if (info?.Connected != true) { State = "NINA's Weather device isn't connected"; return null; }
            var reading = new ConditionsReading(info.Name, Conditions.Humidity(info.Humidity), Conditions.Celsius(info.Temperature), Conditions.Celsius(info.DewPoint))
                .WithExtras(info.Pressure, info.CloudCover, info.SkyTemperature, info.SkyQuality, info.WindSpeed, info.WindGust, info.RainRate);
            if (reading.IsEmpty) { State = $"{info.Name} reports nothing"; return null; }
            return reading;
        }

        public void Dispose() { }
    }

    /// <summary>
    /// Reads the configured sources every <see cref="ConditionsSettings.PollSeconds"/> on its own STA thread (ASCOM COM
    /// drivers want one), and reports each reading. Rebuilds its sources when the settings change. Read-only towards NINA.
    /// </summary>
    public sealed class ConditionsMonitor : IDisposable {
        private const string Prefix = "TargetStatus: Conditions:";
        private readonly ConditionsSettings settings;
        private readonly Func<ConditionsSettings, IReadOnlyList<IConditionsSource>> makeSources;
        private readonly AutoResetEvent wake = new(false);
        private readonly Thread thread;
        private readonly object gate = new();
        private IReadOnlyList<IConditionsSource> sources = Array.Empty<IConditionsSource>();
        private volatile bool rebuild = true, stopping;
        private List<ConditionsStatus> statuses = new();

        public static ConditionsMonitor Instance { get; private set; }

        /// <summary>A reading, on the monitor's thread.</summary>
        public event Action<ConditionsSample> Reading;
        /// <summary>The sources' states changed, on the monitor's thread.</summary>
        public event EventHandler StatusChanged;

        /// <param name="start">False in tests: nothing runs until <see cref="Poll"/> is called.</param>
        public ConditionsMonitor(ConditionsSettings settings, Func<ConditionsSettings, IReadOnlyList<IConditionsSource>> makeSources, bool start = true) {
            this.settings = settings;
            this.makeSources = makeSources;
            settings.PropertyChanged += OnSettingsChanged;
            if (!start) { return; }
            thread = new Thread(Run) { IsBackground = true, Name = "TargetStatus conditions" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Instance = this;
        }

        /// <summary>For NINA: NINA's Weather device, and the power box read separately (its driver or NINA's Switch device), as set.</summary>
        public static ConditionsMonitor ForNina(ConditionsSettings settings, ISwitchMediator switches, IWeatherDataMediator weather) =>
            new(settings, s => {
                var list = new List<IConditionsSource>();
                if (s.UseWeather) { list.Add(new NinaWeatherConditionsSource(weather)); }
                if (s.PowerBox == PowerBoxSource.AscomDriver) {
                    var progId = Conditions.PickDriver(s.PowerBoxDriver, string.IsNullOrWhiteSpace(s.PowerBoxDriver) ? Conditions.InstalledDrivers() : null);
                    // Not twice: if NINA's Weather device is this same driver, it is read there.
                    Func<bool> isWeather = () => s.UseWeather && weather?.GetInfo() is { Connected: true } w && string.Equals(w.DeviceId, progId, StringComparison.OrdinalIgnoreCase);
                    list.Add(progId == null ? new Missing(Conditions.PowerBox, "No ASCOM ObservingConditions driver chosen, and none from Pegasus is installed") : new AscomConditionsSource(progId, isWeather));
                } else if (s.PowerBox == PowerBoxSource.NinaSwitch) {
                    list.Add(new NinaSwitchConditionsSource(switches));
                }
                return list;
            });

        /// <summary>What each source last did.</summary>
        public IReadOnlyList<ConditionsStatus> Statuses { get { lock (gate) { return statuses.ToList(); } } }

        /// <summary>Read now (the Options page's "Read now"), instead of at the next interval.</summary>
        public void ReadNow() => wake.Set();

        private void OnSettingsChanged(object sender, PropertyChangedEventArgs e) {
            // The strips' heights only matter to the chart.
            if (ConditionsSettings.IsChartOnly(e.PropertyName)) { return; }
            rebuild = true;
            wake.Set();
        }

        private void Run() {
            while (!stopping) {
                try { Poll(DateTime.Now); } catch (Exception ex) { Logger.Warning($"{Prefix} poll failed: {ex.Message}"); }
                wake.WaitOne(TimeSpan.FromSeconds(settings.PollSeconds));
            }
            DisposeSources();
        }

        /// <summary>Reads every source once and reports what they read. On the monitor's thread (or a test's).</summary>
        public void Poll(DateTime now) {
            if (rebuild) {
                rebuild = false;
                DisposeSources();
                try { sources = makeSources(settings) ?? Array.Empty<IConditionsSource>(); } catch (Exception ex) {
                    Logger.Warning($"{Prefix} could not set up the sources: {ex.Message}");
                    sources = Array.Empty<IConditionsSource>();
                }
            }
            var fresh = new List<ConditionsStatus>();
            foreach (var source in sources) {
                if (stopping) { return; }
                try {
                    var r = source.Read();
                    if (r == null || r.IsEmpty) {
                        fresh.Add(new ConditionsStatus(source.Name, source.State ?? "nothing to read", false, now));
                        continue;
                    }
                    fresh.Add(new ConditionsStatus(source.Name, Describe(r), true, now));
                    Reading?.Invoke(Conditions.Sample(now, source.Name, r));
                } catch (Exception ex) {
                    var message = ex.Message;
                    fresh.Add(new ConditionsStatus(source.Name, message, false, now));
                    Logger.Debug($"{Prefix} {source.Name}: {message}");
                }
            }
            lock (gate) { statuses = fresh; }
            try { StatusChanged?.Invoke(this, EventArgs.Empty); } catch { }
        }

        /// <summary>"Pegasus Astro UPBv2: 82% · 4.1 °C · dew point 1.2 °C".</summary>
        public static string Describe(ConditionsReading r) {
            var parts = new List<string>();
            if (r.Humidity is double h) { parts.Add($"{h:0}%"); }
            if (r.Temperature is double t) { parts.Add($"{t:0.0} °C"); }
            if (r.DewPoint is double d) { parts.Add($"dew point {d:0.0} °C"); }
            parts.AddRange(Conditions.Extras(Conditions.Sample(default, null, r)).Select(e => char.ToLowerInvariant(e[0]) + e[1..]));
            return $"{r.Device}: {string.Join(" · ", parts)}";
        }

        private void DisposeSources() {
            foreach (var s in sources) {
                try { s.Dispose(); } catch (Exception ex) { Logger.Debug($"{Prefix} {s.Name}: dispose failed: {ex.Message}"); }
            }
            sources = Array.Empty<IConditionsSource>();
        }

        public void Dispose() {
            settings.PropertyChanged -= OnSettingsChanged;
            stopping = true;
            wake.Set();
            if (thread == null) {
                DisposeSources();
            } else if (!thread.Join(TimeSpan.FromSeconds(5))) {
                Logger.Warning($"{Prefix} the reading thread did not stop in time");
            }
            if (ReferenceEquals(Instance, this)) { Instance = null; }
        }

        /// <summary>A source that can't be set up: shows why on the Options page.</summary>
        private sealed class Missing : IConditionsSource {
            public Missing(string name, string state) { Name = name; State = state; }
            public string Name { get; }
            public string State { get; }
            public ConditionsReading Read() => null;
            public void Dispose() { }
        }
    }
}
