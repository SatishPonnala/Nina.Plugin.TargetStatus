using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Session {

    /// <summary>
    /// Names what a running sequence item is doing, from its class name and display name. Works for NINA's own items and
    /// for plugins' (Target Scheduler's "PlanTakeExposure", "PlanSlew", ...) without referencing them. Pure, tested directly.
    /// </summary>
    public static class ActivityClassifier {
        /// <summary>Target Scheduler's container is running, but none of its steps.</summary>
        public const string Planning = "Target Scheduler planning";
        public const string SavingFrame = "Measuring and saving the last frame\n(star detection, HFR; Target Scheduler waits for it)";

        /// <summary>When several items run at once (parallel containers, a trigger inside a running block), the one that matters most.</summary>
        private static readonly ActivityKind[] Priority = {
            ActivityKind.Unsafe, ActivityKind.MeridianFlip, ActivityKind.Focusing, ActivityKind.Centering, ActivityKind.Slewing, ActivityKind.Guiding,
            ActivityKind.Dithering, ActivityKind.Calibration, ActivityKind.Camera, ActivityKind.Exposing, ActivityKind.Waiting, ActivityKind.Saving, ActivityKind.Other, ActivityKind.Stopped,
        };

        // In order: the first match wins. "AutofocusAfterExposures" is focusing, "DitherAfterExposures" dithering, "SlewDomeAzimuth" the dome.
        private static readonly (string[] Words, ActivityKind Kind, string Label)[] Rules = {
            (new[] { "Safe" }, ActivityKind.Unsafe, "Waiting until safe"),
            (new[] { "MeridianFlip", "Flip" }, ActivityKind.MeridianFlip, "Meridian flip"),
            (new[] { "Dome" }, ActivityKind.Other, null),
            (new[] { "Autofocus" }, ActivityKind.Focusing, "Autofocus"),
            (new[] { "Focus" }, ActivityKind.Focusing, null),
            (new[] { "Center", "Solve", "PlateSolv" }, ActivityKind.Centering, "Plate solve and center"),
            (new[] { "Unpark" }, ActivityKind.Slewing, "Unparking"),
            (new[] { "Park" }, ActivityKind.Slewing, "Parking"),
            (new[] { "FindHome" }, ActivityKind.Slewing, "Finding home"),
            (new[] { "Slew" }, ActivityKind.Slewing, "Slewing"),
            (new[] { "Dither" }, ActivityKind.Dithering, "Dither"),
            (new[] { "Guid" }, ActivityKind.Guiding, null),
            (new[] { "Flat", "Dark", "Bias" }, ActivityKind.Calibration, "Calibration frames"),
            (new[] { "CoolCamera", "WarmCamera", "Cool", "Warm" }, ActivityKind.Camera, null),
            (new[] { "Exposure", "Expose" }, ActivityKind.Exposing, "Exposing"),
            (new[] { "Wait" }, ActivityKind.Waiting, null),
        };

        /// <summary>The kind of an item, by its class name first, then its display name. Unknown items are <see cref="ActivityKind.Other"/>, labelled with their name.</summary>
        public static (ActivityKind Kind, string Label) Classify(string typeName, string displayName) {
            foreach (var text in new[] { typeName, displayName }) {
                if (string.IsNullOrEmpty(text)) { continue; }
                foreach (var (words, kind, label) in Rules) {
                    if (words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))) {
                        return (kind, label ?? Nice(displayName, typeName));
                    }
                }
            }
            if (typeName != null && typeName.Contains("TargetScheduler", StringComparison.OrdinalIgnoreCase)) { return (ActivityKind.Other, Planning); }
            return (ActivityKind.Other, Nice(displayName, typeName));
        }

        /// <summary>A non-light exposure (flat, dark, bias) is calibration, not imaging.</summary>
        public static ActivityKind ForImageType(ActivityKind kind, string imageType) =>
            kind == ActivityKind.Exposing && !string.IsNullOrEmpty(imageType) && !string.Equals(imageType, "LIGHT", StringComparison.OrdinalIgnoreCase)
                ? ActivityKind.Calibration : kind;

        /// <summary>The sample that matters most among those running now; <paramref name="fallback"/> when nothing is.</summary>
        public static ActivitySample Pick(IEnumerable<ActivitySample> running, ActivitySample fallback) =>
            running.Where(s => s != null).OrderBy(s => Array.IndexOf(Priority, s.Kind)).FirstOrDefault() ?? fallback;

        private static string Nice(string displayName, string typeName) => !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : typeName ?? "Other";

        /// <summary>Short name for legends and bar labels.</summary>
        public static string Name(ActivityKind kind) => kind switch {
            ActivityKind.Exposing => "Exposing",
            ActivityKind.Slewing => "Slew",
            ActivityKind.Centering => "Center",
            ActivityKind.Focusing => "Focus",
            ActivityKind.MeridianFlip => "Flip",
            ActivityKind.Guiding => "Guiding",
            ActivityKind.Dithering => "Dither",
            ActivityKind.Calibration => "Calibration",
            ActivityKind.Camera => "Camera",
            ActivityKind.Saving => "Saving",
            ActivityKind.Waiting => "Waiting",
            ActivityKind.Unsafe => "Unsafe",
            ActivityKind.Stopped => "Sequence stopped",
            _ => "Other",
        };
    }
}
