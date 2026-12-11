using System.Collections.Generic;

namespace Nina.Plugin.TargetStatus.Data {

    /// <summary>One enabled exposure plan row, as read from the TS database.</summary>
    public sealed record ExposurePlanRow(
        int Id,
        string FilterName,
        double ExposureSeconds,
        int Desired,
        int Acquired,
        int Accepted);

    /// <summary>TS profile preferences that affect % complete. Defaults mirror the TS schema defaults.</summary>
    public sealed record CompletionSettings(double ExposureThrottlePercent = 125, double DelayGradingPercent = 80);

    /// <summary>Everything the panel needs for one target.</summary>
    public sealed record TargetProgress(
        string ProjectName,
        string TargetName,
        bool GradingEnabled,
        CompletionSettings Settings,
        IReadOnlyList<ExposurePlanRow> Plans);

    /// <summary>Which target we believe TS is working on, and where that belief came from.</summary>
    public sealed record CurrentTarget(
        string ProjectName,   // null when only known from image metadata
        string TargetName,
        string FilterName,    // may be null
        double? ExposureSeconds,
        TargetSource Source);

    public enum TargetSource {
        TargetStartMessage,
        WaitStartMessage,
        ImageMetadata
    }
}
