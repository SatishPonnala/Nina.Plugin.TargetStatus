using NINA.Core.Utility;
using NINA.Plugin.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Nina.Plugin.TargetStatus.Session {

    /// <summary>Which live stack a bar on the chart belongs to: carried by the bar, looked up when it is hovered or clicked.</summary>
    public sealed record StackKey(DateTime Night, string Target, string Filter);

    /// <summary>The latest live stack of one target and filter.</summary>
    public sealed class StackPicture {
        public string Target { get; init; }
        public string Filter { get; init; }
        /// <summary>Frames in the stack ("42", or "R 14 · G 14 · B 14" for a colour stack).</summary>
        public string Frames { get; init; }
        public DateTime Updated { get; init; }
        /// <summary>A copy no larger than <see cref="LiveStackImages.MaxSide"/> pixels, frozen: the tooltip and later nights use it.</summary>
        public BitmapSource Picture { get; init; }
        /// <summary>The stack as Live Stack sent it, full size: tonight only, for the image panel.</summary>
        public BitmapSource Original { get; init; }
    }

    /// <summary>
    /// Live stacks by night, target and filter. Tonight's are kept in memory as Live Stack sends them; each is also saved as a
    /// JPEG beside the night's record (<c>Sessions\stacks\yyyy-MM-dd\</c>), so earlier nights show theirs too.
    /// </summary>
    public sealed class LiveStackImages {
        public const int MaxSide = 1600;
        private const string IndexFile = "stacks.json";
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        private readonly string folder;
        private readonly ConcurrentDictionary<(DateTime, string, string), StackPicture> pictures = new();
        private readonly ConcurrentDictionary<DateTime, bool> readNights = new();
        private readonly object diskGate = new();

        /// <param name="folder">Where to save the pictures; null keeps them in memory only (the preview app).</param>
        public LiveStackImages(string folder) { this.folder = folder; }

        /// <summary>The store the chart reads; set by the plugin, or by the preview app.</summary>
        public static LiveStackImages Current { get; set; }

        /// <summary>Shows a stack big: in NINA, in the Imaging tab's image panel. Set by whoever can.</summary>
        public static Action<StackPicture> Opener { get; set; }

        /// <summary>A stack arrived or grew.</summary>
        public event EventHandler Changed;

        private static (DateTime, string, string) Key(DateTime night, string target, string filter) =>
            (night.Date, (target ?? "").Trim().ToUpperInvariant(), (filter ?? "").Trim().ToUpperInvariant());

        /// <summary>The latest stack of a target and filter on a night; null when there is none.</summary>
        public StackPicture Find(DateTime night, string target, string filter) {
            if (folder != null && readNights.TryAdd(night.Date, true)) { ReadNight(night.Date); }
            return pictures.TryGetValue(Key(night, target, filter), out var p) ? p : null;
        }

        public StackPicture Find(StackKey key) => key == null ? null : Find(key.Night, key.Target, key.Filter);

        /// <summary>Keeps a stack. Any thread; the picture is copied and frozen here, so call it where <paramref name="image"/> may be read.</summary>
        public StackPicture Update(DateTime night, DateTime at, string target, string filter, string frames, BitmapSource image) {
            if (image == null) { return null; }
            var picture = new StackPicture {
                Target = target, Filter = filter, Frames = frames, Updated = at, Picture = Shrink(image), Original = image,
            };
            pictures[Key(night, target, filter)] = picture;
            readNights.TryAdd(night.Date, folder == null);
            if (folder != null) { Task.Run(() => Save(night.Date, picture)); }
            try { Changed?.Invoke(this, EventArgs.Empty); } catch (Exception ex) { Logger.Warning($"TargetStatus: live stack listener failed: {ex.Message}"); }
            return picture;
        }

        /// <summary>A frozen copy at most <see cref="MaxSide"/> pixels on its longer side.</summary>
        internal static BitmapSource Shrink(BitmapSource image) {
            double scale = Math.Min(1.0, MaxSide / (double)Math.Max(image.PixelWidth, image.PixelHeight));
            BitmapSource source = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
            var copy = new WriteableBitmap(source);
            copy.Freeze();
            return copy;
        }

        private string NightFolder(DateTime night) => Path.Combine(folder, "stacks", $"{night:yyyy-MM-dd}");

        private static string FileName(string target, string filter) {
            var name = $"{target}__{filter}";
            foreach (var c in Path.GetInvalidFileNameChars()) { name = name.Replace(c, '_'); }
            return name + ".jpg";
        }

        private sealed class IndexEntry {
            public string Target { get; set; }
            public string Filter { get; set; }
            public string Frames { get; set; }
            public DateTime Updated { get; set; }
            public string File { get; set; }
        }

        private void Save(DateTime night, StackPicture p) {
            try {
                lock (diskGate) {
                    var dir = NightFolder(night);
                    Directory.CreateDirectory(dir);
                    var file = FileName(p.Target, p.Filter);
                    var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
                    encoder.Frames.Add(BitmapFrame.Create(p.Picture));
                    var temp = Path.Combine(dir, file + ".tmp");
                    using (var stream = File.Create(temp)) { encoder.Save(stream); }
                    File.Move(temp, Path.Combine(dir, file), true);

                    var indexPath = Path.Combine(dir, IndexFile);
                    var index = ReadIndex(indexPath);
                    index.RemoveAll(e => string.Equals(e.File, file, StringComparison.OrdinalIgnoreCase));
                    index.Add(new IndexEntry { Target = p.Target, Filter = p.Filter, Frames = p.Frames, Updated = p.Updated, File = file });
                    File.WriteAllText(indexPath, JsonSerializer.Serialize(index, Json));
                }
            } catch (Exception ex) {
                Logger.Warning($"TargetStatus: could not save the live stack of {p.Target} {p.Filter}: {ex.Message}");
            }
        }

        private static List<IndexEntry> ReadIndex(string path) {
            try { return File.Exists(path) ? JsonSerializer.Deserialize<List<IndexEntry>>(File.ReadAllText(path)) ?? new() : new(); } catch { return new(); }
        }

        /// <summary>Loads a night's saved stacks; ones already in memory (tonight's, newer) are kept.</summary>
        private void ReadNight(DateTime night) {
            try {
                var dir = NightFolder(night);
                List<IndexEntry> index;
                lock (diskGate) { index = ReadIndex(Path.Combine(dir, IndexFile)); }
                foreach (var e in index) {
                    var path = Path.Combine(dir, e.File ?? "");
                    if (!File.Exists(path) || pictures.ContainsKey(Key(night, e.Target, e.Filter))) { continue; }
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad; // don't hold the file open
                    bitmap.UriSource = new Uri(path);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    pictures.TryAdd(Key(night, e.Target, e.Filter), new StackPicture { Target = e.Target, Filter = e.Filter, Frames = e.Frames, Updated = e.Updated, Picture = bitmap });
                }
            } catch (Exception ex) {
                Logger.Warning($"TargetStatus: could not read the saved live stacks of {night:yyyy-MM-dd}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Listens to the Live Stack plugin: every time it updates a stack it broadcasts the stacked image with its target, filter
    /// and frame count. Needs nothing but Live Stack running (its panel's Start, or its "Start live stack" instruction).
    /// </summary>
    public sealed class LiveStackListener : ISubscriber, IDisposable {
        public const string TopicStackUpdate = "Livestack_LivestackDockable_StackUpdateBroadcast";
        public const string TopicStatus = "Livestack_LivestackDockable_StatusBroadcast";

        private readonly IMessageBroker broker;
        private readonly LiveStackImages images;
        private readonly Dispatcher dispatcher;

        public LiveStackListener(IMessageBroker broker, LiveStackImages images) {
            this.broker = broker;
            this.images = images;
            dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            broker.Subscribe(TopicStackUpdate, this);
            broker.Subscribe(TopicStatus, this);
        }

        /// <summary>Live Stack's last status ("Running", "Stopped"); null until it says.</summary>
        public static string Status { get; private set; }

        public Task OnMessageReceived(IMessage message) {
            try {
                if (message?.Topic == TopicStatus) {
                    Status = message.Content?.ToString();
                } else if (message?.Topic == TopicStackUpdate && message.Content is object content) {
                    // Read by name: Live Stack's types aren't referenced, and it may not be installed.
                    string target = Read<string>(content, "Target");
                    string filter = Read<string>(content, "Filter");
                    var frames = Read<bool>(content, "IsMonochrome")
                        ? $"{Read<int?>(content, "StackCount")}"
                        : $"R {Read<int?>(content, "RedStackCount")} · G {Read<int?>(content, "GreenStackCount")} · B {Read<int?>(content, "BlueStackCount")}";
                    if (Read<BitmapSource>(content, "Image") is BitmapSource image) {
                        var now = DateTime.Now;
                        var night = SessionLog.NightOf(now);
                        // Live Stack makes the image on the UI thread; copy it there unless it is frozen.
                        if (image.IsFrozen) {
                            Task.Run(() => Keep(night, now, target, filter, frames, image));
                        } else {
                            dispatcher.InvokeAsync(() => Keep(night, now, target, filter, frames, image), DispatcherPriority.Background);
                        }
                    }
                }
            } catch (Exception ex) {
                Logger.Warning($"TargetStatus: could not read a Live Stack message: {ex.Message}");
            }
            return Task.CompletedTask;
        }

        private void Keep(DateTime night, DateTime at, string target, string filter, string frames, BitmapSource image) {
            try { images.Update(night, at, target, filter, frames, image); } catch (Exception ex) { Logger.Warning($"TargetStatus: could not keep a live stack: {ex.Message}"); }
        }

        private static T Read<T>(object o, string name) {
            var value = o.GetType().GetProperty(name)?.GetValue(o);
            return value is T t ? t : default;
        }

        public void Dispose() {
            try { broker.Unsubscribe(TopicStackUpdate, this); } catch { }
            try { broker.Unsubscribe(TopicStatus, this); } catch { }
        }
    }
}
