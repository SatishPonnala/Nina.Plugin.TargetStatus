using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.Data;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Altitudes {

    /// <summary>A category of the target tree. Parent: the category it is in; null at the top.</summary>
    public sealed record TargetCategory(string Id, string Name, string Parent = null);

    /// <summary>
    /// The user's categories, which targets are in them, and which are unticked or closed; kept in TargetCategories.json. Targets go by
    /// project and name. One that wasn't put anywhere is in the category it starts in: Target Scheduler's targets, or the user's own.
    /// Target Scheduler's targets stay in their category, or in ones made inside it, and the user's own stay out of it.
    /// The file is read again before each change, so two NINAs running don't undo each other's.
    /// </summary>
    public sealed class TargetCategories {
        public const string SchedulerId = "scheduler", MineId = "mine";

        public sealed record TargetKey(string Project, string Name);
        public sealed record Placement(string Project, string Name, string Category);
        private sealed record Content(int Version, List<TargetCategory> Categories, List<Placement> Targets, List<TargetKey> Unticked, List<string> Closed) {
            public List<Placement> Targets { get; set; } = Targets;
        }

        private readonly string path;
        private Content content = new(1, new(), new(), new(), new());

        /// <param name="path">Null keeps them only in memory.</param>
        public TargetCategories(string path) {
            this.path = path;
            Normalize();
            try { Read(); } catch (Exception ex) { Logger.Error($"TargetStatus: the target categories couldn't be read: {ex}"); }
        }

        public static TargetCategories ForNina() => new(JsonFile.PathOf("TargetCategories.json"));

        public static bool IsBuiltIn(string id) => id is SchedulerId or MineId;

        /// <summary>The two built-in ones first, then the user's.</summary>
        public IReadOnlyList<TargetCategory> All => content.Categories;
        public IEnumerable<TargetCategory> In(string parent) =>
            content.Categories.Where(c => c.Parent == parent).OrderBy(c => c.Id == SchedulerId ? 0 : c.Id == MineId ? 1 : 2).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase);

        private static TargetKey Key(SkyTarget t) => new(t.Project, t.Name);

        public string Of(SkyTarget t) =>
            content.Targets.FirstOrDefault(p => p.Project == t.Project && p.Name == t.Name) is { } placed && Allows(placed.Category, t) ? placed.Category : t.IsMine ? MineId : SchedulerId;

        /// <summary>Whether a target can be in a category.</summary>
        public bool Allows(string id, SkyTarget t) {
            string top = id;
            while (content.Categories.Find(c => c.Id == top)?.Parent is { } parent) { top = parent; }
            return (top == SchedulerId) != t.IsMine;
        }
        public bool IsTicked(SkyTarget t) => !content.Unticked.Contains(Key(t));
        public bool IsOpen(string id) => !content.Closed.Contains(id);

        /// <returns>The new category's id.</returns>
        public string Add(string parent) {
            string id = Guid.NewGuid().ToString("N");
            Change(() => {
                if (content.Categories.All(c => c.Id != parent)) { parent = null; }
                var names = In(parent).Select(c => c.Name).ToList();
                string name = "New category";
                for (int i = 2; names.Contains(name, StringComparer.CurrentCultureIgnoreCase); i++) { name = $"New category {i}"; }
                content.Categories.Add(new TargetCategory(id, name, parent));
            });
            return id;
        }

        public void Rename(string id, string name) {
            if (string.IsNullOrWhiteSpace(name)) { return; }
            Change(() => { if (content.Categories.FindIndex(c => c.Id == id) is var i and >= 0) { content.Categories[i] = content.Categories[i] with { Name = name.Trim() }; } });
        }

        /// <summary>What is in it moves to the category around it; at the top, its targets go back to where they start.</summary>
        public void Delete(string id) {
            if (IsBuiltIn(id)) { return; }
            Change(() => {
                if (content.Categories.Find(c => c.Id == id) is not { } gone) { return; }
                content.Categories.Remove(gone);
                content.Closed.Remove(id);
                for (int i = 0; i < content.Categories.Count; i++) { if (content.Categories[i].Parent == id) { content.Categories[i] = content.Categories[i] with { Parent = gone.Parent }; } }
                content.Targets = gone.Parent == null ? content.Targets.Where(t => t.Category != id).ToList()
                                                      : content.Targets.Select(t => t.Category == id ? t with { Category = gone.Parent } : t).ToList();
            });
        }

        /// <summary>Moves the targets the category allows; the others stay.</summary>
        public void Move(IEnumerable<SkyTarget> targets, string id) {
            var keys = targets.Where(t => Allows(id, t)).Select(Key).ToHashSet();
            Change(() => {
                if (content.Categories.All(c => c.Id != id)) { return; }
                content.Targets.RemoveAll(t => keys.Contains(new(t.Project, t.Name)));
                content.Targets.AddRange(keys.Select(k => new Placement(k.Project, k.Name, id)));
            });
        }

        public void Tick(IEnumerable<SkyTarget> targets, bool ticked) {
            var keys = targets.Select(Key).ToHashSet();
            Change(() => {
                content.Unticked.RemoveAll(keys.Contains);
                if (!ticked) { content.Unticked.AddRange(keys); }
            });
        }

        public void Open(IEnumerable<string> ids, bool open) {
            var changed = ids.Where(id => IsOpen(id) != open).ToHashSet();
            if (changed.Count == 0) { return; }
            Change(() => {
                content.Closed.RemoveAll(changed.Contains);
                if (!open) { content.Closed.AddRange(changed); }
            });
        }

        private void Change(Action change) {
            Read(); // when this fails nothing is written, so what is in the file stays
            change();
            if (path != null) { JsonFile.Write(path, content); }
        }

        private void Read() {
            if (path == null || JsonFile.Read<Content>(path, c => c.Categories != null) is not { } read) { return; }
            content = read;
            Normalize();
        }

        /// <summary>Makes sure of the built-in categories, and that every category can be reached from the top, whatever the file says.</summary>
        private void Normalize() {
            content = content with { Targets = content.Targets ?? new(), Unticked = content.Unticked ?? new(), Closed = content.Closed ?? new() };
            var list = content.Categories.Where(c => !string.IsNullOrWhiteSpace(c?.Id) && !string.IsNullOrWhiteSpace(c.Name)).DistinctBy(c => c.Id).ToList();
            foreach (var (id, name) in new[] { (SchedulerId, "Target scheduler targets"), (MineId, "My targets") }) {
                if (list.All(c => c.Id != id)) { list.Add(new TargetCategory(id, name)); }
            }
            for (int i = 0; i < list.Count; i++) {
                var seen = new HashSet<string> { list[i].Id };
                for (string p = list[i].Parent; p != null; p = list.Find(c => c.Id == p).Parent) {
                    if (!seen.Add(p) || list.All(c => c.Id != p)) { list[i] = list[i] with { Parent = null }; break; }
                }
            }
            content.Categories.Clear();
            content.Categories.AddRange(list);
            content.Targets.RemoveAll(t => t == null || list.All(c => c.Id != t.Category));
        }
    }
}
