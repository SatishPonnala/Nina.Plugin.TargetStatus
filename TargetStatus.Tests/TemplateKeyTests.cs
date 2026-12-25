using Nina.Plugin.TargetStatus.Dockables;
using System;
using System.Threading;
using System.Windows;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    /// <summary>
    /// NINA's PaneTemplateSelector (NINA/Utility/PaneTemplateSelector.cs) finds a plugin panel's template with
    /// exactly <c>item.GetType().FullName + "_Dockable"</c>. A panel whose key doesn't match shows its type name instead.
    /// </summary>
    public class TemplateKeyTests {

        [Theory]
        [InlineData(typeof(TargetStatusVM))]
        [InlineData(typeof(SessionChartVM))]
        public void PanelTemplate_IsKeyedTheWayNinaLooksItUp(Type viewModel) {
            Exception failure = null;
            bool found = false;
            var thread = new Thread(() => {
                try {
                    var all = new ResourceDictionary();
                    all.MergedDictionaries.Add(new TargetStatusTemplate());
                    all.MergedDictionaries.Add(new SequenceStatusTemplate());
                    all.MergedDictionaries.Add(new SessionChartTemplate());
                    found = all.Contains(viewModel.FullName + "_Dockable") && all[viewModel.FullName + "_Dockable"] is DataTemplate;
                } catch (Exception ex) {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            Assert.Null(failure);
            Assert.True(found, $"No DataTemplate keyed \"{viewModel.FullName}_Dockable\"");
        }

        /// <summary>
        /// NINA's MiniSequencerDataTemplateSelector looks up <c>FullName + "_Mini"</c>; TS's container type is
        /// NINA.Plugin.TargetScheduler.Sequencer.TargetSchedulerContainer.
        /// </summary>
        [Fact]
        public void TargetSchedulerContainer_MiniTemplate_IsKeyedTheWayNinaLooksItUp() {
            Exception failure = null;
            bool found = false;
            var thread = new Thread(() => {
                try {
                    var dict = new SequenceStatusTemplate();
                    const string key = "NINA.Plugin.TargetScheduler.Sequencer.TargetSchedulerContainer_Mini";
                    found = dict.Contains(key) && dict[key] is DataTemplate;
                } catch (Exception ex) {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            Assert.Null(failure);
            Assert.True(found);
        }
    }
}
