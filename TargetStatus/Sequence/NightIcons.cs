using System.Windows;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Sequence {

    /// <summary>
    /// Small 16×16 glyphs for the Target Scheduler rows (projects, targets, filters and TS's step kinds). Drawn here rather
    /// than borrowed from NINA's resources so they never go missing; filled with the theme's foreground like NINA's icons.
    /// </summary>
    internal static class NightIcons {
        public static readonly Geometry Project = Path("M0,3 H6 L8,5 H16 V14 H0 Z");
        public static readonly Geometry Target = Rings(8, 8, 7.5, 5.5, 3.5, 1.5);
        public static readonly Geometry Filter = Wheel();
        public static readonly Geometry Steps = Path("M0,1 H3 V4 H0 Z M5,2 H16 V3 H5 Z M0,6.5 H3 V9.5 H0 Z M5,7.5 H16 V8.5 H5 Z M0,12 H3 V15 H0 Z M5,13 H16 V14 H5 Z");
        public static readonly Geometry Slew = Path("M1,15 L0,14 L9,5 L7,3 H13 V9 L11,7 L2,16 Z M14,0 H16 V2 H14 Z");
        public static readonly Geometry BeforeTarget = Path("M2,0 H4 V16 H2 Z M4,1 H14 L11,4.5 L14,8 H4 Z");
        public static readonly Geometry SwitchFilter = Wheel();
        public static readonly Geometry Exposure = Path("M0,4 H4 L6,1.5 H10 L12,4 H16 V14 H0 Z M8,5.5 A3.5,3.5 0 1 0 8.01,5.5 Z M8,7.5 A1.5,1.5 0 1 1 7.99,7.5 Z");
        public static readonly Geometry Dither = Path("M8,0 L11,3 H9 V7 H13 V5 L16,8 L13,11 V9 H9 V13 H11 L8,16 L5,13 H7 V9 H3 V11 L0,8 L3,5 V7 H7 V3 H5 Z");
        public static readonly Geometry Paused = Path("M3,2 H7 V14 H3 Z M9,2 H13 V14 H9 Z");
        public static readonly Geometry Step = new EllipseGeometry(new Point(8, 8), 3, 3).Frozen();
        public static readonly Geometry Info = Path("M7,3 H9 V5 H7 Z M7,6.5 H9 V13 H7 Z M8,0 A8,8 0 1 0 8.01,0 Z M8,1.5 A6.5,6.5 0 1 1 7.99,1.5 Z");

        /// <summary>TS's step labels (SchedulerProgressVM): Slew, BeforeTarget, SwitchFilter, TakeExposure, Dither, Paused.</summary>
        public static Geometry ForStep(string label) => label switch {
            "Slew" => Slew,
            "BeforeTarget" => BeforeTarget,
            "SwitchFilter" => SwitchFilter,
            "TakeExposure" => Exposure,
            "Dither" => Dither,
            "Paused" => Paused,
            _ => Step,
        };

        private static Geometry Path(string data) {
            var g = Geometry.Parse(data).Clone();
            if (g is PathGeometry p) { p.FillRule = FillRule.EvenOdd; }
            g.Freeze();
            return g;
        }

        private static Geometry Rings(double cx, double cy, params double[] radii) {
            var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
            foreach (var r in radii) { g.Children.Add(new EllipseGeometry(new Point(cx, cy), r, r)); }
            g.Freeze();
            return g;
        }

        /// <summary>A filter wheel: a disc with four holes.</summary>
        private static Geometry Wheel() {
            var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
            g.Children.Add(new EllipseGeometry(new Point(8, 8), 7.5, 7.5));
            g.Children.Add(new EllipseGeometry(new Point(8, 3.6), 2.2, 2.2));
            g.Children.Add(new EllipseGeometry(new Point(12.4, 8), 2.2, 2.2));
            g.Children.Add(new EllipseGeometry(new Point(8, 12.4), 2.2, 2.2));
            g.Children.Add(new EllipseGeometry(new Point(3.6, 8), 2.2, 2.2));
            g.Freeze();
            return g;
        }

        private static Geometry Frozen(this Geometry g) { g.Freeze(); return g; }
    }
}
