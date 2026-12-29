using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>A month of moon phases, and under it the moon and sun times of the day under the pointer, or the chosen one. Shown in a popup.</summary>
    public partial class MoonCalendarView : UserControl {
        public MoonCalendarView() { InitializeComponent(); }

        private void Day_MouseEnter(object sender, MouseEventArgs e) => Hover((sender as FrameworkElement)?.DataContext as MoonDay);

        // Off the whole month, not each day, so the lines don't flash back between two days.
        private void Days_MouseLeave(object sender, MouseEventArgs e) => Hover(null);

        private void Hover(MoonDay day) => _ = (DataContext as MoonCalendarViewModel)?.HoverAsync(day);
    }
}
