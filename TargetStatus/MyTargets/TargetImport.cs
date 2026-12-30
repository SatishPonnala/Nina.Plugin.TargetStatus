using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>A target that wasn't added, or a file that couldn't be read, and why.</summary>
    public sealed record ImportNote(string Name, string Why) {
        /// <summary>After the name.</summary>
        public string WhyText => Why == null ? "" : $" – {Why}";
    }

    /// <summary>What an import did.</summary>
    /// <param name="Listed">Duplicates.</param>
    public sealed record ImportSummary(IReadOnlyList<string> Added, IReadOnlyList<ImportNote> Listed, IReadOnlyList<ImportNote> LeftOut) {
        /// <summary>"3 targets added · 2 duplicates skipped · 1 left out".</summary>
        public string Text => string.Join(" · ", new[] {
            Added.Count == 0 ? "No targets added" : $"{Added.Count} target{(Added.Count == 1 ? "" : "s")} added",
            Listed.Count == 0 ? null : $"{Listed.Count} duplicate{(Listed.Count == 1 ? "" : "s")} skipped",
            LeftOut.Count == 0 ? null : $"{LeftOut.Count} left out",
        }.Where(t => t != null));

        public IReadOnlyList<ImportGroup> Groups => new[] {
            new ImportGroup("Added to My targets", Added.Select(n => new ImportNote(n, null)).ToList()), new ImportGroup("Duplicates, skipped", Listed), new ImportGroup("Left out", LeftOut),
        }.Where(g => g.Notes.Count > 0).ToList();
    }

    public sealed record ImportGroup(string Heading, IReadOnlyList<ImportNote> Notes);

    /// <summary>Decides which targets of an import are new.</summary>
    public static class TargetImport {
        /// <summary>Degrees. Catalogues differ by this much about where an object is.</summary>
        private const double SamePlace = 0.05;

        /// <param name="mine">The user's own targets.</param>
        /// <param name="scheduled">Target Scheduler's.</param>
        /// <returns>Those to add, each with a name of its own, and the duplicates.</returns>
        public static (List<ImportedTarget> New, List<ImportNote> Listed) Sort(IEnumerable<ImportedTarget> found, IReadOnlyList<ImportedTarget> mine, IReadOnlyList<ImportedTarget> scheduled) {
            var added = new List<(ImportedTarget Target, string As)>();
            var listed = new List<ImportNote>();
            foreach (var t in found) {
                string Where(IEnumerable<ImportedTarget> list, string place) =>
                    list.FirstOrDefault(e => SameName(e, t)) is not null ? $"already in {place}" : list.FirstOrDefault(e => IsSame(e, t)) is { } same ? $"already in {place} as {same.Name}" : null;
                // In one import the same name can stand for another frame, as in a sequence, and the same place for another rotation.
                string twice = added.Where(a => Math.Abs(a.Target.Rotation - t.Rotation) < 0.5 && (SameName(a.Target, t) ? Distance(a.Target, t) <= SamePlace : IsSame(a.Target, t)))
                                    .Select(a => SameName(a.Target, t) ? "more than once in this import" : $"the same as {a.As} in this import").FirstOrDefault();
                if ((Where(mine, "My targets") ?? Where(scheduled, "Target Scheduler") ?? twice) is { } why) { listed.Add(new ImportNote(t.Name, why)); continue; }
                string free = t.Name;
                for (int i = 2; mine.Select(m => m.Name).Concat(added.Select(a => a.As)).Any(n => MyTargetStore.SameName(n, free)); i++) { free = $"{t.Name} ({i})"; }
                added.Add((t, free));
            }
            return (added.Select(a => a.Target with { Name = a.As }).ToList(), listed);
        }

        /// <summary>However it is spelt: "SH 2-155" and "Sh2-155".</summary>
        private static bool SameName(ImportedTarget a, ImportedTarget b) => MyTargetStore.SameName(a.Name, b.Name) || ObjectCatalogue.Key(a.Name) == ObjectCatalogue.Key(b.Name);

        /// <summary>The same name or place, or framed close to the same object: "SH 2-155" and "Sh2-155 Cave Nebula", but not two panels of a mosaic.</summary>
        private static bool IsSame(ImportedTarget a, ImportedTarget b) {
            double distance = Distance(a, b);
            return SameName(a, b) || distance <= SamePlace
                || (distance < 1 && StellariumList.ObjectIn(a.Name) is { } x && StellariumList.ObjectIn(b.Name) is { } y && ObjectCatalogue.Key(x) == ObjectCatalogue.Key(y));
        }

        /// <summary>Degrees; good enough close by.</summary>
        internal static double Distance(ImportedTarget a, ImportedTarget b) {
            double ra = Math.IEEERemainder((a.RaHours - b.RaHours) * 15, 360) * Math.Cos(b.DecDegrees * Math.PI / 180);
            return Math.Sqrt(ra * ra + Math.Pow(a.DecDegrees - b.DecDegrees, 2));
        }
    }
}
