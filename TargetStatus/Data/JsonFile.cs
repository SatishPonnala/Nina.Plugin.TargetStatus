using NINA.Core.Utility;
using System;
using System.IO;
using System.Text.Json;

namespace Nina.Plugin.TargetStatus.Data {

    /// <summary>A small file of the plugin's own, in %LocalAppData%\NINA\TargetStatus: there for every NINA profile and session.</summary>
    internal static class JsonFile {
        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

        public static string PathOf(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "TargetStatus", name);

        /// <summary>Null when there is no file. One that isn't readable as <typeparamref name="T"/> is kept under another name, and counts as none.</summary>
        public static T Read<T>(string path, Func<T, bool> valid) where T : class {
            if (!File.Exists(path)) { return null; }
            string json = File.ReadAllText(path);
            try {
                var content = JsonSerializer.Deserialize<T>(json, Options);
                return content != null && valid(content) ? content : throw new JsonException("something is missing");
            } catch (JsonException ex) {
                var aside = Path.ChangeExtension(path, $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                File.Move(path, aside);
                Logger.Error($"TargetStatus: {Path.GetFileName(path)} couldn't be read ({ex.Message}); kept as {aside}");
                return null;
            }
        }

        /// <summary>Replaces the file in one step, so a crash never leaves half of it.</summary>
        public static void Write<T>(string path, T content) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(content, Options));
            File.Move(temp, path, overwrite: true);
        }
    }
}
