using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Nina.Plugin.TargetStatus.Preview {

    public partial class MainWindow : Window {
        private readonly PreviewVM vm = new();
        private readonly SequencePreviewVM seq = new();

        public MainWindow() {
            InitializeComponent();
            TargetStatusHost.Content = vm;
            GearToggle.DataContext = vm;
            SequenceStatusHost.DataContext = seq;
            SeqAutoRun.DataContext = seq;
            SeqAutoRun.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, nameof(SequencePreviewVM.AutoRun));
            SeqSettings.DataContext = seq;
            SeqSettings.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, nameof(SequencePreviewVM.SettingsVisible));

            NavItems.ItemsSource = new[] {
                Nav("", "Equipment"), Nav("", "Sky Atlas"), Nav("", "Framing"),
                Nav("", "Flat Wizard"), Nav("", "Sequencer"), Nav("", "Imaging", selected: true),
                Nav("", "Options"), Nav("", "Plugins"),
            };
            ToolbarLeft.ItemsSource = "                     ".Split(' ');
            ToolbarRight.ItemsSource = "       ".Split(' ');
            ImageToolsLeft.ItemsSource = new[] { "", "", "", "" };
            ImageToolsRight.ItemsSource = new[] { "", "", "", "", "", "", "", "" };

            ThemeBox.ItemsSource = Theme.All;
            // Optional: --theme <index> (0 High Contrast, 1 Dark red, 2 Night, 3 Dark, 4 Light), handy for screenshots.
            var args = Environment.GetCommandLineArgs();
            int themeIndex = Array.IndexOf(args, "--theme") is int i && i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int n)
                ? Math.Clamp(n, 0, Theme.All.Count - 1) : 0;
            ThemeBox.SelectedIndex = themeIndex;
            // Optional: --sequence <steps> [--fail-step <n>] shows the Sequence rows tab advanced that many steps,
            // failing step n (for screenshots).
            int si = Array.IndexOf(args, "--sequence");
            if (si >= 0) {
                SequenceTab.IsSelected = true;
                int fi = Array.IndexOf(args, "--fail-step");
                int failStep = fi >= 0 && fi + 1 < args.Length && int.TryParse(args[fi + 1], out int f) ? f : -1;
                if (si + 1 < args.Length && int.TryParse(args[si + 1], out int steps)) {
                    for (int k = 1; k <= steps; k++) {
                        if (k == failStep) { seq.FailNext(); }
                        seq.Step();
                    }
                }
            }
            SampleBox.ItemsSource = PreviewVM.Samples;
            SampleBox.SelectedIndex = 0;

            StarField.SizeChanged += (_, _) => DrawStars();
            GuideGraph.SizeChanged += (_, _) => DrawGuideGraph();
        }

        private static object Nav(string glyph, string label, bool selected = false) =>
            new { Glyph = glyph, Label = label, Opacity = selected ? 1.0 : 0.35, Weight = selected ? FontWeights.SemiBold : FontWeights.Normal };

        #region Fake imagery

        private void DrawStars() {
            StarField.Children.Clear();
            var rnd = new Random(7380);
            double w = StarField.ActualWidth, h = StarField.ActualHeight;
            // Faint nebula blob
            var neb = new Ellipse {
                Width = w * 0.35, Height = h * 0.55,
                Fill = new RadialGradientBrush(Color.FromArgb(90, 200, 200, 200), Colors.Transparent),
            };
            Canvas.SetLeft(neb, w * 0.42); Canvas.SetTop(neb, h * 0.25);
            StarField.Children.Add(neb);
            for (int i = 0; i < (int)(w * h / 900); i++) {
                double size = rnd.NextDouble() < 0.97 ? 1 + rnd.NextDouble() : 2.5 + rnd.NextDouble() * 2;
                byte b = (byte)(140 + rnd.Next(115));
                var star = new Ellipse { Width = size, Height = size, Fill = new SolidColorBrush(Color.FromRgb(b, b, b)) };
                Canvas.SetLeft(star, rnd.NextDouble() * w);
                Canvas.SetTop(star, rnd.NextDouble() * h);
                StarField.Children.Add(star);
            }
        }

        private void DrawGuideGraph() {
            GuideGraph.Children.Clear();
            double w = GuideGraph.ActualWidth, h = GuideGraph.ActualHeight;
            if (w < 10 || h < 10) { return; }
            var rnd = new Random(42);
            GuideGraph.Children.Add(new Line { X1 = 0, X2 = w, Y1 = h / 2, Y2 = h / 2, Stroke = (Brush)FindResource("BorderBrush"), StrokeThickness = 1 });
            foreach (var color in new[] { Color.FromRgb(40, 60, 255), Color.FromRgb(255, 30, 30) }) {
                var line = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = 1.5 };
                for (double x = 0; x < w; x += 6) {
                    line.Points.Add(new Point(x, h / 2 + (rnd.NextDouble() - 0.5) * h * 0.25));
                }
                GuideGraph.Children.Add(line);
            }
        }

        #endregion

        #region Controls

        private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (ThemeBox.SelectedItem is Theme t) {
                t.Apply(Application.Current.Resources);
                DrawGuideGraph();
            }
        }

        private void SampleBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (SampleBox.SelectedItem is PreviewVM.Sample s) { vm.LoadSample(s); vm.SetImaging(); }
        }

        private void SessionSimulator_Click(object sender, RoutedEventArgs e) =>
            new SessionSimulatorWindow(Math.Max(0, ThemeBox.SelectedIndex)) { Owner = this }.Show();

        private void Imaging_Click(object sender, RoutedEventArgs e) => vm.SetImaging();
        private void Waiting_Click(object sender, RoutedEventArgs e) => vm.SetWaiting();
        private void Complete_Click(object sender, RoutedEventArgs e) => vm.SetComplete();
        private void Stopped_Click(object sender, RoutedEventArgs e) => vm.SetStopped();
        private void Idle_Click(object sender, RoutedEventArgs e) => vm.SetIdle();
        private void SequenceFinished_Click(object sender, RoutedEventArgs e) => vm.SequenceFinished();
        private void ImageSaved_Click(object sender, RoutedEventArgs e) => vm.ImageSaved();
        private void Grade_Click(object sender, RoutedEventArgs e) => vm.GradeActive();
        private void NextFilter_Click(object sender, RoutedEventArgs e) => vm.NextFilter();
        private void ToggleGrading_Click(object sender, RoutedEventArgs e) => vm.ToggleGrading();
        private void ToggleError_Click(object sender, RoutedEventArgs e) => vm.ToggleError();

        private void SeqStep_Click(object sender, RoutedEventArgs e) => seq.Step();
        private void SeqStep10_Click(object sender, RoutedEventArgs e) { for (int k = 0; k < 10; k++) { seq.Step(); } }
        private void SeqFail_Click(object sender, RoutedEventArgs e) => seq.FailNext();
        private void SeqReset_Click(object sender, RoutedEventArgs e) => seq.Reset();
        private void SeqError_Click(object sender, RoutedEventArgs e) => seq.ToggleError();

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Maximize_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        #endregion
    }
}
