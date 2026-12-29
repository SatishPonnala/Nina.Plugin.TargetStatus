using System;
using System.Windows;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>A small picture of the moon with the right part lit. Drawn, so it is sharp at any size and needs no image files.</summary>
    public sealed class MoonIcon : FrameworkElement {
        public static readonly DependencyProperty MoonProperty = DependencyProperty.Register(nameof(Moon), typeof(MoonNight), typeof(MoonIcon),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public MoonNight Moon { get => (MoonNight)GetValue(MoonProperty); set => SetValue(MoonProperty, value); }

        /// <summary>The unlit part; darker suits a large moon.</summary>
        public static readonly DependencyProperty ShadowBrushProperty = DependencyProperty.Register(nameof(ShadowBrush), typeof(Brush), typeof(MoonIcon),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush ShadowBrush { get => (Brush)GetValue(ShadowBrushProperty); set => SetValue(ShadowBrushProperty, value); }

        private static readonly Brush Shadow = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3D, 0x45)));
        private static readonly Brush Lit = Frozen(new RadialGradientBrush(Color.FromRgb(0xFB, 0xF6, 0xE3), Color.FromRgb(0xD9, 0xCF, 0xAE)) { GradientOrigin = new Point(0.4, 0.35) });
        private static readonly Brush Sea = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x8E, 0x88, 0x78)));
        private static readonly Pen Edge = new(Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0x8A, 0x8A, 0x8A))), 0.8);

        /// <summary>The dark seas as seen from the north: centre and radii as shares of the moon's radius.</summary>
        private static readonly (double X, double Y, double Rx, double Ry)[] Seas = {
            (-0.35, -0.42, 0.30, 0.24), (0.20, -0.36, 0.20, 0.16), (0.40, -0.08, 0.24, 0.17), (0.72, -0.28, 0.10, 0.12), (-0.58, 0.05, 0.24, 0.36), (-0.22, 0.38, 0.22, 0.15),
        };

        private static T Frozen<T>(T freezable) where T : Freezable { freezable.Freeze(); return freezable; }

        protected override void OnRender(DrawingContext dc) {
            if (Moon is not { } moon) { return; }
            double r = Math.Min(ActualWidth, ActualHeight) / 2 - 0.5;
            if (r <= 1) { return; }
            dc.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
            if (moon.Southern) { dc.PushTransform(new RotateTransform(180)); }
            dc.DrawEllipse(ShadowBrush ?? Shadow, null, new Point(), r, r);
            dc.PushClip(LitPart(moon.Illumination, moon.Waxing, r));
            dc.DrawEllipse(Lit, null, new Point(), r, r);
            foreach (var s in Seas) { dc.DrawEllipse(Sea, null, new Point(s.X * r, s.Y * r), s.Rx * r, s.Ry * r); }
            dc.Pop();
            dc.DrawEllipse(null, Edge, new Point(), r, r);
            if (moon.Southern) { dc.Pop(); }
            dc.Pop();
        }

        /// <summary>Half the disc's edge (right when waxing) closed by the terminator, which is half an ellipse.</summary>
        internal static Geometry LitPart(double illumination, bool waxing, double r) {
            if (illumination >= 0.995) { return new EllipseGeometry(new Point(), r, r); }
            Point top = new(0, -r), bottom = new(0, r);
            var edge = waxing ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
            var back = waxing ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
            var figure = new PathFigure { StartPoint = top, IsClosed = true };
            figure.Segments.Add(new ArcSegment(bottom, new Size(r, r), 0, false, edge, true));
            // Below half the terminator bulges into the lit side, above half away from it.
            figure.Segments.Add(new ArcSegment(top, new Size(Math.Max(0.01, r * Math.Abs(1 - 2 * illumination)), r), 0, false, illumination < 0.5 ? back : edge, true));
            return new PathGeometry(new[] { figure });
        }
    }
}
