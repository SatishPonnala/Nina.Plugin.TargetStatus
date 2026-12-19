using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>What a plan source returned for a night.</summary>
    public sealed record NightPlanSourceResult(IReadOnlyList<ForecastEntry> Entries, string SourceName, string TsVersion) {
        /// <summary>The planner's report for the times it didn't image (waits, and stopping). Only from TS's planner, never from the API.</summary>
        public IReadOnlyList<PlannerCheck> Checks { get; init; } = Array.Empty<PlannerCheck>();
    }

    /// <summary>One look by TS's planner that ended in waiting or stopping, with each target's state then, in TS's words.</summary>
    public sealed record PlannerCheck(DateTime At, IReadOnlyList<TargetReason> Targets);

    public sealed record TargetReason(string Target, string Project, string Reason);

    /// <summary>Gets a night's plan from Target Scheduler's own planner.</summary>
    public interface INightPlanSource {
        /// <param name="activeProfileId">TS runs one API server, configured by the active profile.</param>
        /// <exception cref="NightPlanException">With a message to show the user.</exception>
        Task<NightPlanSourceResult> GetPlanAsync(string activeProfileId, string profileId, DateTime start, CancellationToken token);
    }

    public sealed class NightPlanException : Exception {
        public NightPlanException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// TS's read-only REST API. <c>GET /profiles/{id}/preview?startTime=…</c> runs TS's own Scheduler Preview for any
    /// date, so every TS rule applies and none is re-implemented here.
    /// </summary>
    public sealed class TsRestPlanSource : INightPlanSource {
        private readonly TsDatabase database;
        private readonly string databasePath;
        private readonly HttpClient http;

        public TsRestPlanSource(string databasePath = null, HttpMessageHandler handler = null) {
            this.databasePath = databasePath ?? TsDatabase.DefaultPath;
            database = new TsDatabase(this.databasePath);
            http = handler == null ? TsPreviewClient.Http : new HttpClient(handler);
        }

        public async Task<NightPlanSourceResult> GetPlanAsync(string activeProfileId, string profileId, DateTime start, CancellationToken token) {
            if (!File.Exists(databasePath)) {
                throw new NightPlanException("Target Scheduler isn't installed (or has never run): its database was not found.");
            }
            TsApiSettings api;
            try {
                api = database.LoadApiSettings(activeProfileId);
            } catch (TsDatabaseException ex) {
                throw new NightPlanException(ex.Message, ex);
            }
            if (api == null || !api.Enabled || api.Port <= 0) {
                throw new NightPlanException("Target Scheduler's API is off for the active profile. Turn it on in Target Scheduler: " +
                                             "profile preferences → API Preferences (Target Scheduler 5.9.6 or later).");
            }

            try {
                string version = await TsPreviewClient.FetchVersionAsync(http, api.Port, token).ConfigureAwait(false);
                if (!PreviewIsReadOnly(version)) {
                    throw new NightPlanException($"Target Scheduler {version} changes its filter order in the database when it runs a preview. " +
                                                 "Update it to 5.9.6 or later (NINA 3.2), or 5.10.4 or later (NINA 3.3), to use the Night Plan.");
                }
                Logger.Info($"TargetStatus: NightPlan: GET preview from Target Scheduler {version}, port {api.Port}, start {start:yyyy-MM-dd HH:mm:ss}");
                var entries = await TsPreviewClient.FetchAsync(http, api.Port, profileId, start, token).ConfigureAwait(false);
                Logger.Info($"TargetStatus: NightPlan: {entries.Count} entries");
                return new NightPlanSourceResult(entries, "Target Scheduler API", version);
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                throw;
            } catch (OperationCanceledException ex) {
                throw new NightPlanException("Target Scheduler took too long to answer. Try again in a moment.", ex);
            } catch (HttpRequestException ex) when (ex.StatusCode != null) {
                throw new NightPlanException($"Target Scheduler's API returned an error ({(int)ex.StatusCode}). See Target Scheduler's log.", ex);
            } catch (HttpRequestException ex) {
                throw new NightPlanException($"Target Scheduler's API isn't answering on port {api.Port}. Check that Target Scheduler is " +
                                             "installed and enabled, and restart NINA if you just turned the API on.", ex);
            } catch (System.Text.Json.JsonException ex) {
                throw new NightPlanException("Target Scheduler's API sent an answer this plugin can't read. This Target Scheduler version may not be supported.", ex);
            }
        }

        /// <summary>
        /// Before 5.9.6 (NINA 3.2 releases) and 5.10.4 (NINA 3.3 releases) a TS preview saved the advanced filter cadence
        /// to the live database (BaseExposureSelector.UpdateFilterCadences had no IsPreview check).
        /// </summary>
        internal static bool PreviewIsReadOnly(string version) =>
            Version.TryParse(version, out var v)
            && (v >= new Version(5, 10, 4) || (v >= new Version(5, 9, 6) && v < new Version(5, 10)));
    }
}
