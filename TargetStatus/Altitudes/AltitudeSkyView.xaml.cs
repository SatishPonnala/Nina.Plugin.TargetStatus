using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.MyTargets;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Altitudes {

    /// <summary>The Target Altitudes tab. Builds the charts here because their colours come from NINA's live theme brushes.</summary>
    public partial class AltitudeSkyView : UserControl {
        public sealed record LegendItem(string Name, Brush Brush);

        private readonly PageTabTitle tabTitle = new();
        private AltitudeSkyViewModel vm;
        private ScrollViewer page;   // NINA's, around the plugin's page
        private DateTime? pointer;   // the time under the pointer
        private PeakPress press;     // the mouse button is down on a peak dot or a row of the strip
        private bool drawnDrag;      // the charts show a dragged peak

        /// <summary>A press on a target's peak dot or its row in the strip: a click if released in place, a drag once it moves. The chart as it was then.</summary>
        private sealed record PeakPress(OxyPlot.Wpf.PlotView Over, AltitudeRow Row, double X, OxyRect Plot, TimeSpan Span) { public bool Dragging { get; set; } }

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
            // Previewed: the chart may keep the mouse's moves to itself while it shows a tooltip.
            Chart.PreviewMouseMove += Chart_MouseMove;
            Strip.PreviewMouseMove += (_, e) => { if (!Drag(e)) { PointAtStrip(e); } };
            foreach (var view in new[] { Chart, Strip }) {
                view.PreviewMouseLeftButtonUp += (_, e) => { if (press != null) { e.Handled = true; Release(click: true); } };
                view.LostMouseCapture += (_, _) => Release(click: false);
            }
            Chart.AddHandler(MouseLeaveEvent, new MouseEventHandler((_, _) => Track(null, null)), handledEventsToo: true);
            Strip.MouseMove += (_, e) => Track(Strip, e);
            Strip.MouseLeave += (_, _) => Track(null, null);
            Chart.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1) { Draw(); } };

            var strip = new PlotController();
            strip.UnbindAll();
            Strip.Controller = strip;
            Strip.MouseMove += Strip_MouseMove;
            Strip.MouseLeave += (_, _) => { if (vm != null) { vm.Hovered = null; } };
            Strip.PreviewMouseLeftButtonDown += Strip_Click;
            Chart.PreviewMouseWheel += OnWheel;
            StripAxis.Controller = strip;
            Names.PreviewMouseMove += Names_Move;
            Names.PreviewMouseLeftButtonUp += (_, e) => { if (held != null) { e.Handled = true; ReleaseRow(keep: true); } };
            Names.LostMouseCapture += (_, _) => ReleaseRow(keep: false);
            // The rows scroll together, in their own area.
            RowBar.ValueChanged += (_, e) => { foreach (var s in RowScrollers) { s.ScrollToVerticalOffset(e.NewValue); } };
            StripScroller.ScrollChanged += (_, _) => UpdateRowBar();
            foreach (var element in RowScrollers.Append<UIElement>(RowBar)) { element.PreviewMouseWheel += Rows_Wheel; }
            // A click focuses a chart, and WPF would then scroll the page and the rows to its top.
            Body.RequestBringIntoView += (_, e) => e.Handled = true;
            LayoutUpdated += (_, _) => FitPage();
            // On the lists themselves, not through the item style: each click and hover finds its row from where it landed.
            foreach (var list in new[] { Names, Windows }) {
                list.PreviewMouseLeftButtonDown += Row_Click;
                list.MouseMove += Row_MouseMove;
                // The list would select the row on its own.
                list.PreviewMouseRightButtonDown += (_, e) => e.Handled = e.OriginalSource is not TextBoxBase;
                list.PreviewMouseRightButtonUp += Row_RightClick;
            }

            DataContextChanged += (_, e) => Attach(IsLoaded ? e.NewValue as AltitudeSkyViewModel : null);
            Loaded += (_, _) => Attach(DataContext as AltitudeSkyViewModel);
            Loaded += (_, _) => { page = FindPage(); FitPage(); };
            Unloaded += (_, _) => { page = null; CalendarPopup.IsOpen = false; };
            Loaded += (_, _) => tabTitle.Apply(this);
            Unloaded += (_, _) => tabTitle.Restore();
            Unloaded += (_, _) => Attach(null); // the view model outlives the page
        }

        private void Attach(AltitudeSkyViewModel next) {
            if (ReferenceEquals(vm, next)) { return; }
            Release(click: false);
            ReleaseRow(keep: false);
            if (vm != null) { vm.PropertyChanged -= OnViewModelChanged; }
            vm = next;
            if (vm == null) { return; }
            vm.PropertyChanged += OnViewModelChanged;
            vm.Activate();
            Draw();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(AltitudeSkyViewModel.Rows) or nameof(AltitudeSkyViewModel.Lines) or nameof(AltitudeSkyViewModel.Pinned) or nameof(AltitudeSkyViewModel.Hovered)
                               or nameof(AltitudeSkyViewModel.ShowMoon) or nameof(AltitudeSkyViewModel.Preview)) { Draw(); }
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
                // While a peak is dragged only its curve is drawn, and what still describes the night before the drag is faded.
                Card.Opacity = WindowsScroller.Opacity = vm.Preview == null ? 1 : 0.25;
                if (vm.Preview is { } preview) {
                    Chart.Model = AltitudeSkyChart.BuildPeak(sky, preview, colors, width);
                    Strip.Model = AltitudeSkyChart.BuildStripPeak(sky, vm.Lines, preview, colors);
                    drawnDrag = true;
                    // The line through both charts, with its time on the scales, follows the peak.
                    ShowTime(preview.Peak.Time >= sky.From && preview.Peak.Time <= sky.To ? preview.Peak.Time : null);
                    return;
                }
                if (drawnDrag) { drawnDrag = false; ShowTime(null); }
                Chart.Model = AltitudeSkyChart.BuildMain(sky, rows, vm.Hovered, colors, vm.ShowMoon, width, Chart.Height);
                var lines = vm.Lines;
                Strip.Height = Names.Height = Windows.Height = AltitudeSkyChart.StripHeight(lines.Count);
                Strip.Model = AltitudeSkyChart.BuildStrip(sky, lines, vm.Hovered, colors);
                StripAxis.Model = AltitudeSkyChart.BuildStripAxis(sky, colors);
                // New charts start without the pointer line.
                AltitudeSkyChart.MoveCursor(Chart.Model, pointer);
                AltitudeSkyChart.MoveCursor(Strip.Model, pointer);
                Names.SelectedItem = Windows.SelectedItem = vm.Hovered;
                Legend.ItemsSource = LegendItems(colors, vm.ShowMoon && sky.Moon != null, rows.Any(r => r.HasFilters), rows.Any(r => r.IsMine));
                Resources["MineBrush"] = Solid(AltitudeSkyChart.MineColor(colors));
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: Altitudes: could not draw the charts: {ex}");
            }
        }

        private static List<LegendItem> LegendItems(ChartColors colors, bool moon, bool filters, bool mine) {
            var green = NightPlanChart.AllowedColor(colors);
            var items = new List<LegendItem> {
                new("Imaging window", Solid(green)),
                new("Pinned target", Solid(AltitudeSkyChart.PinColor(0), thin: true)),
                new("Other targets", Solid(colors.Text, 0.3, thin: true)),
                new("Inactive target", Dashed(green)),
                new("Window too short", Outline(green)),
            };
            if (mine) { items.Insert(1, new("My target", Solid(AltitudeSkyChart.MineColor(colors)))); }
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
            if (vm?.Preview != null) { return; } // the line is at the dragged peak
            DateTime? time = null;
            if (over != null) {
                var p = e.GetPosition(over);
                time = AltitudeSkyChart.TimeAt(over.ActualModel, p.X, p.Y);
            }
            ShowTime(time);
        }

        internal void ShowTime(DateTime? time) {
            pointer = time;
            AltitudeSkyChart.MoveCursor(Chart.ActualModel, time);
            AltitudeSkyChart.MoveCursor(Strip.ActualModel, time);
            // Both charts have the same width and margins, so the time is at the same place on both axes.
            // A chart just rebuilt isn't laid out yet; the strip's axis is.
            double? x = time is { } t ? AltitudeSkyChart.XAt(Chart.ActualModel, t) ?? AltitudeSkyChart.XAt(StripAxis.ActualModel, t) : null;
            foreach (var tag in new[] { ChartTime, StripTime }) {
                tag.Visibility = x == null ? Visibility.Hidden : Visibility.Visible;
                if (x is not { } at) { continue; }
                ((TextBlock)tag.Child).Text = $"{time:HH:mm}";
                Canvas.SetLeft(tag, at - tag.Width / 2);
            }
        }

        private void MyTargets_Click(object sender, RoutedEventArgs e) {
            if (vm?.MyTargets is { } mine) { MyTargetsWindow.Open(mine, this); }
        }

        /// <summary>Asks first: the icon is beside where a click pins the target.</summary>
        private void ConfirmDelete(AltitudeRow row) {
            var answer = NINA.Core.MyMessageBox.MyMessageBox.Show($"Delete {row.Name} from My targets?", "My targets", MessageBoxButton.YesNo, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes) { vm?.Delete(row); }
        }

        #region Moon calendar

        private void Calendar_Click(object sender, RoutedEventArgs e) => OpenCalendar((UIElement)sender);

        internal void OpenCalendar(UIElement under) {
            if (vm == null) { return; }
            _ = vm.Calendar.ShowAsync(vm.Evening);
            CalendarPopup.PlacementTarget = under;
            CalendarPopup.IsOpen = true;
        }

        // While it is open a click on either button only closes it, rather than close it and open it again.
        private void Calendar_Opened(object sender, EventArgs e) => DateButton.IsHitTestVisible = MoonButton.IsHitTestVisible = false;
        private void Calendar_Closed(object sender, EventArgs e) =>
            Dispatcher.InvokeAsync(() => DateButton.IsHitTestVisible = MoonButton.IsHitTestVisible = true, System.Windows.Threading.DispatcherPriority.Background);

        /// <summary>A day or Today closes it, after the button's command has run; stepping months and years doesn't.</summary>
        private void Calendar_Picked(object sender, RoutedEventArgs e) {
            if (e.OriginalSource is Button b && (b.CommandParameter is MoonDay || b.Command == vm?.Calendar.TodayCommand)) { Dispatcher.InvokeAsync(() => CalendarPopup.IsOpen = false); }
        }

        private void Calendar_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key != Key.Escape) { return; }
            e.Handled = true;
            CalendarPopup.IsOpen = false;
        }

        #endregion

        #region Fitting NINA's page

        private const double MinRowsHeight = 6 * AltitudeSkyChart.RowHeight;

        private ScrollViewer[] RowScrollers => new[] { NamesScroller, StripScroller, WindowsScroller };

        /// <summary>The scrolling area the plugin's page is in: the shortest one around it, as one inside another may grow with its content.</summary>
        private ScrollViewer FindPage() {
            ScrollViewer found = null;
            for (var d = VisualTreeHelper.GetParent(this); d != null; d = VisualTreeHelper.GetParent(d)) {
                if (d is ScrollViewer s && s.ActualHeight > 0 && (found == null || s.ActualHeight < found.ActualHeight)) { found = s; }
            }
            return found;
        }

        /// <summary>
        /// Sizes the chart and the rows so that everything from the controls to the strip's time axis fits the page's visible height.
        /// Runs after every layout, and changes nothing once it fits.
        /// </summary>
        private void FitPage() {
            if (page == null || !IsVisible || !Body.IsVisible) { return; }
            double visible = page.CanContentScroll ? page.ActualHeight : page.ViewportHeight;
            if (visible <= 0) { return; }
            double chart = Math.Round(Math.Clamp(visible * 0.4, 200, 300));
            if (Chart.Height != chart) { Chart.Height = chart; Draw(); return; } // the next layout fits the rows
            double room = visible - StripScroller.TranslatePoint(new Point(), this).Y - AltitudeSkyChart.AxisHeight - 4;
            double rows = Math.Max(MinRowsHeight, Math.Floor(room / AltitudeSkyChart.RowHeight) * AltitudeSkyChart.RowHeight);
            if (StripScroller.MaxHeight == rows) { return; }
            foreach (var s in RowScrollers) { s.MaxHeight = rows; }
        }

        private void UpdateRowBar() {
            RowBar.Maximum = StripScroller.ScrollableHeight;
            RowBar.ViewportSize = RowBar.LargeChange = Math.Max(1, StripScroller.ViewportHeight);
            RowBar.Visibility = StripScroller.ScrollableHeight > 0 ? Visibility.Visible : Visibility.Hidden; // hidden keeps its width, so the charts don't jump
        }

        /// <summary>
        /// The wheel over the rows first brings the charts fully into view, then scrolls the rows, and stops at their ends rather than
        /// scroll the chart away. When all the rows fit, it scrolls the page as anywhere else.
        /// </summary>
        private void Rows_Wheel(object sender, MouseWheelEventArgs e) {
            if (StripScroller.ScrollableHeight <= 0) { OnWheel(sender, e); return; }
            e.Handled = true;
            double step = -e.Delta / 120.0 * 3 * AltitudeSkyChart.RowHeight;
            if (page is { CanContentScroll: false }) {
                double hidden = step > 0 ? StripAxis.TranslatePoint(new Point(0, StripAxis.ActualHeight), page).Y - page.ViewportHeight - page.Padding.Top
                                         : Chart.TranslatePoint(new Point(), page).Y - page.Padding.Top;
                if (step > 0 ? hidden > 1 : hidden < -1) {
                    page.ScrollToVerticalOffset(page.VerticalOffset + (step > 0 ? Math.Min(step, hidden) : Math.Max(step, hidden)));
                    return;
                }
            }
            RowBar.Value = Math.Clamp(RowBar.Value + step, 0, RowBar.Maximum);
        }

        /// <summary>Scrolls the rows as little as needed to show a target's.</summary>
        private void ShowRow(AltitudeRow row) {
            if (row.Category is { } category) { vm.Reveal(category); }
            UpdateLayout(); // the scroll bar's range follows the rows
            int i = vm.Lines.ToList().IndexOf(row);
            if (i < 0) { return; }
            double top = i * AltitudeSkyChart.RowHeight, bottom = top + AltitudeSkyChart.RowHeight;
            if (top < RowBar.Value) { RowBar.Value = top; }
            else if (bottom > RowBar.Value + StripScroller.ViewportHeight) {
                RowBar.Value = Math.Min(RowBar.Maximum, bottom - StripScroller.ViewportHeight);
            }
        }

        #endregion

        private void Strip_MouseMove(object sender, MouseEventArgs e) {
            if (vm != null) { vm.Hovered = RowAtStrip(e); }
        }

        /// <summary>A click on a row pins its target; a drag moves its peak, as on the chart.</summary>
        private void Strip_Click(object sender, MouseButtonEventArgs e) {
            if (vm == null || vm.Preview != null || RowAtStrip(e) is not { } row) { return; }
            e.Handled = true;
            Press(Strip, row, e.GetPosition(Strip).X);
        }

        /// <summary>A sideways arrow over a window's bar.</summary>
        private void PointAtStrip(MouseEventArgs e) {
            var p = e.GetPosition(Strip);
            bool bar = vm?.Preview == null && AltitudeSkyChart.TimeAt(Strip.ActualModel, p.X, p.Y) is { } t && RowAtStrip(e) is { } row
                       && row.Night.Windows.Any(w => t >= w.Start && t <= w.End);
            Point(Strip, bar);
        }

        private static void Point(OxyPlot.Wpf.PlotView view, bool draggable) {
            var cursor = draggable ? Cursors.SizeWE : Cursors.Hand;
            if (view.Cursor != cursor) { view.Cursor = cursor; }
        }

        private void Press(OxyPlot.Wpf.PlotView over, AltitudeRow row, double x) {
            if (over.ActualModel is { PlotArea.Width: > 0 } model && over.CaptureMouse()) { press = new PeakPress(over, row, x, model.PlotArea, vm.Sky.To - vm.Sky.From); }
        }

        private void Chart_MouseMove(object sender, MouseEventArgs e) {
            if (Drag(e)) { return; }
            Track(Chart, e);
            var p = e.GetPosition(Chart);
            Point(Chart, vm?.Preview == null && AltitudeSkyChart.PeakAt(Chart.ActualModel, p.X, p.Y) != null);
        }

        /// <summary>Moves the pressed target's peak with the mouse. False when nothing is pressed.</summary>
        private bool Drag(MouseEventArgs e) {
            if (press == null) { return false; }
            e.Handled = true; // no tooltip, no hovering
            double x = e.GetPosition(press.Over).X;
            if (!press.Dragging) {
                if (Math.Abs(x - press.X) < SystemParameters.MinimumHorizontalDragDistance || !vm.BeginPeakDrag(press.Row)) { return true; }
                press.Dragging = true;
                Point(press.Over, true);
            }
            vm.MovePeak(press.Span * ((Math.Clamp(x, press.Plot.Left, press.Plot.Right) - press.X) / press.Plot.Width));
            return true;
        }

        /// <summary>The end of a press, wherever the pointer is: the date reached is worked out, or a click pins the target.</summary>
        private void Release(bool click) {
            if (press is not { } ended) { return; }
            press = null; // first: letting go of the mouse comes back here
            ended.Over.ReleaseMouseCapture();
            if (ended.Dragging) { _ = vm.EndPeakDrag(); }
            else if (click && ended.Over == Chart) { Pin(ended.Row); }
            else if (click) { vm.Toggle(ended.Row); }
        }

        private void Pin(AltitudeRow row) {
            vm.Toggle(row);
            if (row.IsPinned) { ShowRow(row); }
        }

        /// <summary>A click on a curve pins its target, or unpins it. On a peak dot that waits for the release, as it may be a drag.</summary>
        private void Chart_Click(object sender, MouseButtonEventArgs e) {
            if (vm == null || vm.Preview != null || Chart.ActualModel is not { } model) { return; }
            var p = e.GetPosition(Chart);
            if (AltitudeSkyChart.PeakAt(model, p.X, p.Y) is { } peak) {
                e.Handled = true;
                Chart.HideTracker();
                Press(Chart, peak, p.X);
                return;
            }
            if (model.GetSeriesFromPoint(new ScreenPoint(p.X, p.Y), 10)?.Tag is not AltitudeRow row) { return; }
            Pin(row);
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
        /// <remarks>The + opens or closes the target's filters instead, and the bin deletes one of the user's own.</remarks>
        private void Row_Click(object sender, MouseButtonEventArgs e) {
            var element = ItemOf(sender, e);
            if (vm == null || element == null) { return; }
            var line = element.DataContext; // now: keeping a name being typed makes new rows
            string part = null;
            for (var d = e.OriginalSource as DependencyObject; d != null && d != element && part == null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d)) {
                if (d is TextBox) { return; } // a name being typed
                part = (d as FrameworkElement)?.Tag as string;
            }
            if (vm.AllCategories.FirstOrDefault(c => c.IsEditing) is { } typed) { vm.EndRename(typed, save: true); } // a click elsewhere, which doesn't take the focus by itself
            if (line is CategoryRow category) {
                e.Handled = true;
                category = vm.AllCategories.FirstOrDefault(c => c.Id == category.Id) ?? category; // new rows after a rename
                if (part == "expand") { vm.ToggleOpen(category); }
                else if (part == "tick") { vm.ToggleTicked(category); }
                else if (e.ClickCount == 2) { vm.SelectedCategory = category; vm.BeginRename(category); }
                else { vm.SelectedCategory = vm.SelectedCategory == category ? null : category; }
                return;
            }
            if (TargetOf(line) is not { } row) { return; }
            e.Handled = true;
            row = vm.Rows.FirstOrDefault(r => r.Target == row.Target) ?? row;
            switch (part) {
                case "expand": vm.ToggleExpanded(row); break;
                case "tick": vm.ToggleTicked(row); break;
                case "delete": Dispatcher.InvokeAsync(() => ConfirmDelete(row)); break;
                default:
                    // On the tree it may be the start of a drag to another category, so a click waits for the release.
                    if (sender == Names && Names.CaptureMouse()) { held = new HeldRow(row, e.GetPosition(Names)); } else { vm.Toggle(row); }
                    break;
            }
        }

        #region Categories

        /// <summary>The mouse button is down on a target in the tree: a click if released in place, a drag to another category once it moves.</summary>
        private sealed record HeldRow(AltitudeRow Row, Point From) { public bool Dragging { get; set; } public CategoryRow Over { get; set; } }
        private HeldRow held;

        private void Names_Move(object sender, MouseEventArgs e) {
            if (held == null) { return; }
            e.Handled = true;
            var p = e.GetPosition(Names);
            if (!held.Dragging && Math.Abs(p.X - held.From.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - held.From.Y) < SystemParameters.MinimumVerticalDragDistance) { return; }
            // Past the first or last row in view, the rows scroll along.
            double y = e.GetPosition(NamesScroller).Y;
            if (y < 0 || y > NamesScroller.ActualHeight) { RowBar.Value = Math.Clamp(RowBar.Value + (y < 0 ? -5 : 5), 0, RowBar.Maximum); }
            int line = (int)Math.Floor(p.Y / AltitudeSkyChart.RowHeight);
            bool inside = p.X >= 0 && p.X <= Names.ActualWidth && y >= 0 && y <= NamesScroller.ActualHeight && line >= 0 && line < vm.Lines.Count;
            ShowDropPlace(inside ? vm.Lines[line] : null);
            var at = e.GetPosition(this);
            DragTip.HorizontalOffset = at.X + 14;
            DragTip.VerticalOffset = at.Y + 16;
        }

        /// <summary>Drags the held target over a line of the tree: a category, or a target or filter in one. Null: over nothing.</summary>
        internal void ShowDropPlace(object line) {
            if (held == null) { return; }
            held.Dragging = true;
            var category = line as CategoryRow ?? TargetOf(line)?.Category;
            string whyNot = category == null ? null : vm.WhyNot(held.Row, category);
            bool elsewhere = category != null && category.Id != vm.Categories.Of(held.Row.Target);
            if (held.Over != null) { held.Over.IsDropTarget = false; }
            held.Over = elsewhere && whyNot == null ? category : null;
            if (held.Over != null) { held.Over.IsDropTarget = true; }
            Mouse.OverrideCursor = elsewhere && whyNot != null ? Cursors.No : null;
            DragText.Text = elsewhere ? whyNot ?? $"{held.Row.Name} → {category.Name}" : held.Row.Name;
            DragTip.IsOpen = true;
        }

        /// <summary>The end of a press on the tree. Not kept: the mouse was taken away, as by another window.</summary>
        internal void ReleaseRow(bool keep) {
            if (held is not { } ended) { return; }
            held = null; // first: letting go of the mouse comes back here
            DragTip.IsOpen = false;
            Mouse.OverrideCursor = null;
            if (ended.Over != null) { ended.Over.IsDropTarget = false; }
            Names.ReleaseMouseCapture();
            if (!keep || vm == null) { return; }
            if (!ended.Dragging) { vm.Toggle(vm.Rows.FirstOrDefault(r => r.Target == ended.Row.Target)); }
            else if (ended.Over != null) { vm.MoveTo(new[] { ended.Row }, ended.Over.Id); }
        }

        private void Row_RightClick(object sender, MouseButtonEventArgs e) {
            if (vm == null || e.OriginalSource is TextBoxBase || TargetOf(ItemOf(sender, e)?.DataContext) is not { } row) { return; }
            e.Handled = true;
            MoveMenu(new[] { row }, null);
        }

        private void MovePinned_Click(object sender, RoutedEventArgs e) => MoveMenu(vm.Pinned, (UIElement)sender);

        /// <summary>The categories to move targets to, under a button or at the pointer.</summary>
        internal ContextMenu MoveMenu(IReadOnlyList<AltitudeRow> targets, UIElement under) {
            if (targets.Count == 0) { return null; }
            var menu = new ContextMenu {
                Style = (Style)FindResource("TreeMenu"), ItemContainerStyle = (Style)FindResource("TreeMenuItem"),
                PlacementTarget = under ?? this, Placement = under == null ? PlacementMode.MousePoint : PlacementMode.Bottom,
            };
            menu.Items.Add(new MenuItem { Header = $"Move {(targets.Count == 1 ? targets[0].Name : $"{targets.Count} pinned targets")} to", IsEnabled = false });
            foreach (var c in vm.Categories.In(null).SelectMany(c => WithDepth(c, 0))) {
                bool here = targets.All(t => vm.Categories.Of(t.Target) == c.Category.Id), allowed = targets.Any(t => vm.Categories.Allows(c.Category.Id, t.Target));
                var item = new MenuItem { Header = $"{new string(' ', 4 * c.Depth)}{c.Category.Name}{(here ? "  ✓" : "")}", IsEnabled = !here && allowed };
                item.Click += (_, _) => vm.MoveTo(targets, c.Category.Id);
                menu.Items.Add(item);
            }
            var add = new MenuItem { Header = "New category…" };
            add.Click += (_, _) => vm.AddCategory(null, targets);
            menu.Items.Add(add);
            menu.IsOpen = true;
            return menu;
        }

        private IEnumerable<(TargetCategory Category, int Depth)> WithDepth(TargetCategory c, int depth) =>
            vm.Categories.In(c.Id).SelectMany(s => WithDepth(s, depth + 1)).Prepend((c, depth));

        private void DeleteCategory_Click(object sender, RoutedEventArgs e) {
            if (vm?.SelectedCategory is not { } row) { return; }
            var answer = NINA.Core.MyMessageBox.MyMessageBox.Show($"Delete the category {row.Name}? What is in it is kept, and moves {(row.Parent == null ? "out of it" : $"to {row.Parent.Name}")}.",
                                                                 "Categories", MessageBoxButton.YesNo, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes) { vm.DeleteCategory(row); }
        }

        // The name's box takes the focus when it appears, with the name selected. Enter or a click elsewhere keeps the name, Esc the old one.
        private void Rename_Shown(object sender, RoutedEventArgs e) => FocusName((TextBox)sender);
        private void Rename_VisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => FocusName((TextBox)sender);
        private void FocusName(TextBox box) => Dispatcher.InvokeAsync(() => {
            if (box.IsVisible && !box.IsKeyboardFocused) { box.Focus(); box.SelectAll(); }
        }, System.Windows.Threading.DispatcherPriority.Input);

        private void Rename_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndRename(sender, save: true);
        private void Rename_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key is not (Key.Enter or Key.Escape)) { return; }
            e.Handled = true;
            EndRename(sender, e.Key == Key.Enter);
        }
        private void EndRename(object box, bool save) {
            if (((FrameworkElement)box).DataContext is CategoryRow row) { vm?.EndRename(row, save); }
        }

        #endregion

        /// <summary>Passes a plain wheel turn on to the page, which the charts and lists would otherwise swallow.</summary>
        private void OnWheel(object sender, MouseWheelEventArgs e) {
            e.Handled = true;
            RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
        }
    }
}
