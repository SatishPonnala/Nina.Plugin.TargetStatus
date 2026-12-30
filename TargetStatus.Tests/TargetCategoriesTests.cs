using Nina.Plugin.TargetStatus.Altitudes;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using OxyPlot.Annotations;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class TargetCategoriesTests : IDisposable {
        private readonly string folder = Path.Combine(Path.GetTempPath(), $"categories-{Guid.NewGuid():N}");
        private string File => Path.Combine(folder, "TargetCategories.json");

        internal static SkyTarget T(string name, bool mine = false) => new(name, mine ? AltitudeSkyViewModel.MyProject : "P", 5, 40) { MinAltitude = 30, IsMine = mine };

        [Fact]
        public void Changes_AreKeptInTheFile() {
            var c = new TargetCategories(File);
            Assert.Equal(new[] { "Target scheduler targets", "My targets" }, c.In(null).Select(x => x.Name));
            Assert.Equal(TargetCategories.SchedulerId, c.Of(T("A")));
            Assert.Equal(TargetCategories.MineId, c.Of(T("A", mine: true)));
            string winter = c.Add(TargetCategories.SchedulerId), inner = c.Add(winter);
            c.Rename(winter, " Winter ");
            c.Rename(winter, " ");                  // not a name
            c.Rename(TargetCategories.SchedulerId, "TS");
            c.Move(new[] { T("A"), T("B") }, inner);
            c.Move(new[] { T("B") }, winter);
            c.Move(new[] { T("C") }, "nowhere");
            c.Tick(new[] { T("A") }, false);
            c.Open(new[] { winter }, false);

            var again = new TargetCategories(File);
            Assert.Equal(new[] { "TS", "My targets" }, again.In(null).Select(x => x.Name));
            Assert.Equal("Winter", again.In(TargetCategories.SchedulerId).Single().Name);
            Assert.Equal("New category", again.In(winter).Single().Name);
            Assert.Equal((inner, winter, TargetCategories.SchedulerId), (again.Of(T("A")), again.Of(T("B")), again.Of(T("C"))));
            Assert.Equal(TargetCategories.MineId, again.Of(T("A", mine: true)));    // another target of the same name
            Assert.False(again.IsTicked(T("A")));
            Assert.True(again.IsTicked(T("B")));
            Assert.False(again.IsOpen(winter));

            c.Add(null);                            // one NINA's change
            again.Tick(new[] { T("B") }, false);    // doesn't undo the other's
            Assert.Equal(5, new TargetCategories(File).All.Count);
        }

        [Fact]
        public void SchedulersTargets_StayInTheirCategory_AndOwnOnesOutOfIt() {
            var c = new TargetCategories(File);
            string inside = c.Add(c.Add(TargetCategories.SchedulerId)), outside = c.Add(null);
            c.Move(new[] { T("A"), T("Own", mine: true) }, outside);
            Assert.Equal((TargetCategories.SchedulerId, outside), (c.Of(T("A")), c.Of(T("Own", mine: true))));
            c.Move(new[] { T("A"), T("Own", mine: true) }, inside);
            Assert.Equal((inside, outside), (c.Of(T("A")), c.Of(T("Own", mine: true))));
            // Put outside by an earlier version: back where it belongs.
            System.IO.File.WriteAllText(File, System.IO.File.ReadAllText(File).Replace($"\"Category\": \"{inside}\"", $"\"Category\": \"{outside}\""));
            Assert.Equal(TargetCategories.SchedulerId, new TargetCategories(File).Of(T("A")));
        }

        [Fact]
        public void Deleting_KeepsWhatIsInIt() {
            var c = new TargetCategories(File);
            string top = c.Add(TargetCategories.SchedulerId), middle = c.Add(top), low = c.Add(middle);
            c.Move(new[] { T("A") }, middle);
            c.Move(new[] { T("B") }, top);
            c.Delete(middle);
            Assert.Equal(top, c.Of(T("A")));
            Assert.Equal(low, c.In(top).Single().Id);
            c.Delete(top);
            Assert.Equal(TargetCategories.SchedulerId, c.Of(T("A")));
            Assert.Contains(c.In(TargetCategories.SchedulerId), x => x.Id == low);
            string mine = c.Add(null);
            c.Move(new[] { T("Own", mine: true) }, mine);
            c.Delete(mine);
            Assert.Equal(TargetCategories.MineId, c.Of(T("Own", mine: true)));
            c.Delete(TargetCategories.SchedulerId);
            Assert.Contains(c.All, x => x.Id == TargetCategories.SchedulerId);
        }

        [Fact]
        public void ADamagedFile_LosesNoCategory_AndIsKept() {
            Directory.CreateDirectory(folder);
            System.IO.File.WriteAllText(File, """{"Version":1,"Categories":[{"Id":"a","Name":"A","Parent":"b"},{"Id":"b","Name":"B","Parent":"a"},{"Id":"c","Name":"C","Parent":"gone"},null],"Targets":[{"Project":"P","Name":"A","Category":"gone"}]}""");
            var c = new TargetCategories(File);
            int Reached(string p) => c.In(p).Sum(x => 1 + Reached(x.Id));
            Assert.Equal(5, Reached(null));
            Assert.Equal(TargetCategories.SchedulerId, c.Of(T("A")));
            System.IO.File.WriteAllText(File, "{ not json");
            Assert.Equal(2, new TargetCategories(File).All.Count);
            Assert.Single(Directory.GetFiles(folder, "*unreadable*"));
        }

        internal static async Task<AltitudeSkyViewModel> Vm(TargetCategories categories = null, params SkyTarget[] targets) {
            var evening = new DateTime(2026, 12, 19);
            if (targets.Length == 0) { targets = new[] { T("A"), T("B"), T("C"), T("Own", mine: true) }; }
            var vm = new AltitudeSkyViewModel(() => new AltitudeSource("Home", new ObserverSite(44.4, -76.4, 100), null, targets),
                new Nina.Plugin.TargetStatus.NightPlanning.TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))), null, (_, _) => new SkyPosition(12, 0), (_, _) => -30,
                () => evening.AddHours(20), (t, _) => 6 + (t - evening.AddDays(1)).TotalHours) { Categories = categories ?? new(null) };
            await vm.ComputeAsync();
            return vm;
        }

        private static string Show(AltitudeSkyViewModel vm) => string.Join(" ", vm.Lines.Select(l => l is CategoryRow c ? $"{new string('>', c.Depth)}[{c.Name}]" : $"{((AltitudeRow)l).Number}{((AltitudeRow)l).Name}"));

        [Fact]
        public Task Tree_HasCategoriesInCategories_AndNumbersDownIt() => OneThread.Run(async () => {
            var vm = await Vm(new TargetCategories(File));
            Assert.Equal("[Target scheduler targets] 1A 2B 3C [My targets] 4Own", Show(vm));
            vm.AddCategory(null, vm.Rows.Where(r => r.Name is "B"));         // made where B can be
            var row = vm.SelectedCategory;
            Assert.True(row.IsEditing);
            Assert.Equal("New category", row.EditText);
            row.EditText = "Winter";
            vm.EndRename(row, save: true);
            Assert.Equal("[Target scheduler targets] >[Winter] 1B 2A 3C [My targets] 4Own", Show(vm));

            vm.AddCategoryCommand.Execute(null);            // in the selected one
            vm.SelectedCategory.EditText = "Never";
            vm.EndRename(vm.SelectedCategory, save: false);
            vm.MoveTo(vm.Rows.Where(r => r.Name is "C" or "Own"), vm.SelectedCategory.Id);  // Own can't
            Assert.Equal("[Target scheduler targets] >[Winter] >>[New category] 1C 2B 3A [My targets] 4Own", Show(vm));
            vm.ToggleOpen(vm.AllCategories.Single(c => c.Name == "Winter"));
            Assert.Equal("[Target scheduler targets] >[Winter] 3A [My targets] 4Own", Show(vm));
            Assert.Equal(4, vm.Rows.Count);                 // closed, but still charted
            vm.Reveal(vm.Rows.Single(r => r.Name == "C").Category);
            Assert.Equal(8, vm.Lines.Count);

            vm.DeleteCategory(vm.AllCategories.Single(c => c.Name == "New category"));
            vm.Sort = vm.SortChoices.Single(s => s.Sort == AltitudeSort.Name);
            vm.Descending = true;
            Assert.Equal("[Target scheduler targets] >[Winter] 1C 2B 3A [My targets] 4Own", Show(vm));  // sorted inside each
            vm.SelectedCategory = vm.AllCategories.Single(c => c.Name == "Winter");
            Assert.True(vm.CanDeleteCategory);
            vm.DeleteCategory(vm.SelectedCategory);
            vm.AddCategory(null, vm.Rows.Where(r => r.Name is "A" or "Own"));     // of a mixture, the user's own
            vm.EndRename(vm.SelectedCategory, save: true);
            Assert.Equal("[Target scheduler targets] 1C 2B 3A [New category] 4Own", Show(vm));    // My targets is empty now
            Assert.Equal(Show(vm).Replace("1C 2B 3A", "1A 2B 3C"), Show(await Vm(new TargetCategories(File))));    // next session
        });

        [Fact]
        public Task Unticked_TargetsAreListed_ButNotOnTheCharts() => OneThread.Run(async () => {
            var vm = await Vm();
            var dark = new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange);
            AltitudeRow Row(string name) => vm.Rows.Single(r => r.Name == name);
            int Curves() => AltitudeSkyChart.BuildMain(vm.Sky, vm.Rows, vm.Hovered, dark, false, 800, 300).Series.Select(s => s.Tag).OfType<AltitudeRow>().Distinct().Count();
            double[] Bars() => AltitudeSkyChart.BuildStrip(vm.Sky, vm.Lines, null, dark).Annotations.OfType<RectangleAnnotation>().Where(r => r.MaximumY < 50 && r.MaximumY - r.MinimumY is > 0.5 and < 0.6)
                .Select(r => Math.Round((r.MinimumY + r.MaximumY) / 2)).OrderBy(y => y).ToArray();
            var ts = vm.AllCategories[0];
            Assert.True(ts.IsTicked);
            Assert.Equal(4, Curves());
            Assert.Equal(new double[] { 1, 2, 3, 5 }, Bars());

            vm.Toggle(Row("B"));
            var same = Row("B");
            vm.ToggleTicked(same);
            Assert.Same(same, Row("B"));
            Assert.False(vm.HasPins);
            Assert.Null(ts.IsTicked);                       // some of it
            Assert.Equal(new double[] { 1, 3, 5 }, Bars());
            vm.Hovered = same;
            Assert.Equal(3, Curves());
            Assert.Contains("1 unticked", vm.Summary);
            vm.ToggleTicked(ts);
            Assert.True(ts.IsTicked);
            vm.ToggleTicked(ts);
            Assert.False(ts.IsTicked);
            Assert.Equal(new double[] { 5 }, Bars());
            vm.Toggle(Row("A"));                            // pinning one brings it back
            Assert.True(Row("A").IsTicked && Row("A").IsPinned);
            Assert.Equal(new double[] { 1, 5 }, Bars());
        });

        public void Dispose() { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Collection("Windows")]
    public class CategoryViewTests {
        private static IEnumerable<DependencyObject> All(DependencyObject root) {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var d in All(child)) { yield return d; }
            }
        }

        [Fact]
        public void Tree_IsWorkedWithTheMouse() {
            Exception failure = null;
            var thread = new Thread(() => {
                try {
                    void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    var vm = TargetCategoriesTests.Vm().GetAwaiter().GetResult();
                    var view = new AltitudeSkyView { DataContext = vm };
                    var window = new Window { Content = view, Left = -5000, Top = -5000, Width = 1200, Height = 900, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                    window.Show();
                    var end = DateTime.Now.AddSeconds(20);
                    do { Settle(); Thread.Sleep(10); } while (vm.IsBusy && DateTime.Now < end);

                    FrameworkElement Part(string row, string tag) => All(view.Names).OfType<ListBoxItem>().Where(i => i.DataContext is AltitudeRow r ? r.Name == row : i.DataContext is CategoryRow c && c.Name == row)
                        .SelectMany(All).OfType<FrameworkElement>().First(e => tag == null ? e is TextBlock t && t.Text == row : Equals(e.Tag, tag));
                    void Click(FrameworkElement e) {
                        foreach (var ev in new[] { Mouse.PreviewMouseDownEvent, Mouse.PreviewMouseUpEvent }) {
                            e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = ev });
                        }
                        Settle();
                    }
                    AltitudeRow Row(string name) => vm.Rows.Single(r => r.Name == name);

                    Click(Part("A", "tick"));
                    Assert.False(Row("A").IsTicked);
                    Assert.False(Row("A").IsPinned);
                    Click(Part("Target scheduler targets", "tick"));
                    Assert.True(Row("A").IsTicked);
                    Click(Part("A", null));
                    Assert.True(Row("A").IsPinned);
                    Click(Part("Target scheduler targets", "expand"));
                    Assert.Equal(3, vm.Lines.Count);
                    Click(Part("Target scheduler targets", "expand"));
                    Assert.Equal(6, vm.Lines.Count);

                    // Named in place, and a click elsewhere keeps the name, and still does what it is for.
                    var menu = view.MoveMenu(new[] { Row("B") }, view.Names);
                    Assert.Equal(new[] { "Move B to", "Target scheduler targets  ✓", "My targets", "New category…" }, menu.Items.Cast<MenuItem>().Select(i => (string)i.Header));
                    menu.Items.Cast<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.IsOpen = false;
                    Settle();
                    var box = All(view.Names).OfType<TextBox>().Single(b => b.IsVisible);
                    Assert.Equal("New category", box.Text);
                    box.Text = "Winter";
                    Click(Part("C", "tick"));
                    Assert.Equal(new[] { "Winter" }, vm.AllCategories.Where(c => !TargetCategories.IsBuiltIn(c.Id)).Select(c => c.Name));
                    Assert.False(Row("C").IsTicked);
                    Assert.Equal("Winter", Row("B").Category.Name);
                    Assert.DoesNotContain(All(view.Names).OfType<TextBox>(), b => b.IsVisible);

                    // A press that moves is a drag to where it is let go, if the target can be there.
                    void Press(string name) => Part(name, null).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
                    CategoryRow Category(string name) => vm.AllCategories.Single(c => c.Name == name);
                    bool pinned = Row("C").IsPinned;
                    Press("C");
                    view.ShowDropPlace(Category("My targets"));
                    Assert.Contains("Target Scheduler project", view.DragText.Text);
                    Assert.False(Category("My targets").IsDropTarget);
                    view.ReleaseRow(keep: true);
                    Assert.Equal("Target scheduler targets", Row("C").Category.Name);
                    Press("C");
                    view.ShowDropPlace(Row("B"));                    // on a target: its category
                    Assert.True(Category("Winter").IsDropTarget);
                    Assert.Equal("C → Winter", view.DragText.Text);
                    Assert.True(view.DragTip.IsOpen);
                    view.ShowDropPlace(null);
                    Assert.False(Category("Winter").IsDropTarget);
                    view.ShowDropPlace(Category("Winter"));
                    view.ReleaseRow(keep: true);
                    Settle();
                    Assert.Equal("Winter", Row("C").Category.Name);
                    Assert.Equal(pinned, Row("C").IsPinned);    // a drag isn't a click
                    Assert.False(view.DragTip.IsOpen);
                    Assert.Null(Mouse.Captured);
                    Press("Own");
                    view.ShowDropPlace(Category("Winter"));
                    Assert.Contains("Only Target Scheduler", view.DragText.Text);
                    view.ReleaseRow(keep: false);

                    // Selecting is what the icons go by.
                    vm.SelectedCategory = null;
                    Assert.False(vm.RenameCategoryCommand.CanExecute(null));
                    Click(Part("Winter", null));
                    Assert.Equal("Winter", vm.SelectedCategory.Name);
                    vm.RenameCategoryCommand.Execute(null);
                    Settle();
                    box = All(view.Names).OfType<TextBox>().Single(b => b.IsVisible);
                    box.Text = "Other";
                    box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                    Settle();
                    Assert.Equal("Winter", vm.SelectedCategory.Name);
                    window.Close();
                } catch (Exception ex) { failure = ex; } finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
        }
    }
}
