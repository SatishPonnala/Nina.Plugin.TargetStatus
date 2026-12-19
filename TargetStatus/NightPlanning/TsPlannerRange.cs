using NINA.Core.Utility;
using NINA.Profile.Interfaces;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>Plans consecutive nights so that each one starts from what the nights before it planned.</summary>
    public interface INightRangeSource {
        /// <summary>Loads the saved progress once. Null when this Target Scheduler can't be used this way.</summary>
        Task<INightRange> OpenAsync(string profileId, CancellationToken token);
    }

    public interface INightRange {
        /// <summary>The next night. Call in date order, one at a time.</summary>
        Task<NightPlanSourceResult> NextAsync(DateTime start, CancellationToken token);
    }

    /// <summary>
    /// Runs TS's own PreviewPlanner inside NINA. TS's REST API reloads the saved progress for every preview, so it can't
    /// carry one night's exposures over to the next. The planner can: it counts planned exposures up in the project list it
    /// is given, in memory, and here every night gets the same list. No planning rule is re-implemented.
    /// <para>Read-only: the targets are marked IsPreview as TS's API does, so TS saves nothing, and TS versions without that
    /// check are refused.</para>
    /// </summary>
    public sealed class TsPlannerRange : INightRangeSource {
        private const string Root = "NINA.Plugin.TargetScheduler.";
        /// <summary>TS's previews share static state, so a cancelled one must finish before the next starts.</summary>
        private static readonly SemaphoreSlim gate = new(1, 1);

        private readonly IProfileService profileService;

        public TsPlannerRange(IProfileService profileService) { this.profileService = profileService; }

        public async Task<INightRange> OpenAsync(string profileId, CancellationToken token) {
            try {
                return await Exclusive<INightRange>(() => Open(profileId), token).ConfigureAwait(false);
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                Logger.Warning($"TargetStatus: NightPlan: Target Scheduler's planner can't be used directly, nights won't build on each other: {ex.GetBaseException().Message}");
                return null;
            }
        }

        private Range Open(string profileId) {
            var ts = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name.StartsWith("NINA.Plugin.TargetScheduler", StringComparison.Ordinal)
                                                                              && a.GetType(Root + "Planning.PreviewPlanner") != null)
                     ?? throw new InvalidOperationException("Target Scheduler isn't loaded");
            string version = ts.GetName().Version.ToString();
            if (!TsRestPlanSource.PreviewIsReadOnly(version)) { throw new InvalidOperationException($"a preview by Target Scheduler {version} changes its database"); }

            // The same steps as TS's APIController.GetPreview.
            var meta = profileService.Profiles.FirstOrDefault(p => p.Id.ToString() == profileId) ?? throw new InvalidOperationException("profile not found");
            var load = Type(ts, "Controls.Util.ProfileLoader", "Util.ProfileLoader").GetMethod("Load", BindingFlags.Public | BindingFlags.Static);
            object profile = load.Invoke(null, new object[] { profileService, meta });
            dynamic database = Activator.CreateInstance(Type(ts, "Database.SchedulerDatabaseInteraction"));
            dynamic loader = Activator.CreateInstance(Type(ts, "Database.SchedulerPlanLoader"), profile);
            dynamic projects = loader.LoadActiveProjects(database.GetContext());
            dynamic preferences = loader.GetProfilePreferences(database.GetContext());
            if (projects != null) {
                foreach (dynamic project in projects) {
                    foreach (dynamic target in project.Targets) {
                        target.IsPreview = true;
                        if (!(bool)target.IsPreview) { throw new InvalidOperationException("targets can't be marked as a preview"); }
                    }
                }
            }
            Logger.Info($"TargetStatus: NightPlan: using the planner of Target Scheduler {version} with progress carried from night to night");
            return new Range(profileService, Type(ts, "Planning.PreviewPlanner"), projects, preferences, version);
        }

        private static Type Type(Assembly ts, params string[] names) =>
            names.Select(n => ts.GetType(Root + n)).FirstOrDefault(t => t != null) ?? throw new MissingMemberException($"{names[0]} not found");

        /// <summary>Runs on a worker thread. Cancelling stops the wait; TS's calculation can't be interrupted and finishes by itself.</summary>
        private static async Task<T> Exclusive<T>(Func<T> work, CancellationToken token) {
            await gate.WaitAsync(token).ConfigureAwait(false);
            var task = Task.Run(() => {
                try { return work(); } finally { gate.Release(); }
            }, CancellationToken.None);
            return await task.WaitAsync(token).ConfigureAwait(false);
        }

        private sealed class Range : INightRange {
            private readonly IProfileService profileService;
            private readonly Type planner;
            private readonly dynamic projects;
            private readonly dynamic preferences;
            private readonly string version;

            public Range(IProfileService profileService, Type planner, object projects, object preferences, string version) {
                this.profileService = profileService;
                this.planner = planner;
                this.projects = projects;
                this.preferences = preferences;
                this.version = version;
            }

            public async Task<NightPlanSourceResult> NextAsync(DateTime start, CancellationToken token) {
                try {
                    var (entries, checks) = await Exclusive(() => Plan(start), token).ConfigureAwait(false);
                    return new NightPlanSourceResult(entries, "Target Scheduler planner", version) { Checks = checks };
                } catch (Exception ex) when (ex is not OperationCanceledException) {
                    throw new NightPlanException($"Target Scheduler's planner failed: {ex.GetBaseException().Message}", ex);
                }
            }

            private (List<ForecastEntry>, List<PlannerCheck>) Plan(DateTime start) {
                if (projects == null) { return (new(), new()); }
                ClearLastNight();
                dynamic preview = Activator.CreateInstance(planner);
                var entries = ToEntries(preview.GetPlanPreview(start, profileService, preferences, projects));
                return (entries, ReadChecks(preview));
            }

            /// <summary>
            /// Puts the targets back to how TS loads them, except for the exposure counts and filter order. TS does the
            /// same after every planned exposure (PreviewPlanner.PrepForNextRun), but not after the night's last look for a target.
            /// </summary>
            private void ClearLastNight() {
                foreach (dynamic project in projects) {
                    project.Rejected = false;
                    project.RejectedReason = null;
                    foreach (dynamic target in project.Targets) {
                        target.Rejected = false;
                        target.RejectedReason = null;
                        target.ScoringResults = null;
                        target.SelectedExposure = null;
                        target.StartTime = target.EndTime = target.CulminationTime = target.MinimumTimeSpanEnd = target.BonusTimeSpanEnd = default(DateTime);
                        target.MeridianWindow = null;
                        foreach (dynamic exposure in target.ExposurePlans) {
                            exposure.Rejected = false;
                            exposure.RejectedReason = null;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// The reasons from TS's planner report (PreviewPlanner.Report, TS 5.10.3 and later). It isn't part of TS's API, so
        /// if it can't be read the plan is still shown, without them.
        /// </summary>
        internal static List<PlannerCheck> ReadChecks(dynamic preview) {
            var checks = new List<PlannerCheck>();
            try {
                dynamic report = preview.Report;
                if (report == null) { return checks; }
                foreach (dynamic section in report.Model.Sections) {
                    if (section.Result == null || section.Result.Kind.ToString() == "Target") { continue; }
                    var targets = new List<TargetReason>();
                    foreach (dynamic row in section.FilterRows) { targets.Add(new TargetReason(row.Target, row.Project, row.FilteredText)); }
                    checks.Add(new PlannerCheck((DateTime)section.PlanTime, targets));
                }
            } catch (Exception ex) {
                Logger.Warning($"TargetStatus: NightPlan: Target Scheduler's planner report couldn't be read, so gaps have no reasons from TS: {ex.GetBaseException().Message}");
                checks.Clear();
            }
            return checks;
        }

        /// <summary>TS plans one exposure at a time: joins them into visits, as TS's API does.</summary>
        internal static List<ForecastEntry> ToEntries(dynamic plans) {
            var entries = new List<ForecastEntry>();
            string id = null, name = null, project = null;
            DateTime from = default, to = default;
            var exposures = new List<PlannedExposure>();

            void Close() {
                if (id != null) {
                    entries.Add(new ForecastEntry(name, false, from, to, string.Join(" · ", exposures.Select(x => $"{x.Filter} {x.Count}×{EntityDetail.FormatExposure(x.Exposure)}")),
                                                  id, project, exposures));
                }
                id = null;
                exposures = new List<PlannedExposure>();
            }

            foreach (dynamic plan in plans) {
                if ((bool)plan.IsWait) {
                    Close();
                    entries.Add(new ForecastEntry("Wait", true, (DateTime)plan.StartTime, (DateTime)plan.WaitForNextTargetTime, null));
                    continue;
                }
                string guid = plan.PlanTarget.TargetGuid;
                if (guid != id) {
                    Close();
                    id = guid;
                    name = plan.PlanTarget.Name;
                    project = plan.PlanTarget.Project.Name;
                    from = plan.StartTime;
                }
                to = plan.EndTime;
                foreach (dynamic instruction in plan.PlanInstructions) {
                    if (((object)instruction).GetType().Name != "PlanTakeExposure") { continue; }
                    string filter = instruction.exposure.FilterName;
                    double length = instruction.exposure.ExposureLength;
                    if (exposures.Count > 0 && exposures[^1] is var last && last.Filter == filter && last.Exposure == length) {
                        exposures[^1] = last with { Count = last.Count + 1 };
                    } else {
                        exposures.Add(new PlannedExposure(filter, length, 1));
                    }
                }
            }
            Close();
            return entries;
        }
    }
}
