using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Altitudes {

    /// <summary>The Target Altitudes tab. Builds the charts here because their colours come from NINA's live theme brushes.</summary>
    public partial class AltitudeSkyView : UserControl {
        public sealed record LegendItem(string Name, Brush Brush);

        private readonly PageTabTitle tabTitle = new();
        private AltitudeSkyViewModel vm;

        // Follow NINA's theme: a changed brush redraws the charts.
        private static DependencyProperty Themed(string name) =>
            DependencyProperty.Register(name, typeof(Brush), typeof(AltitudeSkyView), new PropertyMetadata(null, (d, _) => ((AltitudeSkyView)d).Draw()));
        private static readonly DependencyProperty TextBrushProperty = Themed("ChartTextBrush");
        private static readonly DependencyProperty BackBrushProperty = Themed("ChartBackBrush");
        private static readonly DependencyProperty EdgeBrushProperty = Themed("ChartEdgeBrush");
        private static readonly DependencyProperty WarnBrushProperty = Themed("ChartWarnBrush");

        /// <summary>A pinned row's colour slot to its colour; transparent when not pinned.</summary>
        public static readonly System.Windows.Data.IValueConverter PinBrush = new PinBrushConverter();

        private sealed class PinBrushConverter : System.Windows.Data.IValueConverter {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
                if (value is not int slot || slot < 0) { return Brushes.Transparent; }
                var brush = new SolidColorBrush(Wpf(AltitudeSkyChart.PinColor(slot)));
                brush.Freeze();
                return brush;
            }
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
        }

        /// <summary>A filter's name to its colour, as on the Night Plan tab.</summary>
        public static readonly System.Windows.Data.IValueConverter FilterBrush = new FilterBrushConverter();

        private sealed class FilterBrushConverter : System.Windows.Data.IValueConverter {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
                var brush = new SolidColorBrush(Wpf(FilterColors.For(value as string)));
                brush.Freeze();
                return brush;
            }
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
        }

        private void TrackerPopup_Unloaded(object sender, RoutedEventArgs e) => ((System.Windows.Controls.Primitives.Popup)sender).IsOpen = false;

        public AltitudeSkyView() {
            InitializeComponent();
            SetResourceReference(TextBrushProperty, "PrimaryBrush");
            SetResourceReference(BackBrushProperty, "BackgroundBrush");
            SetResourceReference(EdgeBrushProperty, "BorderBrush");
            SetResourceReference(WarnBrushProperty, "NotificationWarningBrush");

            // Hover a curve for details, click it for the spotlight. The wheel keeps scrolling NINA's page.
            var controller = new PlotController();
            controller.UnbindAll();
            controller.BindMouseEnter(PlotCommands.HoverTrack);
            Chart.Controller = controller;
            Chart.PreviewMouseLeftButtonDown += Chart_Click;
            // One vertical line follows the pointer through both charts, which share the time axis.
            Chart.MouseMove += (_, e) => Track(Chart, e);
            Chart.MouseLeave += (_, _) => Track(null, null);
            Strip.MouseMove += (_, e) => Track(Strip, e);
            Strip.MouseLeave += (_, _) => Track(null, null);
            Chart.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1) { Draw(); } };

            var strip = new PlotController();
            strip.UnbindAll();
            Strip.Controller = strip;
            Strip.MouseMove += Strip_MouseMove;
            Strip.MouseLeave += (_, _) => { if (vm != null) { vm.Hovered = null; } };
            Strip.PreviewMouseLeftButtonDown += Strip_Click;
            foreach (var element in new UIElement[] { Chart, Strip, Names, Windows }) { element.PreviewMouseWheel += OnWheel; }
            // On the lists themselves, not through the item style: each click and hover finds its row from where it landed.
            foreach (var list in new[] { Names, Windows }) {
                list.PreviewMouseLeftButtonDown += Row_Click;
                list.MouseMove += Row_MouseMove;
            }

            DataContextChanged += (_, e) => Attach(IsLoaded ? e.NewValue as AltitudeSkyViewModel : null);
            Loaded += (_, _) => Attach(DataContext as AltitudeSkyViewModel);
            Loaded += (_, _) => tabTitle.Apply(this);
            Unloaded += (_, _) => tabTitle.Restore();
            Unloaded += (_, _) => Attach(null); // the view model outlives the page
        }

        private void Attach(AltitudeSkyViewModel next) {
            if (ReferenceEquals(vm, next)) { return; }
            if (vm != null) { vm.PropertyChanged -= OnViewModelChanged; }
            vm = next;
            if (vm == null) { return; }
            vm.PropertyChanged += OnViewModelChanged;
            vm.Activate();
            Draw();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(AltitudeSkyViewModel.Rows) or nameof(AltitudeSkyViewModel.Lines) or nameof(AltitudeSkyViewModel.Pinned) or nameof(AltitudeSkyViewModel.Hovered)
                               or nameof(AltitudeSkyViewModel.ShowMoon)) { Draw(); }
        }

        private ChartColors Colors() {
            OxyColor Color(DependencyProperty p, OxyColor fallback) =>
                GetValue(p) is SolidColorBrush b ? OxyColor.FromArgb(b.Color.A, b.Color.R, b.Color.G, b.Color.B) : fallback;
            return new ChartColors(Color(TextBrushProperty, OxyColors.White), Color(BackBrushProperty, OxyColors.Black),
                                   Color(EdgeBrushProperty, OxyColors.Gray), Color(WarnBrushProperty, OxyColors.Orange));
        }

        private void Draw() {
            if (Chart == null || vm?.Sky is not { } sky) { return; }
            try {
                var colors = Colors();
                var rows = vm.Rows;
                double width = Chart.ActualWidth > 0 ? Chart.ActualWidth : 700;
                Chart.Model = AltitudeSkyChart.BuildMain(sky, rows, vm.Hovered, colors, vm.ShowMoon, width, Chart.Height);
                var lines = vm.Lines;
                Strip.Height = AltitudeSkyChart.StripHeight(lines.Count);
                Strip.Model = AltitudeSkyChart.BuildStrip(sky, lines, vm.Hovered, colors);
                Names.SelectedItem = Windows.SelectedItem = vm.Hovered;
                Legend.ItemsSource = LegendItems(colors, vm.ShowMoon && sky.Moon != null, rows.Any(r => r.HasFilters));
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: Altitudes: could not draw the charts: {ex}");
            }
        }

        private static List<LegendItem> LegendItems(ChartColors colors, bool moon, bool filters) {
            var green = NightPlanChart.AllowedColor(colors);
            var items = new List<LegendItem> {
                new("Imaging window", Solid(green)),
                new("Pinned target", Solid(AltitudeSkyChart.PinColor(0), thin: true)),
                new("Other targets", Solid(colors.Text, 0.3, thin: true)),
                new("Inactive target", Dashed(green)),
                new("Window too short", Outline(green)),
            };
            if (filters) { items.Add(new("Filter window (+)", Solid(FilterColors.For("Ha")))); }
            if (moon) { items.Add(new("Moon", Dashed(NightPlanChart.MoonColor(colors)))); }
            return items;
        }

        private static Brush Solid(OxyColor c, double opacity = 1, bool thin = false) {
            Brush brush = thin
                ? new DrawingBrush(new GeometryDrawing(null, new Pen(new SolidColorBrush(Wpf(c)), 1.5), Geometry.Parse("M0,5 L18,5"))) { Stretch = Stretch.None }
                : new SolidColorBrush(Wpf(c));
            brush.Opacity = opacity;
            brush.Freeze();
            return brush;
        }

        private static Brush Dashed(OxyColor c) {
            var pen = new Pen(new SolidColorBrush(Wpf(c)), 2) { DashStyle = new DashStyle(new[] { 2.0, 1.5 }, 0) };
            var brush = new DrawingBrush(new GeometryDrawing(null, pen, Geometry.Parse("M0,5 L18,5"))) { Stretch = Stretch.None };
            brush.Freeze();
            return brush;
        }

        private static Brush Outline(OxyColor c) {
            var brush = new DrawingBrush(new GeometryDrawing(null, new Pen(new SolidColorBrush(Wpf(c)), 1), new RectangleGeometry(new Rect(0.5, 0.5, 17, 9)))) { Stretch = Stretch.None };
            brush.Freeze();
            return brush;
        }

        private static Color Wpf(OxyColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

        private AltitudeRow RowAtStrip(MouseEventArgs e) {
            if (vm == null) { return null; }
            var lines = vm.Lines;
            int i = AltitudeSkyChart.RowAt(Strip.ActualModel, e.GetPosition(Strip).Y, lines.Count);
            return i < 0 ? null : TargetOf(lines[i]);
        }

        /// <summary>Puts the pointer line at the time under the pointer in both charts, or hides it.</summary>
        private void Track(OxyPlot.Wpf.PlotView over, MouseEventArgs e) {
            DateTime? time = null;
            if (over != null) {
                var p = e.GetPosition(over);
                time = AltitudeSkyChart.TimeAt(over.ActualModel, p.X, p.Y);
            }
            AltitudeSkyChart.MoveCursor(Chart.ActualModel, time);
            AltitudeSkyChart.MoveCursor(Strip.ActualModel, time);
        }

        private void Strip_MouseMove(object sender, MouseEventArgs e) {
            if (vm != null) { vm.Hovered = RowAtStrip(e); }
        }

        private void Strip_Click(object sender, MouseButtonEventArgs e) => vm?.Toggle(RowAtStrip(e));

        /// <summary>A click on a curve pins its target, or unpins it.</summary>
        private void Chart_Click(object sender, MouseButtonEventArgs e) {
            if (vm == null || Chart.ActualModel is not { } model) { return; }
            var p = e.GetPosition(Chart);
            vm.Toggle(model.GetSeriesFromPoint(new ScreenPoint(p.X, p.Y), 10)?.Tag as AltitudeRow);
        }

        /// <summary>A line's target: itself, or the target a filter sub-row belongs to.</summary>
        private static AltitudeRow TargetOf(object line) => line switch { AltitudeRow r => r, FilterRow f => f.Parent, _ => null };

        /// <summary>The list row an event landed on, and its element, or null.</summary>
        private static ListBoxItem ItemOf(object sender, RoutedEventArgs e) =>
            sender is ListBox list && e.OriginalSource is DependencyObject d ? ItemsControl.ContainerFromElement(list, d) as ListBoxItem : null;

        private void Row_MouseMove(object sender, MouseEventArgs e) {
            if (vm != null && TargetOf(ItemOf(sender, e)?.DataContext) is { } row && vm.Hovered != row) { vm.Hovered = row; }
        }

        private void Rows_MouseLeave(object sender, MouseEventArgs e) {
            if (vm != null) { vm.Hovered = null; }
        }

        /// <summary>The list doesn't select on its own: a click pins the target, or unpins it.</summary>
        /// <remarks>The chevron opens or closes the target's filters instead.</remarks>
        private void Row_Click(object sender, MouseButtonEventArgs e) {
            var element = ItemOf(sender, e);
            if (vm == null || element == null || TargetOf(element.DataContext) is not { } row) { return; }
            e.Handled = true;
            for (var d = e.OriginalSource as DependencyObject; d != null && d != element; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d)) {
                if (d is FrameworkElement { Tag: "expand" }) { vm.ToggleExpanded(row); return; }
            }
            vm.Toggle(row);
        }

        /// <summary>Passes a plain wheel turn on to the page, which the charts and lists would otherwise swallow.</summary>
        private void OnWheel(object sender, MouseWheelEventArgs e) {
            e.Handled = true;
            RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
        }
    }
}
