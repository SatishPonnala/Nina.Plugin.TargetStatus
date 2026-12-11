using System.Globalization;

namespace Nina.Plugin.TargetStatus.Dockables {

    /// <summary>One row of the panel table (an exposure plan, or the target total). Immutable: rows are rebuilt on refresh.</summary>
    public sealed class FilterRowVM {
        public string Filter { get; init; }
        public string Exposure { get; init; }
        public int Desired { get; init; }
        public int Acquired { get; init; }
        public int Accepted { get; init; }
        /// <summary>Exposures Target Scheduler still wants (accepted-based with grading, throttle-based without).</summary>
        public int Remaining { get; init; }
        public double Percent { get; init; }
        public bool IsProvisional { get; init; }
        public bool IsActive { get; init; }
        public bool IsTotal { get; init; }

        public bool IsComplete => Percent >= 100;

        public string PercentText => Percent.ToString("0", CultureInfo.CurrentCulture) + "%" + (IsProvisional ? "*" : "");

        public static string FormatExposure(double seconds) =>
            seconds.ToString(seconds % 1 == 0 ? "0" : "0.##", CultureInfo.CurrentCulture) + "s";
    }
}
