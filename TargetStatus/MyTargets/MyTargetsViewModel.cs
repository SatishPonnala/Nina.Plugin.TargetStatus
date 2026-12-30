using CommunityToolkit.Mvvm.Input;
using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Globalization;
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
            OpenCommand = new AsyncRelayCommand(() => OpenAsync(name, position.Value.Ra, position.Value.Dec), () => IsValid);
            FromFramingCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => Import(Try(exchange.FromFraming), "Framing"));
            FromMountCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => Import(Try(exchange.FromMount), "the mount"));
            FromPlanetariumCommand = new AsyncRelayCommand(async () => Import(await exchange.FromPlanetariumAsync(), "the planetarium"));
            OpenTargetCommand = new AsyncRelayCommand<MyTarget>(t => t == null ? Task.CompletedTask : OpenAsync(t.Name, t.RaHours, t.DecDegrees));
            RemoveCommand = new CommunityToolkit.Mvvm.Input.RelayCommand<MyTarget>(Remove);
            Reload();
        }

        /// <summary>After a target was added (its name) or removed (its name).</summary>
        public event Action<string, bool> Changed;

        public CommunityToolkit.Mvvm.Input.RelayCommand AddCommand { get; }
        public AsyncRelayCommand OpenCommand { get; }
        public CommunityToolkit.Mvvm.Input.RelayCommand FromFramingCommand { get; }
        public CommunityToolkit.Mvvm.Input.RelayCommand FromMountCommand { get; }
        public AsyncRelayCommand FromPlanetariumCommand { get; }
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

        private string minAltitude = MyTarget.DefaultMinAltitude.ToString(CultureInfo.InvariantCulture);
        public string MinAltitude { get => minAltitude; set { if (minAltitude == value) { return; } minAltitude = value; RaisePropertyChanged(); RaiseState(); } }

        private double? MinAltitudeValue =>
            double.TryParse(minAltitude?.Trim().TrimEnd('°'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0 and < 90 ? v : null;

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
            : targets.Any(t => MyTargetStore.SameName(t.Name, name)) ? "You already have a target with this name."
            : MinAltitudeValue == null ? "The minimum altitude must be from 0 to under 90." : null;
        public bool CanAdd => IsValid && Missing == null;

        private void RaiseState() {
            foreach (var p in new[] { nameof(IsValid), nameof(PositionText), nameof(Missing), nameof(CanAdd) }) { RaisePropertyChanged(p); }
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
            Show(TargetInput.Format(found.RaHours, found.DecDegrees), found.Name);
            Say($"Taken from {source}.");
        }

        /// <summary>Puts a position and name in the fields; the name can still be replaced by typing.</summary>
        private void Show(string coordinates, string itsName) {
            nameTyped = false;
            input = coordinates;
            RaisePropertyChanged(nameof(Input));
            Checking = CheckAsync(); // coordinates are read at once
            SuggestName(itsName);
            RaiseState();
        }

        private void Add() {
            if (!CanAdd || position is not { } p) { return; }
            var target = new MyTarget(name.Trim(), p.Ra, p.Dec) { MinAltitude = MinAltitudeValue.Value, Added = DateTime.Now };
            try {
                bool added = store.Add(target);
                Reload(); // another NINA may have added one of the same name
                if (!added) { return; }
            } catch (Exception ex) { Fail("The target couldn't be saved", ex); return; }
            nameTyped = false;
            Input = "";
            Say($"{target.Name} added.");
            Changed?.Invoke(target.Name, true);
        }

        /// <summary>Its values go back into the fields, so Add brings it back, changed or not.</summary>
        private void Remove(MyTarget target) {
            if (target == null) { return; }
            try { store.Remove(target.Name); } catch (Exception ex) { Fail("The target couldn't be removed", ex); return; }
            Reload();
            MinAltitude = target.MinAltitude.ToString(CultureInfo.InvariantCulture);
            Show(target.CoordinatesText, target.Name);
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

        /// <summary>Goes to Framing with any target (J2000), also one of Target Scheduler's. Null, or what went wrong.</summary>
        internal Task<string> FrameAsync(string itsName, double ra, double dec, double rotation) => exchange.OpenInFramingAsync(itsName, ra, dec, rotation);

        private async Task OpenAsync(string itsName, double ra, double dec) {
            Say("Opening in Framing…");
            var problem = await exchange.OpenInFramingAsync(itsName?.Trim(), ra, dec);
            Say(problem, problem != null);
        }
    }
}
