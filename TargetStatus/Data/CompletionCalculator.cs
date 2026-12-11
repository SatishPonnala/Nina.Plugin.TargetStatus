using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Data {

    /// <summary>
    /// Port of Target Scheduler's ExposureCompletionHelper
    /// (NINA.Plugin.TargetScheduler/Planning/Exposures/ExposureCompletionHelper.cs, TS 5.x).
    /// Keep this in step with TS if its completion rules change.
    /// Note: exposureThrottle and delayGrading are stored in the DB as percentages (defaults 125 and 80).
    /// </summary>
    public sealed class CompletionCalculator {
        private readonly bool gradingEnabled;
        private readonly double delayGrading;
        private readonly double exposureThrottle; // fraction, e.g. 1.25

        public CompletionCalculator(bool gradingEnabled, CompletionSettings settings) {
            this.gradingEnabled = gradingEnabled;
            delayGrading = settings.DelayGradingPercent;
            exposureThrottle = settings.ExposureThrottlePercent / 100;
        }

        public double PercentComplete(ExposurePlanRow plan) {
            if (gradingEnabled) {
                // Until the delayed-grading threshold is reached, TS reports 'provisional' completion on raw acquired count.
                return IsProvisional(plan)
                    ? Percentage(plan.Acquired, plan.Desired)
                    : Percentage(plan.Accepted, plan.Desired);
            }

            if (plan.Acquired == 0) { return 0; }
            double throttleAt = (int)(exposureThrottle * plan.Desired);
            if (throttleAt == 0) { return 100; } // TS divides by zero here (=> +Infinity, capped to 100)
            double percent = plan.Acquired / throttleAt * 100;
            return percent < 100 ? percent : 100;
        }

        /// <summary>TS averages the per-plan percentages (not the image counts).</summary>
        public double PercentComplete(IReadOnlyCollection<ExposurePlanRow> plans) =>
            plans.Count == 0 ? 0 : plans.Sum(PercentComplete) / plans.Count;

        public bool IsProvisional(ExposurePlanRow plan) =>
            gradingEnabled && delayGrading > 0 && CurrentDelayThreshold(plan) < delayGrading;

        public int RemainingExposures(ExposurePlanRow plan) {
            if (gradingEnabled) {
                return plan.Accepted >= plan.Desired ? 0 : plan.Desired - plan.Accepted;
            }
            int throttleAt = (int)(exposureThrottle * plan.Desired);
            return plan.Acquired >= throttleAt ? 0 : throttleAt - plan.Acquired;
        }

        private static double Percentage(double num, double denom) {
            if (denom == 0) { return 0; }
            double percent = num / denom * 100;
            return percent < 100 ? percent : 100;
        }

        private static double CurrentDelayThreshold(ExposurePlanRow plan) =>
            plan.Desired == 0 ? 0 : (double)plan.Acquired / plan.Desired * 100;
    }
}
