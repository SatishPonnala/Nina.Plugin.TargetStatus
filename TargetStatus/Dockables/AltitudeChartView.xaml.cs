using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Dockables {

    public partial class AltitudeChartView : UserControl {
        private AltitudeChartVM vm;

        // Follow NINA's theme: a changed brush redraws the chart.
        private static DependencyProperty Themed(string name) =>
            DependencyProperty.Register(name, typeof(Brush), typeof(AltitudeChartView), new PropertyMetadata(null, (d, _) => ((AltitudeChartView)d).Draw()));
        private static readonly DependencyProperty TextBrushProperty = Themed("ChartTextBrush");
        private static readonly DependencyProperty BackBrushProperty = Themed("ChartBackBrush");
        private static readonly DependencyProperty EdgeBrushProperty = Themed("ChartEdgeBrush");
        private static readonly DependencyProperty WarnBrushProperty = Themed("ChartWarnBrush");

        /// <summary>Puts the tooltip popup a little right of and below the pointer.</summary>
        public static readonly IValueConverter Beside = new BesideConverter();

        /// <summary>The tracker's lines run from the hovered point to the left axis and down to the time axis.</summary>
        public static readonly IValueConverter DropLines = new DropLinesConverter();

        private sealed class BesideConverter : IValueConverter {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is double d ? d + 14 : 0.0;
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
        }

        private sealed class DropLinesConverter : IValueConverter {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
                // Never infinite: OxyPlot's tracker can't draw lines without an end.
                if (value is not TrackerHitResult hit) { return new OxyRect(0, 0, 0, 0); }
                if ((hit.PlotModel ?? hit.Series?.PlotModel) is not { } model) { return new OxyRect(hit.Position.X, hit.Position.Y, 0, 0); }
                var area = model.PlotArea;
                return new OxyRect(area.Left, hit.Position.Y, Math.Max(0, hit.Position.X - area.Left), Math.Max(0, area.Bottom - hit.Position.Y));
            }
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
        }

        private void TrackerPopup_Unloaded(object sender, RoutedEventArgs e) => ((System.Windows.Controls.Primitives.Popup)sender).IsOpen = false;

        public AltitudeChartView() {
            InitializeComponent();
            SetResourceReference(TextBrushProperty, "PrimaryBrush");
            SetResourceReference(BackBrushProperty, "BackgroundBrush");
            SetResourceReference(EdgeBrushProperty, "BorderBrush");
            SetResourceReference(WarnBrushProperty, "NotificationWarningBrush");

            // Hover for details; no zoom or pan.
            var controller = new PlotController();
            controller.UnbindAll();
            controller.BindMouseEnter(PlotCommands.HoverTrack);
            Chart.Controller = controller;

            DataContextChanged += (_, e) => Attach(IsLoaded ? e.NewValue as AltitudeChartVM : null);
            Loaded += (_, _) => Attach(DataContext as AltitudeChartVM);
            Unloaded += (_, _) => Attach(null);
        }

        private void Attach(AltitudeChartVM next) {
            if (ReferenceEquals(vm, next)) { return; }
            if (vm != null) { vm.PropertyChanged -= OnViewModelChanged; }
            vm = next;
            if (vm != null) { vm.PropertyChanged += OnViewModelChanged; }
            Draw();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(AltitudeChartVM.Night) or nameof(AltitudeChartVM.ShowMoon) or nameof(AltitudeChartVM.Now)) { Draw(); }
        }

        private void Draw() {
            if (Chart == null) { return; }
            if (vm?.Night is not { } night) {
                Chart.Model = null;
                return;
            }
            try {
                OxyColor Color(DependencyProperty p, OxyColor fallback) =>
                    GetValue(p) is SolidColorBrush b ? OxyColor.FromArgb(b.Color.A, b.Color.R, b.Color.G, b.Color.B) : fallback;
                var colors = new ChartColors(Color(TextBrushProperty, OxyColors.White), Color(BackBrushProperty, OxyColors.Black),
                                             Color(EdgeBrushProperty, OxyColors.Gray), Color(WarnBrushProperty, OxyColors.Orange));
                Chart.Model = AltitudeChart.Build(night, colors, vm.ShowMoon, vm.Now);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: Altitude: could not draw the chart: {ex}");
            }
        }
    }
}
