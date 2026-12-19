using NINA.Core.Utility;
using OxyPlot;
using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>The Night Plan page. Builds the chart here because its colours come from NINA's live theme brushes.</summary>
    public partial class NightPlanView : UserControl {
        public sealed record LegendItem(string Name, Brush Brush);

        private readonly PageTabTitle tabTitle = new();
        private NightPlanViewModel vm;

        // Follow NINA's theme: a changed brush redraws the chart.
        private static DependencyProperty Themed(string name) =>
            DependencyProperty.Register(name, typeof(Brush), typeof(NightPlanView), new PropertyMetadata(null, (d, _) => ((NightPlanView)d).Draw()));
        private static readonly DependencyProperty TextBrushProperty = Themed("ChartTextBrush");
        private static readonly DependencyProperty BackBrushProperty = Themed("ChartBackBrush");
        private static readonly DependencyProperty EdgeBrushProperty = Themed("ChartEdgeBrush");
        private static readonly DependencyProperty WarnBrushProperty = Themed("ChartWarnBrush");

        /// <summary>Puts the tooltip popup a little right of and below the pointer, clear of it.</summary>
        public static readonly System.Windows.Data.IValueConverter Beside = new BesideConverter();

        private sealed class BesideConverter : System.Windows.Data.IValueConverter {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is double d ? d + 14 : 0.0;
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
        }

        /// <summary>A popup stays open after its chart drops the tooltip unless it is closed.</summary>
        private void TrackerPopup_Unloaded(object sender, RoutedEventArgs e) => ((System.Windows.Controls.Primitives.Popup)sender).IsOpen = false;

        public NightPlanView() {
            InitializeComponent();
            SetResourceReference(TextBrushProperty, "PrimaryBrush");
            SetResourceReference(BackBrushProperty, "BackgroundBrush");
            SetResourceReference(EdgeBrushProperty, "BorderBrush");
            SetResourceReference(WarnBrushProperty, "NotificationWarningBrush");

            // Fixed views: hover for details. The wheel keeps scrolling NINA's page.
            var controller = new PlotController();
            controller.UnbindAll();
            controller.BindMouseEnter(PlotCommands.HoverTrack);
            Chart.Controller = controller;
            Chart.PreviewMouseWheel += OnWheel;
            GapList.PreviewMouseWheel += OnWheel;

            // Click a row to open that night.
            var overview = new PlotController();
            overview.UnbindAll();
            overview.BindMouseEnter(PlotCommands.HoverTrack);
            Overview.Controller = overview;
            Overview.PreviewMouseWheel += OnWheel;
            Overview.PreviewMouseLeftButtonDown += Overview_Click;

            DataContextChanged += (_, e) => Attach(IsLoaded ? e.NewValue as NightPlanViewModel : null);
            Loaded += (_, _) => Attach(DataContext as NightPlanViewModel);
            Loaded += (_, _) => tabTitle.Apply(this);
            Unloaded += (_, _) => tabTitle.Restore();
            Unloaded += (_, _) => Attach(null); // the view model outlives the page
        }

        private void Attach(NightPlanViewModel next) {
            if (ReferenceEquals(vm, next)) { return; }
            if (vm != null) { vm.PropertyChanged -= OnViewModelChanged; }
            vm = next;
            if (vm == null) { return; }
            vm.PropertyChanged += OnViewModelChanged;
            vm.Activate();
            Draw();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(NightPlanViewModel.Plan) or nameof(NightPlanViewModel.ShowMoon)) { Draw(); }
        }

        private void Draw() {
            if (vm?.Plan is not { } plan) { return; }
            try {
                OxyColor Themed(DependencyProperty p, OxyColor fallback) =>
                    GetValue(p) is SolidColorBrush b ? OxyColor.FromArgb(b.Color.A, b.Color.R, b.Color.G, b.Color.B) : fallback;
                var colors = new ChartColors(Themed(TextBrushProperty, OxyColors.White), Themed(BackBrushProperty, OxyColors.Black),
                                             Themed(EdgeBrushProperty, OxyColors.Gray), Themed(WarnBrushProperty, OxyColors.Orange));
                if (vm.HasRange) {
                    Overview.Height = NightPlanChart.OverviewTop + NightPlanChart.OverviewBottom + NightPlanChart.OverviewRow * vm.Nights.Count;
                    NightList.Margin = GapColumn.Margin = new Thickness(0, NightPlanChart.OverviewTop, 0, NightPlanChart.OverviewBottom);
                    Overview.Model = NightPlanChart.BuildOverview(vm.Nights, plan, colors);
                    TargetLegend.ItemsSource = NightPlanChart.TargetColors(vm.Nights).Select(t => Item(t.Lane, t.Color, 1))
                        .Append(GapItem(colors.Text)).ToList();
                }
                Chart.Height = NightPlanChart.Height(plan, vm.ShowMoon);
                Chart.Model = NightPlanChart.Build(plan, colors, DateTime.Now, vm.ShowMoon);
                Legend.ItemsSource = NightPlanChart.Filters(plan).Select(f => Item(f, FilterColors.For(f), 1))
                    .Append(GapItem(colors.Text))
                    .Concat(plan.Altitudes.Count == 0 ? Array.Empty<LegendItem>() : new[] { Item("Target altitude", colors.Text, 0.5), Item("Within project's altitude limits", NightPlanChart.AllowedColor(colors), 1) })
                    .Concat(plan.Moon == null || !vm.ShowMoon ? Array.Empty<LegendItem>() : new[] { Item("Moon altitude", NightPlanChart.MoonColor(colors), 0.5) }).ToList();
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: NightPlan: could not draw the chart: {ex}");
            }
        }

        private static LegendItem Item(string name, OxyColor c, double opacity) {
            var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)) { Opacity = opacity };
            brush.Freeze();
            return new LegendItem(name, brush);
        }

        /// <summary>A hatched swatch, as the gaps are drawn.</summary>
        private static LegendItem GapItem(OxyColor c) {
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(150, c.R, c.G, c.B)), 1);
            var brush = new DrawingBrush(new GeometryDrawing(null, pen, Geometry.Parse("M0,5 L5,0 M0,10 L10,0 M5,10 L10,5"))) { Stretch = Stretch.Fill };
            brush.Freeze();
            return new LegendItem("Gap", brush);
        }

        private void Overview_Click(object sender, MouseButtonEventArgs e) {
            if (vm == null || Overview.ActualModel?.Axes.FirstOrDefault(a => a.Key == "lane") is not { } axis) { return; }
            int row = (int)Math.Round(axis.InverseTransform(e.GetPosition(Overview).Y));
            if (row >= 0 && row < vm.Nights.Count) { vm.Plan = vm.Nights[row]; }
        }

        /// <summary>Passes a plain wheel turn on to the page, which the chart and list would otherwise swallow.</summary>
        private void OnWheel(object sender, MouseWheelEventArgs e) {
            e.Handled = true;
            RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
        }
    }
}
