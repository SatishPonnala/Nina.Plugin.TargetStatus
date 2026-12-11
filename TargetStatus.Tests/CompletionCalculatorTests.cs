using Nina.Plugin.TargetStatus.Data;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class CompletionCalculatorTests {
        private static ExposurePlanRow Plan(int desired, int acquired, int accepted) =>
            new(1, "L", 60, desired, acquired, accepted);

        [Fact]
        public void GradingOff_UsesAcquiredAgainstThrottle_StoredAsPercent() {
            // throttle 125% of 20 desired = 25. 10 acquired => 40%, not 10/(125*20).
            var calc = new CompletionCalculator(false, new CompletionSettings(125, 80));
            Assert.Equal(40, calc.PercentComplete(Plan(20, 10, 0)), 6);
        }

        [Fact]
        public void GradingOff_ThrottleTruncatesToInt_LikeTs() {
            // 1.25 * 3 = 3.75 -> (int) 3. 2 acquired => 66.67%.
            var calc = new CompletionCalculator(false, new CompletionSettings(125, 80));
            Assert.Equal(200.0 / 3, calc.PercentComplete(Plan(3, 2, 0)), 6);
        }

        [Fact]
        public void GradingOff_CappedAt100() {
            var calc = new CompletionCalculator(false, new CompletionSettings(100, 0));
            Assert.Equal(100, calc.PercentComplete(Plan(10, 15, 0)));
        }

        [Fact]
        public void GradingOff_ZeroAcquired_IsZero_EvenWithZeroDesired() {
            var calc = new CompletionCalculator(false, new CompletionSettings());
            Assert.Equal(0, calc.PercentComplete(Plan(0, 0, 0)));
        }

        [Fact]
        public void GradingOn_BelowDelayThreshold_IsProvisionalOnAcquired() {
            // delay 80%: 10/20 acquired = 50% < 80% => provisional, uses acquired.
            var calc = new CompletionCalculator(true, new CompletionSettings(125, 80));
            var p = Plan(20, 10, 2);
            Assert.True(calc.IsProvisional(p));
            Assert.Equal(50, calc.PercentComplete(p), 6);
        }

        [Fact]
        public void GradingOn_AtDelayThreshold_UsesAccepted() {
            var calc = new CompletionCalculator(true, new CompletionSettings(125, 80));
            var p = Plan(20, 16, 12); // 80% acquired: threshold reached
            Assert.False(calc.IsProvisional(p));
            Assert.Equal(60, calc.PercentComplete(p), 6);
        }

        [Fact]
        public void GradingOn_NoDelay_UsesAccepted() {
            var calc = new CompletionCalculator(true, new CompletionSettings(125, 0));
            Assert.Equal(25, calc.PercentComplete(Plan(20, 10, 5)), 6);
        }

        [Fact]
        public void TargetTotal_IsAverageOfPlanPercentages() {
            var calc = new CompletionCalculator(true, new CompletionSettings(125, 0));
            var plans = new[] { Plan(10, 10, 10), Plan(100, 0, 0) }; // 100% and 0%
            Assert.Equal(50, calc.PercentComplete(plans), 6);       // not 10/110
        }

        [Fact]
        public void TargetTotal_NoPlans_IsZero() {
            var calc = new CompletionCalculator(true, new CompletionSettings());
            Assert.Equal(0, calc.PercentComplete(new ExposurePlanRow[0]));
        }
    }
}
