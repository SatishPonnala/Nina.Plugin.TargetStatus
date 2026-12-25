using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Preview {

    /// <summary>
    /// NINA colour schemas, published under NINA's own resource keys ("PrimaryBrush", "PrimaryColor", ...)
    /// so the plugin template's DynamicResource lookups resolve exactly as they do inside NINA.
    /// </summary>
    public sealed record Theme(string Name, IReadOnlyDictionary<string, string> Colors) {
        public override string ToString() => Name;

        public static readonly string[] Keys = {
            "Primary", "Secondary", "Border", "Background", "SecondaryBackground", "TertiaryBackground",
            "ButtonBackground", "ButtonBackgroundSelected", "ButtonForeground", "ButtonForegroundDisabled",
            "NotificationWarning", "NotificationError",
        };

        public static readonly IReadOnlyList<Theme> All = new[] {
            // Your NINA profile's two colour schemas, exactly as it stores them.
            new Theme("High Contrast (your NINA)", new Dictionary<string, string> {
                ["Primary"] = "#FFFFFF", ["Secondary"] = "#00B7B1", ["Border"] = "#FF9900",
                ["Background"] = "#000000", ["SecondaryBackground"] = "#2F090D", ["TertiaryBackground"] = "#191919",
                ["ButtonBackground"] = "#FF0000", ["ButtonBackgroundSelected"] = "#00B7B1",
                ["ButtonForeground"] = "#FFFFFF", ["ButtonForegroundDisabled"] = "#7F7F7F",
                ["NotificationWarning"] = "#5E330B", ["NotificationError"] = "#700000",
            }),
            new Theme("Dark red (your NINA, alternative)", new Dictionary<string, string> {
                ["Primary"] = "#550C18", ["Secondary"] = "#1B2A41", ["Border"] = "#550C18",
                ["Background"] = "#02010A", ["SecondaryBackground"] = "#230409", ["TertiaryBackground"] = "#2D060D",
                ["ButtonBackground"] = "#550C18", ["ButtonBackgroundSelected"] = "#96031A",
                ["ButtonForeground"] = "#02010A", ["ButtonForegroundDisabled"] = "#443730",
                ["NotificationWarning"] = "#5E330B", ["NotificationError"] = "#700000",
            }),
            // All-red night-vision style: checks the panel still reads when every brush is a shade of red.
            new Theme("Night (all red)", new Dictionary<string, string> {
                ["Primary"] = "#D00000", ["Secondary"] = "#900000", ["Border"] = "#600000",
                ["Background"] = "#000000", ["SecondaryBackground"] = "#1C0000", ["TertiaryBackground"] = "#120000",
                ["ButtonBackground"] = "#500000", ["ButtonBackgroundSelected"] = "#A00000",
                ["ButtonForeground"] = "#FF2020", ["ButtonForegroundDisabled"] = "#500000",
                ["NotificationWarning"] = "#FF5000", ["NotificationError"] = "#FF0000",
            }),
            // Approximations of a neutral dark and a light schema.
            new Theme("Dark (approx.)", new Dictionary<string, string> {
                ["Primary"] = "#E6E6E6", ["Secondary"] = "#A0A0A0", ["Border"] = "#555A60",
                ["Background"] = "#1B1D21", ["SecondaryBackground"] = "#2A2D33", ["TertiaryBackground"] = "#23262B",
                ["ButtonBackground"] = "#3D6FA8", ["ButtonBackgroundSelected"] = "#2F8FD8",
                ["ButtonForeground"] = "#FFFFFF", ["ButtonForegroundDisabled"] = "#777777",
                ["NotificationWarning"] = "#E3B341", ["NotificationError"] = "#F85149",
            }),
            new Theme("Light (approx.)", new Dictionary<string, string> {
                ["Primary"] = "#1E1E1E", ["Secondary"] = "#555555", ["Border"] = "#A8A8A8",
                ["Background"] = "#F7F7F7", ["SecondaryBackground"] = "#DCDCDC", ["TertiaryBackground"] = "#EAEAEA",
                ["ButtonBackground"] = "#3D6FA8", ["ButtonBackgroundSelected"] = "#1E7FD0",
                ["ButtonForeground"] = "#FFFFFF", ["ButtonForegroundDisabled"] = "#9A9A9A",
                ["NotificationWarning"] = "#B7791F", ["NotificationError"] = "#C62828",
            }),
        };

        /// <summary>Replace the brushes in place; DynamicResource consumers (plugin template included) update live.</summary>
        public void Apply(ResourceDictionary resources) {
            foreach (var key in Keys) {
                var color = (Color)ColorConverter.ConvertFromString(Colors[key]);
                resources[key + "Color"] = color;
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                resources[key + "Brush"] = brush;
            }
        }
    }
}
