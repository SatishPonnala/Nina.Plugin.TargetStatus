using NINA.Core.Utility;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Nina.Plugin.TargetStatus.Altitudes {

    /// <summary>A category in the target tree: a row of its own, with its subcategories and then its targets under it while it is open.</summary>
    public sealed class CategoryRow : BaseINPC {
        /// <summary>How far each level is indented.</summary>
        internal const double Step = 12;

        private CategoryRow(TargetCategory category, CategoryRow parent, bool open) {
            Category = category;
            Parent = parent;
            IsOpen = open;
            Depth = parent == null ? 0 : parent.Depth + 1;
        }

        public TargetCategory Category { get; }
        public string Id => Category.Id;
        public string Name => Category.Name;
        public CategoryRow Parent { get; }
        public int Depth { get; }
        public Thickness Indent => new(Depth * Step, 0, 0, 0);
        public List<CategoryRow> Categories { get; } = new();
        public List<AltitudeRow> Targets { get; } = new();
        /// <summary>Its own targets and those of the categories in it.</summary>
        public IEnumerable<AltitudeRow> AllTargets => Categories.SelectMany(c => c.AllTargets).Concat(Targets);
        public bool HasTargets => AllTargets.Any();
        public string CountText => $"{AllTargets.Count()}";
        public bool IsOpen { get; internal set; }

        /// <summary>All of its targets are ticked, none is, or (null) some are.</summary>
        public bool? IsTicked => AllTargets.All(t => t.IsTicked) ? true : AllTargets.Any(t => t.IsTicked) ? null : false;
        internal void RaiseTicked() => RaisePropertyChanged(nameof(IsTicked));

        private bool isSelected;
        /// <summary>The one the icons above the tree work on.</summary>
        public bool IsSelected { get => isSelected; internal set { if (isSelected == value) { return; } isSelected = value; RaisePropertyChanged(); } }

        private bool isDropTarget;
        /// <summary>A target dragged over it would go here.</summary>
        public bool IsDropTarget { get => isDropTarget; internal set { if (isDropTarget == value) { return; } isDropTarget = value; RaisePropertyChanged(); } }

        private bool isEditing;
        /// <summary>Its name is being typed.</summary>
        public bool IsEditing { get => isEditing; internal set { if (isEditing == value) { return; } isEditing = value; EditText = Name; RaisePropertyChanged(nameof(EditText)); RaisePropertyChanged(); } }
        public string EditText { get; set; }

        public string ToolTip => $"{Name}\nClick to select it for the icons above, double-click to rename it.";

        /// <summary>
        /// The tree, top categories first, with new rows for the targets, numbered down the tree and otherwise in the order given.
        /// The user's own category is left out while it has nothing in it.
        /// </summary>
        public static List<CategoryRow> Build(TargetCategories categories, IReadOnlyList<AltitudeRow> sorted) {
            var byCategory = sorted.ToLookup(r => categories.Of(r.Target));
            int number = 0;
            CategoryRow Row(TargetCategory c, CategoryRow parent) {
                var row = new CategoryRow(c, parent, categories.IsOpen(c.Id));
                row.Categories.AddRange(Rows(c.Id, row));
                row.Targets.AddRange(byCategory[c.Id].Select(r => new AltitudeRow(++number, r.Night) { Category = row, IsTicked = categories.IsTicked(r.Target) }));
                return row;
            }
            List<CategoryRow> Rows(string parentId, CategoryRow parent) =>
                categories.In(parentId).Select(c => Row(c, parent)).Where(r => r.Id != TargetCategories.MineId || r.HasTargets || r.Categories.Count > 0).ToList();
            return Rows(null, null);
        }

        /// <summary>This category and those in it, down the tree.</summary>
        public IEnumerable<CategoryRow> WithSubcategories() => Categories.SelectMany(c => c.WithSubcategories()).Prepend(this);
    }
}
