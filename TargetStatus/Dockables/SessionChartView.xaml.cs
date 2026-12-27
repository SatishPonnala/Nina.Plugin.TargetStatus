using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Session;
using OxyPlot;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Dockables {

    public partial class SessionChartView : UserControl {
        public sealed record LegendItem(string Name, Brush Brush);

        private ISessionChartModel vm;

        // Follow NINA's theme: a changed brush redraws the chart.
        private static DependencyProperty Themed(string name) =>
            DependencyProperty.Register(name, typeof(Brush), typeof(SessionChartView), new PropertyMetadata(null, (d, _) => ((SessionChartView)d).Draw()));
        private static readonly DependencyProperty TextBrushProperty = Themed("ChartTextBrush");
        private static readonly DependencyProperty BackBrushProperty = Themed("ChartBackBrush");
        private static readonly DependencyProperty EdgeBrushProperty = Themed("ChartEdgeBrush");
        private static readonly DependencyProperty WarnBrushProperty = Themed("ChartWarnBrush");

        /// <summary>Visible when the bound text isn't empty.</summary>
        public static readonly System.Windows.Data.IValueConverter NotEmpty = new NotEmptyConverter();

        private sealed class NotEmptyConverter : System.Windows.Data.IValueConverter {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
        }

        /// <summary>The live stack of the hovered bar, for its tooltip; null when it has none.</summary>
        public static readonly System.Windows.Data.IValueConverter StackPicture = new StackPictureConverter();

        private sealed class StackPictureConverter : System.Windows.Data.IValueConverter {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                value is TrackerHitResult { Item: StackKey key } ? LiveStackImages.Current?.Find(key)?.Picture : null;
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
        }

        /// <summary>The live stack under the pointer, if any.</summary>
        private Session.StackPicture StackAt(Point at) {
            if (Chart.ActualModel is not { } model || LiveStackImages.Current is not { } stacks) { return null; }
            var point = new ScreenPoint(at.X, at.Y);
            foreach (var series in model.Series.OfType<NightPlanChart.BlockSeries>()) {
                if (series.GetNearestPoint(point, false)?.Item is StackKey key) { return stacks.Find(key); }
            }
            return null;
        }

        private void TrackerPopup_Unloaded(object sender, RoutedEventArgs e) => ((System.Windows.Controls.Primitives.Popup)sender).IsOpen = false;

        public SessionChartView() {
            InitializeComponent();
            SetResourceReference(TextBrushProperty, "PrimaryBrush");
            SetResourceReference(BackBrushProperty, "BackgroundBrush");
            SetResourceReference(EdgeBrushProperty, "BorderBrush");
            SetResourceReference(WarnBrushProperty, "NotificationWarningBrush");

            // Hover for details. Zoom and pan the time, as in a trading chart: the wheel zooms around the pointer, a drag pans,
            // Shift+drag draws a box to zoom to, a double-click (or Reset zoom) shows the whole night again. Shift+wheel scrolls the lanes.
            var controller = new PlotController();
            controller.UnbindAll();
            controller.BindMouseEnter(PlotCommands.HoverTrack);
            controller.BindMouseWheel(PlotCommands.ZoomWheel);
            controller.BindMouseDown(OxyMouseButton.Left, PlotCommands.PanAt);
            controller.BindMouseDown(OxyMouseButton.Left, OxyModifierKeys.Shift, PlotCommands.ZoomRectangle);
            controller.BindMouseDown(OxyMouseButton.Left, OxyModifierKeys.None, 2, new DelegatePlotCommand<OxyMouseDownEventArgs>((_, _, e) => {
                e.Handled = true;
                ResetZoom();
            }));
            Chart.Controller = controller;
            Chart.PreviewMouseWheel += (_, e) => {
                if (Keyboard.Modifiers != ModifierKeys.Shift) { return; }
                e.Handled = true;
                if (LaneBar.Maximum > 0) { LaneBar.Value = Math.Clamp(LaneBar.Value - e.Delta / 120.0, 0, LaneBar.Maximum); }
                else { Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta / 3.0); }
            };
            LaneBar.ValueChanged += (_, e) => ScrollLanes(e.NewValue);
            // Previewed: the chart may keep the mouse's moves to itself while it shows a tooltip or pans.
            Chart.PreviewMouseMove += (_, e) => {
                var at = e.GetPosition(Chart);
                ShowPointer(Altitudes.AltitudeSkyChart.TimeAt(Chart.ActualModel, at.X, at.Y));
            };
            Chart.AddHandler(MouseLeaveEvent, new MouseEventHandler((_, _) => ShowPointer(null)), handledEventsToo: true);
            zoomSettled.Tick += (_, _) => {
                // Redraw once the zoom settles (bar names and time steps for the new stretch), never in the middle of a drag.
                if (Mouse.LeftButton == MouseButtonState.Pressed) { return; }
                zoomSettled.Stop();
                Draw();
            };
            ResetZoomButton.Click += (_, _) => ResetZoom();
            Scroller.SizeChanged += (_, e) => { if (e.HeightChanged) { Draw(); } };
            Legend.SizeChanged += (_, e) => { if (e.HeightChanged) { Draw(); } };
            // A frame with a live stack: a hand over it, and a click shows the stack in the image panel.
            Chart.MouseMove += (_, e) => {
                if (drag != Edge.None) { return; }
                Chart.Cursor = LiveStackImages.Opener != null && StackAt(e.GetPosition(Chart)) != null ? Cursors.Hand : null;
            };
            // A click, not a drag: the chart takes the button for panning, so watch it on the way down and up.
            Chart.PreviewMouseLeftButtonDown += (_, e) => pressedAt = e.GetPosition(Chart);
            Chart.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) => {
                var at = e.GetPosition(Chart);
                bool click = pressedAt is { } down && (at - down).Length < 4 && Keyboard.Modifiers == ModifierKeys.None;
                pressedAt = null;
                if (!click) { return; }
                try {
                    if (StackAt(at) is { } stack && LiveStackImages.Opener is { } open) { open(stack); e.Handled = true; }
                } catch (Exception ex) {
                    Logger.Warning($"TargetStatus: Session: could not show the live stack: {ex.Message}");
                }
            }), handledEventsToo: true);

            // The splitters: a grip on the edge between the lanes and the strips, and one between the HFR and humidity strips.
            stripsGrip = MakeGrip(Edge.Strips, "Drag to resize the strips below");
            betweenGrip = MakeGrip(Edge.Between, "Drag to share the room between the HFR and humidity strips");

            DataContextChanged += (_, e) => Attach(IsLoaded ? e.NewValue as ISessionChartModel : null);
            Loaded += (_, _) => Attach(DataContext as ISessionChartModel);
            Unloaded += (_, _) => Attach(null);
        }

        private void Attach(ISessionChartModel next) {
            if (ReferenceEquals(vm, next)) { return; }
            if (vm != null) { vm.PropertyChanged -= OnViewModelChanged; }
            vm = next;
            if (vm != null) {
                vm.PropertyChanged += OnViewModelChanged;
                vm.Rebuild();
            }
            Draw();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(ISessionChartModel.Night) or nameof(ISessionChartModel.ShowPlan) or nameof(ISessionChartModel.ShowHfr) or nameof(ISessionChartModel.ShowMoon)
                                or nameof(ISessionChartModel.ShowHumidity) or nameof(ISessionChartModel.Settings)) {
                if (drag == Edge.None) { Draw(); }
            }
        }

        private void Draw() {
            if (Chart == null) { return; }
            if (vm?.Night is not { } night) {
                Chart.Model = null;
                Legend.ItemsSource = null;
                return;
            }
            try {
                OxyColor Color(DependencyProperty p, OxyColor fallback) =>
                    GetValue(p) is SolidColorBrush b ? OxyColor.FromArgb(b.Color.A, b.Color.R, b.Color.G, b.Color.B) : fallback;
                var colors = new ChartColors(Color(TextBrushProperty, OxyColors.White), Color(BackBrushProperty, OxyColors.Black),
                                             Color(EdgeBrushProperty, OxyColors.Gray), Color(WarnBrushProperty, OxyColors.Orange));
                // Fill the panel above the legend, but no taller than the lanes need; the lanes scroll rather than squeeze.
                double room = Scroller.ActualHeight > 0 ? Scroller.ActualHeight - 8 - Math.Max(Legend.ActualHeight, 22) : 0;
                var (hfrPixels, rhPixels) = StripPixels();
                double height = drag != Edge.None ? dragHeight
                    : Math.Max(Math.Min(room, SessionChart.MaxHeight(night, vm.ShowHfr, vm.ShowHumidity, hfrPixels, rhPixels)),
                               SessionChart.SmallestHeight(night, vm.ShowHfr, vm.ShowHumidity, hfrPixels, rhPixels));
                Chart.Height = height;
                // A zoom belongs to its night: another night starts whole.
                if (zoomNight != night.Night) { zoom = null; laneScroll = 0; zoomNight = night.Night; }
                laneView = SessionChart.LaneView(night, height, vm.ShowHfr, vm.ShowHumidity, hfrPixels, rhPixels);
                UpdateLaneBar();
                var model = SessionChart.Build(night, colors, vm.ShowPlan, vm.ShowHfr, height, vm.ShowMoon, vm.ShowHumidity, hfrPixels, rhPixels, zoom, laneScroll);
#pragma warning disable CS0618 // AxisChanged: still OxyPlot 2.2's way to hear of a zoom or pan
                if (model.Axes.FirstOrDefault(a => a.Key == "time") is { } time) { time.AxisChanged += OnZoomed; }
#pragma warning restore CS0618
                Chart.Model = model;
                ResetZoomButton.Visibility = zoom != null ? Visibility.Visible : Visibility.Collapsed;
                PlaceGripsWhenDrawn();
                Legend.ItemsSource = LegendFor(night, colors, vm.ShowPlan, vm.ShowMoon, vm.ShowHumidity);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: Session: could not draw the chart: {ex}");
            }
        }

        // ---- Lanes and pointer --------------------------------------------------------------------------------------------

        /// <summary>How far the lanes are scrolled down, in lanes. Kept while the chart refreshes.</summary>
        private double laneScroll;
        private (double Visible, double All) laneView = (1, 1);
        private DateTime? pointer;

        /// <summary>The bar beside the lanes, shown when they don't all fit.</summary>
        private void UpdateLaneBar() {
            double most = Math.Max(0, laneView.All - laneView.Visible);
            double scroll = laneScroll = Math.Clamp(laneScroll, 0, most);
            LaneBar.Maximum = most;
            LaneBar.ViewportSize = LaneBar.LargeChange = laneView.Visible;
            LaneBar.Value = scroll;
            LaneBar.Visibility = most > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ScrollLanes(double to) {
            if (to == laneScroll) { return; }
            laneScroll = to;
            if (Chart.ActualModel?.Axes.FirstOrDefault(a => a.Key == "lane") is not { } axis) { return; }
            (axis.Minimum, axis.Maximum) = SessionChart.LaneRange(laneView, to);
            Chart.HideTracker();
            Chart.InvalidatePlot(false);
        }

        /// <summary>Puts the pointer line and its time on the chart, or hides them for null (the simulator uses it too).</summary>
        public void ShowPointer(DateTime? time) {
            pointer = time;
            PlacePointer();
        }

        private void PlacePointer() {
            var model = Chart.ActualModel;
            double? x = pointer is { } t ? Altitudes.AltitudeSkyChart.XAt(model, t) : null;
            bool shown = x >= model?.PlotArea.Left - 0.5 && x <= model.PlotArea.Right + 0.5; // zoomed, it may be off the chart
            PointerLine.Visibility = PointerTime.Visibility = shown ? Visibility.Visible : Visibility.Hidden;
            if (!shown) { return; }
            Canvas.SetLeft(PointerLine, x.Value - 0.5);
            Canvas.SetTop(PointerLine, model.PlotArea.Top);
            PointerLine.Height = model.PlotArea.Height;
            ((TextBlock)PointerTime.Child).Text = $"{pointer:HH:mm}";
            Canvas.SetLeft(PointerTime, x.Value - PointerTime.Width / 2);
            Canvas.SetTop(PointerTime, model.PlotArea.Bottom + 3);
        }

        // ---- Zoom ---------------------------------------------------------------------------------------------------------

        /// <summary>The stretch of the night zoomed to; null: all of it. Kept while the chart refreshes.</summary>
        private (DateTime From, DateTime To)? zoom;
        private DateTime zoomNight;
        private Point? pressedAt;
        private readonly System.Windows.Threading.DispatcherTimer zoomSettled = new() { Interval = TimeSpan.FromMilliseconds(250) };

        private void OnZoomed(object sender, OxyPlot.Axes.AxisChangedEventArgs e) {
            if (sender is not OxyPlot.Axes.Axis axis || vm?.Night is not { } night) { return; }
            var from = OxyPlot.Axes.DateTimeAxis.ToDateTime(axis.ActualMinimum, TimeSpan.FromSeconds(1));
            var to = OxyPlot.Axes.DateTimeAxis.ToDateTime(axis.ActualMaximum, TimeSpan.FromSeconds(1));
            // Back to (nearly) the whole night: not zoomed.
            zoom = (to - from).TotalSeconds >= (night.To - night.From).TotalSeconds - 60 ? null : (from, to);
            ResetZoomButton.Visibility = zoom != null ? Visibility.Visible : Visibility.Collapsed;
            zoomSettled.Stop();
            zoomSettled.Start();
        }

        /// <summary>Zooms to a stretch of the night shown, as the wheel or a box would (the simulator uses it).</summary>
        public void ZoomTo(DateTime from, DateTime to) {
            if (vm?.Night is not { } night) { return; }
            zoomNight = night.Night;
            zoom = SessionChart.View(night.From, night.To, (from, to));
            Draw();
        }

        private void ResetZoom() {
            zoomSettled.Stop();
            if (zoom == null) { return; }
            zoom = null;
            Draw();
        }

        // ---- Splitters ----------------------------------------------------------------------------------------------------

        private enum Edge { None, Strips, Between }
        /// <summary>The strips' heights while the panel is open (and while dragging); saved to the settings when a drag ends.</summary>
        private double? hfrPixels, rhPixels;
        private Edge drag = Edge.None;
        private double dragFromY, dragHfr, dragRh, dragScale, dragHeight;

        private (double Hfr, double Rh) StripPixels() =>
            (hfrPixels ?? vm?.Settings?.HfrStripPixels ?? SessionChart.HfrPixels, rhPixels ?? vm?.Settings?.HumidityStripPixels ?? SessionChart.HumidityPixels);

        /// <summary>The top edge of a strip's axis on screen, or null when it isn't drawn.</summary>
        private double? TopOf(string key) {
            var axis = Chart.ActualModel?.Axes.FirstOrDefault(a => a.Key == key);
            if (axis == null || Chart.ActualModel.PlotArea.Height <= 0) { return null; }
            return axis.Transform(axis.ActualMaximum);
        }

        /// <summary>The edges that can be dragged: above the strips, and between the HFR and humidity strips.</summary>
        private (double? Strips, double? Between) Edges() {
            double? hfr = TopOf("hfr"), rh = TopOf("rh");
            return (hfr ?? rh, hfr != null ? rh : null);
        }

        private Border stripsGrip, betweenGrip;

        /// <summary>A splitter bar: only it shows the resize cursor and starts a drag.</summary>
        private Border MakeGrip(Edge edge, string tip) {
            var bar = new Border { Width = 52, Height = 7, CornerRadius = new CornerRadius(3.5), BorderThickness = new Thickness(1), Opacity = 0.9 };
            bar.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
            bar.SetResourceReference(Border.BorderBrushProperty, "PrimaryBrush");
            var dots = new TextBlock { Text = "• • •", FontSize = 7, LineHeight = 7, Margin = new Thickness(0, -2, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = System.Windows.VerticalAlignment.Center };
            dots.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
            bar.Child = dots;
            // A little taller than the bar to be easy to catch; transparent, so it still hit-tests.
            var grip = new Border { Width = 60, Height = 13, Background = Brushes.Transparent, Cursor = Cursors.SizeNS, ToolTip = tip, Child = bar, Visibility = Visibility.Collapsed, Tag = edge };
            grip.MouseLeftButtonDown += OnSplitterDown;
            grip.MouseMove += OnSplitterMove;
            grip.MouseLeftButtonUp += OnSplitterUp;
            grip.LostMouseCapture += (_, _) => EndDrag(save: true);
            Grips.Children.Add(grip);
            return grip;
        }

        private void OnSplitterDown(object sender, MouseButtonEventArgs e) {
            if (vm?.Night == null || Chart.ActualModel is not { } model || sender is not Border { Tag: Edge edge } grip) { return; }
            (dragHfr, dragRh) = StripPixels();
            // Pixels in the plot area to the pixels the strips are set in (the axes' titles and margins take the rest).
            dragScale = Math.Max(Chart.Height - SessionChart.Chrome, 1) / Math.Max(model.PlotArea.Height, 1);
            dragFromY = e.GetPosition(Chart).Y;
            drag = edge;
            // The chart keeps its height while dragging: the lanes give or take the room, so the edge stays under the mouse.
            dragHeight = Chart.Height;
            Chart.HideTracker();
            if (!grip.CaptureMouse()) { drag = Edge.None; return; }
            e.Handled = true;
        }

        private void OnSplitterMove(object sender, MouseEventArgs e) {
            if (drag == Edge.None) { return; }
            // The button was let go where we didn't hear it: the drag is over, moving the mouse no longer resizes.
            if (e.LeftButton != MouseButtonState.Pressed) {
                ((UIElement)sender).ReleaseMouseCapture();
                EndDrag(save: true);
                return;
            }
            e.Handled = true;
            var p = e.GetPosition(Chart);
            double dy = (p.Y - dragFromY) * dragScale;
            double min = ConditionsSettings.MinStripPixels, max = ConditionsSettings.MaxStripPixels;
            double hfr = dragHfr, rh = dragRh;
            bool hfrShown = TopOf("hfr") != null;
            if (drag == Edge.Between) {
                // Down grows the HFR strip above and shrinks the humidity strip below, together.
                double total = dragHfr + dragRh;
                hfr = Math.Clamp(dragHfr + dy, min, Math.Min(max, total - min));
                rh = total - hfr;
            } else {
                // No further than the strips' share of the chart: what is saved is what is shown.
                double room = SessionChart.MaxStripShare * Math.Max(dragHeight - SessionChart.Chrome, 1);
                if (hfrShown) {
                    hfr = Math.Clamp(dragHfr - dy, min, Math.Max(min, Math.Min(max, room - (TopOf("rh") != null ? dragRh : 0))));
                } else {
                    rh = Math.Clamp(dragRh - dy, min, Math.Max(min, Math.Min(max, room)));
                }
            }
            var (oldHfr, oldRh) = StripPixels();
            if (Math.Abs(hfr - oldHfr) < 1 && Math.Abs(rh - oldRh) < 1) { return; }
            hfrPixels = hfr;
            rhPixels = rh;
            Draw();
        }

        private void OnSplitterUp(object sender, MouseButtonEventArgs e) {
            if (drag == Edge.None) { return; }
            e.Handled = true;
            ((UIElement)sender).ReleaseMouseCapture();
            EndDrag(save: true);
        }

        private void EndDrag(bool save) {
            if (drag == Edge.None) { return; }
            drag = Edge.None;
            foreach (var g in new[] { stripsGrip, betweenGrip }) { if (g.IsMouseCaptured) { g.ReleaseMouseCapture(); } }
            if (save && vm?.Settings is { } settings) {
                try {
                    if (hfrPixels is double h) { settings.HfrStripPixels = h; }
                    if (rhPixels is double r) { settings.HumidityStripPixels = r; }
                    hfrPixels = rhPixels = null;
                } catch (Exception ex) { Logger.Warning($"TargetStatus: Session: could not save the strips' heights: {ex.Message}"); }
            }
            // The chart may now fit the panel differently.
            Dispatcher.BeginInvoke(new Action(Draw));
        }

        /// <summary>Puts each grip on its edge once the chart has drawn (its axes only know where they are then).</summary>
        private void PlaceGripsWhenDrawn() {
            int frames = 0;
            void OnFrame(object s, EventArgs e) {
                if (Chart.ActualModel?.PlotArea.Height > 0 || ++frames > 10) {
                    CompositionTarget.Rendering -= OnFrame;
                    PlaceGrips();
                }
            }
            CompositionTarget.Rendering += OnFrame;
        }

        private void PlaceGrips() {
            var model = Chart.ActualModel;
            bool drawn = model != null && model.PlotArea.Height > 0;
            var (strips, between) = drawn ? Edges() : (null, null);
            void Place(Border grip, double? y) {
                if (y is not double at) { grip.Visibility = Visibility.Collapsed; return; }
                // Moved, not recreated: a grip being dragged keeps the mouse.
                Canvas.SetLeft(grip, model.PlotArea.Left + model.PlotArea.Width / 2 - grip.Width / 2);
                Canvas.SetTop(grip, at - grip.Height / 2);
                grip.Visibility = Visibility.Visible;
            }
            Place(stripsGrip, strips);
            Place(betweenGrip, between);
            // The scroll bar runs beside the lanes only.
            if (drawn && model.Axes.FirstOrDefault(a => a.Key == "lane") is { } lanes) {
                double top = Math.Min(lanes.ScreenMin.Y, lanes.ScreenMax.Y);
                LaneBar.Margin = new Thickness(2, top, 0, 0);
                LaneBar.Height = Math.Max(0, Math.Max(lanes.ScreenMin.Y, lanes.ScreenMax.Y) - top);
            }
            PlacePointer();
        }

        private static List<LegendItem> LegendFor(SessionNight night, ChartColors colors, bool showPlan, bool showMoon, bool showHumidity) {
            var items = night.Filters.Select(f => Item(f, FilterColors.For(f), 1))
                .Concat(night.Kinds.Select(k => Item(ActivityClassifier.Name(k), SessionChart.ActivityColor(k), 1)))
                .Append(Hatched("Not imaging", colors.Text)).ToList();
            if (night.Unsafe.Count > 0 || night.Idle.Any(i => i.Kind == ActivityKind.Unsafe)) { items.Add(Hatched("Unsafe", colors.Warning)); }
            if (showPlan && (night.Plan.Count > 0 || night.PastPlan.Count > 0)) { items.Add(Item("Planned (faint; thin line: plan for time past)", colors.Text, 0.35)); }
            if (showMoon && night.Moon != null) { items.Add(Item("Moon altitude", NightPlanChart.MoonColor(colors), 0.5)); }
            if (showHumidity && SessionChart.HasHumidity(night)) {
                for (int i = 0; i < night.Humidity.Count; i++) {
                    items.Add(Item($"Humidity · {night.Humidity[i].Label}", SessionChart.HumidityColor(night.Humidity[i].Source, i), 1));
                }
            }
            return items;
        }

        private static LegendItem Item(string name, OxyColor c, double opacity) {
            var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)) { Opacity = opacity };
            brush.Freeze();
            return new LegendItem(name, brush);
        }

        /// <summary>A hatched swatch, as gaps are drawn.</summary>
        private static LegendItem Hatched(string name, OxyColor c) {
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(170, c.R, c.G, c.B)), 1);
            var brush = new DrawingBrush(new GeometryDrawing(null, pen, Geometry.Parse("M0,5 L5,0 M0,10 L10,0 M5,10 L10,5"))) { Stretch = Stretch.Fill };
            brush.Freeze();
            return new LegendItem(name, brush);
        }
    }
}
