using CommunityToolkit.Mvvm.Input;
using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>The "My targets" window: checks what is typed or imported as it changes, and keeps the list. UI thread only, except inside Task.Run.</summary>
    public sealed class MyTargetsViewModel : BaseINPC {
        private readonly MyTargetStore store;
        private readonly Func<string, CatalogueAnswer> find;
        private readonly ITargetExchange exchange;
        private int generation;
        private bool nameTyped; // by the user, so it isn't replaced by the name looked up

        /// <param name="find">Looks a name up; called off the UI thread.</param>
        public MyTargetsViewModel(MyTargetStore store, Func<string, CatalogueAnswer> find, ITargetExchange exchange) {
            this.store = store;
            this.find = find;
            this.exchange = exchange;
            AddCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(Add, () => CanAdd);
            OpenCommand = new AsyncRelayCommand(() => OpenAsync(name, position.Value.Ra, position.Value.Dec, RotationValue ?? 0), () => IsValid && RotationValue != null);
            FromFramingCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => Import(Try(exchange.FromFraming), "Framing"));
            FromMountCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => Import(Try(exchange.FromMount), "the mount"));
            FromPlanetariumCommand = new AsyncRelayCommand(async () => Import(await exchange.FromPlanetariumAsync(), "the planetarium"));
            FromFileCommand = new AsyncRelayCommand(() => ImportFilesAsync(exchange.PickFiles()));
            OpenTargetCommand = new AsyncRelayCommand<MyTarget>(t => t == null ? Task.CompletedTask : OpenAsync(t.Name, t.RaHours, t.DecDegrees, t.Rotation));
            RemoveCommand = new CommunityToolkit.Mvvm.Input.RelayCommand<MyTarget>(Remove);
            Reload();
        }

        /// <summary>After a target was added (its name) or removed (its name), or several were added (null).</summary>
        public event Action<string, bool> Changed;

        public CommunityToolkit.Mvvm.Input.RelayCommand AddCommand { get; }
        public AsyncRelayCommand OpenCommand { get; }
        public CommunityToolkit.Mvvm.Input.RelayCommand FromFramingCommand { get; }
        public CommunityToolkit.Mvvm.Input.RelayCommand FromMountCommand { get; }
        public AsyncRelayCommand FromPlanetariumCommand { get; }
        public AsyncRelayCommand FromFileCommand { get; }
        public AsyncRelayCommand<MyTarget> OpenTargetCommand { get; }
        public CommunityToolkit.Mvvm.Input.RelayCommand<MyTarget> RemoveCommand { get; }

        private string input = "";
        /// <summary>Coordinates, or a designation or name.</summary>
        public string Input {
            get => input;
            set { if (input == (value ?? "")) { return; } input = value ?? ""; RaisePropertyChanged(); Checking = CheckAsync(); }
        }

        /// <summary>The check under way, for tests.</summary>
        internal Task Checking { get; private set; } = Task.CompletedTask;

        private string name = "";
        public string Name {
            get => name;
            set { if (name == (value ?? "")) { return; } name = value ?? ""; nameTyped = !string.IsNullOrWhiteSpace(name); RaisePropertyChanged(); RaiseState(); }
        }

        private void SuggestName(string suggestion) {
            if (nameTyped) { return; }
            name = suggestion ?? "";
            RaisePropertyChanged(nameof(Name));
        }

        private string rotation = "0";
        private bool rotationTyped; // by the user, so it stays when the position changes
        /// <summary>The frame's position angle.</summary>
        public string Rotation { get => rotation; set { if (rotation == value) { return; } rotation = value; rotationTyped = true; RaisePropertyChanged(); RaiseState(); } }
        private double? RotationValue => Degrees(rotation) is >= 0 and <= 360 and var v ? v % 360 : null;

        private void SuggestRotation(double degrees) {
            if (rotationTyped) { return; }
            rotation = degrees.ToString("0.##", CultureInfo.InvariantCulture);
            RaisePropertyChanged(nameof(Rotation));
        }

        private static double? Degrees(string text) => double.TryParse(text?.Trim().TrimEnd('°'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

        private string minAltitude = MyTarget.DefaultMinAltitude.ToString(CultureInfo.InvariantCulture);
        public string MinAltitude { get => minAltitude; set { if (minAltitude == value) { return; } minAltitude = value; RaisePropertyChanged(); RaiseState(); } }

        private double? MinAltitudeValue => Degrees(minAltitude) is >= 0 and < 90 and var v ? v : null;

        private (double Ra, double Dec)? position;
        /// <summary>The input is a position, so it can be framed.</summary>
        public bool IsValid => position != null;

        /// <summary>The position in both notations; null until there is one.</summary>
        public string PositionText => position is { } p ? $"{TargetInput.Format(p.Ra, p.Dec)}\n{TargetInput.FormatDegrees(p.Ra, p.Dec)}  (J2000)" : null;

        private string message;
        /// <summary>What was found or done, or what is wrong.</summary>
        public string Message { get => message; private set { message = value; RaisePropertyChanged(); } }

        private bool isProblem;
        public bool IsProblem { get => isProblem; private set { isProblem = value; RaisePropertyChanged(); } }

        private void Say(string text, bool problem = false) { IsProblem = problem; Message = text; }

        /// <summary>Why a valid position can't be added yet; null when it can.</summary>
        public string Missing => !IsValid ? null
            : string.IsNullOrWhiteSpace(name) ? "Give it a name to add it."
            : RotationValue == null ? "The rotation must be from 0 to 360."
            : MinAltitudeValue == null ? "The minimum altitude must be from 0 to under 90." : null;
        public bool CanAdd => IsValid && Missing == null;

        /// <summary>There is a target of this name, which adding this one replaces.</summary>
        private bool Replaces => targets.Any(t => MyTargetStore.SameName(t.Name, name));
        public string AddText => Replaces ? "Update target" : "Add target";
        /// <summary>Beside the buttons: what is missing, or what Add will do.</summary>
        public string Hint => Missing ?? (IsValid && Replaces ? "Replaces the target you already have with this name." : null);

        private void RaiseState() {
            foreach (var p in new[] { nameof(IsValid), nameof(PositionText), nameof(Missing), nameof(CanAdd), nameof(AddText), nameof(Hint) }) { RaisePropertyChanged(p); }
            AddCommand.NotifyCanExecuteChanged();
            OpenCommand.NotifyCanExecuteChanged();
        }

        private IReadOnlyList<MyTarget> targets = Array.Empty<MyTarget>();
        public IReadOnlyList<MyTarget> Targets { get => targets; private set { targets = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(HasTargets)); RaiseState(); } }
        public bool HasTargets => targets.Count > 0;

        public void Reload() {
            try { Targets = store.Load(); } catch (Exception ex) { Fail("Your targets couldn't be read", ex); }
        }

        private void Fail(string what, Exception ex) {
            Logger.Error($"TargetStatus: My targets: {what}: {ex}");
            Say($"{what}: {ex.Message}", problem: true);
        }

        private async Task CheckAsync() {
            int mine = ++generation;
            position = null;
            SuggestRotation(0);
            var read = TargetInput.Parse(input);
            switch (read.Kind) {
                case InputKind.Empty: SuggestName(""); Say(null); break;
                case InputKind.Invalid: Say(read.Message, problem: true); break;
                case InputKind.Coordinates:
                    position = (read.RaHours, read.DecDegrees);
                    SuggestName("");
                    Say(read.Message);
                    break;
                case InputKind.Name:
                    Say("Looking it up in NINA's catalogue…");
                    RaiseState();
                    try {
                        var answer = await Task.Run(() => find(read.Name));
                        if (mine != generation) { return; }
                        if (answer.Object is { } o) {
                            position = (o.RaHours, o.DecDegrees);
                            SuggestName(read.Name);
                            Say($"Found in NINA's catalogue: {o.Text}.");
                        } else { Say(answer.Problem, problem: true); }
                    } catch (Exception ex) {
                        if (mine != generation) { return; }
                        Fail("NINA's catalogue couldn't be read. Give the coordinates instead", ex);
                    }
                    break;
            }
            RaiseState();
        }

        private static ImportedTarget Try(Func<ImportedTarget> read) {
            try { return read(); } catch (Exception ex) {
                Logger.Error($"TargetStatus: My targets: import failed: {ex}");
                return ImportedTarget.None($"The position couldn't be read: {ex.Message}");
            }
        }

        private void Import(ImportedTarget found, string source) {
            if (found.Problem != null) { Say(found.Problem, problem: true); return; }
            Show(found.RaHours, found.DecDegrees, found.Name, found.Rotation);
            Say($"Taken from {source}{(found.Rotation == 0 ? "" : ", with its rotation")}.");
        }

        /// <summary>Target Scheduler's targets (J2000), which an import doesn't add again.</summary>
        internal Func<IReadOnlyList<ImportedTarget>> Scheduled { get; set; } = () => Array.Empty<ImportedTarget>();

        /// <summary>Adds every target in the files the user picks, from the page itself; one too, as there are no fields to put it in.</summary>
        internal Task ImportAllAsync() => ImportFilesAsync(exchange.PickFiles(lists: true), intoFields: false);

        /// <summary>One target goes into the fields, to look over and add. Several are added at once, without the duplicates, and a summary is shown.</summary>
        private async Task ImportFilesAsync(IReadOnlyList<string> paths, bool intoFields = true) {
            if (paths.Count == 0) { return; }
            var found = new List<ImportedTarget>();
            var leftOut = new List<ImportNote>();
            foreach (var path in paths) {
                string file = Path.GetFileName(path);
                try {
                    var inFile = await Task.Run(() => TargetFile.Read(path, find)); // the first look in the catalogue reads all of it
                    found.AddRange(inFile.Where(t => t.Problem == null));
                    leftOut.AddRange(inFile.Where(t => t.Problem != null).Select(t => new ImportNote(t.Name, t.Problem)));
                    if (inFile.Count == 0) { leftOut.Add(new ImportNote(file, "no target with a position in it")); }
                } catch (Exception ex) {
                    Logger.Warning($"TargetStatus: My targets: {path} couldn't be imported: {ex}");
                    leftOut.Add(new ImportNote(file, ex.Message.TrimEnd('.')));
                }
            }
            if (intoFields && found.Distinct().Count() == 1 && leftOut.Count == 0) { Import(found[0], paths.Count == 1 ? Path.GetFileName(paths[0]) : "the files"); return; }

            var added = new List<string>();
            var listed = new List<ImportNote>();
            double minAltitude = (intoFields ? MinAltitudeValue : null) ?? MyTarget.DefaultMinAltitude;
            try {
                (var fresh, listed) = TargetImport.Sort(found, store.Load().Select(t => new ImportedTarget(t.Name, t.RaHours, t.DecDegrees) { Rotation = t.Rotation }).ToList(), Scheduled());
                foreach (var t in fresh) {
                    if (store.Add(new MyTarget(t.Name, t.RaHours, t.DecDegrees) { Rotation = t.Rotation, MinAltitude = minAltitude, Added = DateTime.Now })) { added.Add(t.Name); }
                    else { listed.Add(new ImportNote(t.Name, "already in My targets")); } // another NINA just added it
                }
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: My targets: the imported targets couldn't be saved: {ex}");
                leftOut.Add(new ImportNote(added.Count == 0 ? "All targets" : "The other targets", $"they couldn't be saved: {ex.Message}"));
            }
            Reload();
            var summary = new ImportSummary(added, listed, leftOut);
            if (intoFields) { Say($"{summary.Text}.", problem: added.Count == 0 || leftOut.Count > 0); }
            if (added.Count > 0) { Changed?.Invoke(null, true); }
            exchange.Show(summary);
        }

        /// <summary>Puts a target in the fields; its name and rotation can still be replaced by typing.</summary>
        private void Show(double ra, double dec, string itsName, double itsRotation) {
            nameTyped = rotationTyped = false;
            input = TargetInput.Format(ra, dec);
            RaisePropertyChanged(nameof(Input));
            Checking = CheckAsync(); // coordinates are read at once
            position = (ra, dec); // not rounded to what the text shows
            SuggestName(itsName);
            SuggestRotation(itsRotation);
            RaiseState();
        }

        private void Add() {
            if (!CanAdd || position is not { } p) { return; }
            var target = new MyTarget(name.Trim(), p.Ra, p.Dec) { MinAltitude = MinAltitudeValue.Value, Rotation = RotationValue.Value, Added = DateTime.Now };
            bool replaces = Replaces;
            try {
                bool added = true;
                if (replaces) { store.Put(target); } else { added = store.Add(target); }
                Reload(); // another NINA may have added one of the same name
                if (!added) { return; }
            } catch (Exception ex) { Fail("The target couldn't be saved", ex); return; }
            nameTyped = rotationTyped = false;
            Input = "";
            Say($"{target.Name} {(replaces ? "updated" : "added")}.");
            Changed?.Invoke(target.Name, true);
        }

        /// <summary>Its values go back into the fields, so Add brings it back, changed or not.</summary>
        private void Remove(MyTarget target) {
            if (target == null) { return; }
            try { store.Remove(target.Name); } catch (Exception ex) { Fail("The target couldn't be removed", ex); return; }
            Reload();
            MinAltitude = target.MinAltitude.ToString(CultureInfo.InvariantCulture);
            Show(target.RaHours, target.DecDegrees, target.Name, target.Rotation);
            Say($"{target.Name} removed. Add puts it back.");
            Changed?.Invoke(target.Name, false);
        }

        /// <summary>Removes a target by name, as from the list on the page. Null, or what went wrong.</summary>
        internal string Delete(string itsName) {
            Reload(); // another NINA may have changed the list
            if (targets.FirstOrDefault(t => MyTargetStore.SameName(t.Name, itsName)) is not { } target) { Changed?.Invoke(itsName, false); return null; }
            Remove(target);
            return IsProblem ? Message : null;
        }

        /// <summary>Saves targets (J2000) as an observing list for Stellarium, where the user chooses. Null, or what went wrong.</summary>
        internal async Task<string> ExportAsync(IReadOnlyList<ImportedTarget> exported) {
            if (exchange.PickListToSave() is not { } path) { return null; }
            try {
                await Task.Run(() => StellariumList.Write(path, exported, find, DateTime.Now));
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: My targets: {path} couldn't be saved: {ex}");
                return $"The targets couldn't be exported: {ex.Message}";
            }
            exchange.Tell($"{exported.Count} target{(exported.Count == 1 ? "" : "s")} exported to {Path.GetFileName(path)}. In Stellarium, open Observing lists (Alt+B) and choose Import.");
            return null;
        }

        /// <summary>Goes to Framing with any target (J2000), also one of Target Scheduler's. Null, or what went wrong.</summary>
        internal Task<string> FrameAsync(string itsName, double ra, double dec, double rotation) => exchange.OpenInFramingAsync(itsName, ra, dec, rotation);

        private async Task OpenAsync(string itsName, double ra, double dec, double itsRotation) {
            Say("Opening in Framing…");
            var problem = await exchange.OpenInFramingAsync(itsName?.Trim(), ra, dec, itsRotation);
            Say(problem, problem != null);
        }
    }
}
