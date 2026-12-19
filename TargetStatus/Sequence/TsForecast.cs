using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus.Sequence {

    /// <summary>One line of a preview entry's exposure plan: filter, exposure length (s), how many.</summary>
    public sealed record PlannedExposure(string Filter, double Exposure, int Count);

    /// <summary>One entry of Target Scheduler's night preview: a target visit or a wait.</summary>
    public sealed class ForecastEntry {
        public ForecastEntry(string name, bool isWait, DateTime start, DateTime end, string exposures,
                             string targetId = null, string project = null, IReadOnlyList<PlannedExposure> plan = null) {
            Name = name;
            IsWait = isWait;
            Start = start;
            End = end;
            Exposures = exposures;
            TargetId = targetId;
            Project = project;
            Plan = plan ?? Array.Empty<PlannedExposure>();
        }

        /// <summary>The visit's exposure plan as TS's preview lists it.</summary>
        public IReadOnlyList<PlannedExposure> Plan { get; }

        /// <summary>The target's name (null-safe: "Target" when TS gives none, "Wait" for a wait period).</summary>
        public string Name { get; }
        /// <summary>TS's target GUID (the preview's "Id").</summary>
        public string TargetId { get; }
        /// <summary>The target's project, looked up through TS's projects API; null when unknown.</summary>
        public string Project { get; }

        public ForecastEntry WithProject(string project) => new(Name, IsWait, Start, End, Exposures, TargetId, project, Plan);

        public bool IsWait { get; }
        public DateTime Start { get; }
        public DateTime End { get; }
        /// <summary>"Ha 20×300s · OIII 10×300s".</summary>
        public string Exposures { get; }
    }

    /// <summary>
    /// The whole night's plan from Target Scheduler's Scheduler Preview (its local API), merged across fetches:
    /// entries that ended before the latest preview began are kept, so the list covers the whole night.
    /// Immutable: a new fetch produces a new instance.
    /// </summary>
    public sealed class TsForecast {
        public TsForecast(IReadOnlyList<ForecastEntry> entries, DateTime? fetchedAt, string message, object key = null) {
            Entries = entries ?? Array.Empty<ForecastEntry>();
            FetchedAt = fetchedAt;
            Message = message;
            Key = key ?? new object();
        }

        public IReadOnlyList<ForecastEntry> Entries { get; }
        public DateTime? FetchedAt { get; }
        /// <summary>Why there is no (fresh) plan: API off, TS unreachable, fetching...</summary>
        public string Message { get; }
        /// <summary>Stable identity of the "Tonight's plan" row across fetches (keeps its fold state).</summary>
        public object Key { get; }

        public static TsForecast Empty(string message) => new(null, null, message);

        public TsForecast WithMessage(string message) => new(Entries, FetchedAt, message, Key);

        /// <summary>Keep this forecast's entries that ended before the fresh preview starts, then the fresh preview.</summary>
        public TsForecast Merge(IReadOnlyList<ForecastEntry> fresh, DateTime fetchedAt) {
            var firstStart = fresh.Count > 0 ? fresh.Min(e => e.Start) : fetchedAt;
            var kept = Entries.Where(e => e.End <= firstStart && e.End <= fetchedAt);
            return new TsForecast(kept.Concat(fresh.OrderBy(e => e.Start)).ToList(), fetchedAt, null, Key);
        }

        /// <summary>Parses the JSON from GET /ts/v0/profiles/{id}/preview (TS 5.9+). Unknown fields are ignored.</summary>
        public static List<ForecastEntry> ParsePreview(string json) {
            var list = new List<ForecastEntry>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) { return list; }
            foreach (var e in doc.RootElement.EnumerateArray()) {
                if (e.ValueKind != JsonValueKind.Object) { continue; }
                var start = Time(Prop(e, "StartTime"));
                var end = Time(Prop(e, "EndTime"));
                if (start == null || end == null) { continue; }
                bool wait = Prop(e, "WaitPeriod") is { ValueKind: JsonValueKind.True };
                string name = Prop(e, "Name") is { ValueKind: JsonValueKind.String } n ? n.GetString() : null;

                var parts = new List<string>();
                var plan = new List<PlannedExposure>();
                if (Prop(e, "ExposurePlan") is { ValueKind: JsonValueKind.Array } plans) {
                    foreach (var p in plans.EnumerateArray()) {
                        string filter = Prop(p, "FilterName") is { ValueKind: JsonValueKind.String } f ? f.GetString() : "?";
                        int count = Prop(p, "Count") is { ValueKind: JsonValueKind.Number } c && c.TryGetInt32(out int ci) ? ci : 0;
                        double exp = Prop(p, "Exposure") is { ValueKind: JsonValueKind.Number } x && x.TryGetDouble(out double xd) ? xd : 0;
                        parts.Add($"{filter} {count}×{EntityDetail.FormatExposure(exp)}");
                        plan.Add(new PlannedExposure(filter, exp, count));
                    }
                }
                string id = Prop(e, "Id") is { ValueKind: JsonValueKind.String } i ? i.GetString() : null;
                list.Add(new ForecastEntry(wait ? "Wait" : (string.IsNullOrWhiteSpace(name) ? "Target" : name), wait,
                                           start.Value, end.Value, parts.Count == 0 ? null : string.Join(" · ", parts), id, plan: plan));
            }
            return list;
        }

        /// <summary>
        /// Target GUID → project name, from GET /profiles/{id}/projects (Id, Name, State) and GET /projects/{id}/targets
        /// (Id, Name). Keys are lower-case.
        /// </summary>
        public static Dictionary<string, string> ParseTargetProjects(string projectsJson, Func<string, string> targetsJsonFor) {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var doc = JsonDocument.Parse(projectsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) { return map; }
            foreach (var p in doc.RootElement.EnumerateArray()) {
                if (p.ValueKind != JsonValueKind.Object) { continue; }
                if (Prop(p, "Id") is not { ValueKind: JsonValueKind.String } pid || Prop(p, "Name") is not { ValueKind: JsonValueKind.String } pname) { continue; }
                // The preview only plans active projects: don't ask for the others' targets.
                if (Prop(p, "State") is { ValueKind: JsonValueKind.String } st && !string.Equals(st.GetString(), "Active", StringComparison.OrdinalIgnoreCase)) { continue; }
                string targetsJson = targetsJsonFor(pid.GetString());
                if (string.IsNullOrEmpty(targetsJson)) { continue; }
                using var targets = JsonDocument.Parse(targetsJson);
                if (targets.RootElement.ValueKind != JsonValueKind.Array) { continue; }
                foreach (var t in targets.RootElement.EnumerateArray()) {
                    if (t.ValueKind == JsonValueKind.Object && Prop(t, "Id") is { ValueKind: JsonValueKind.String } tid) {
                        map[tid.GetString()] = pname.GetString();
                    }
                }
            }
            return map;
        }

        private static JsonElement? Prop(JsonElement e, string name) {
            foreach (var p in e.EnumerateObject()) {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { return p.Value; }
            }
            return null;
        }

        private static DateTime? Time(JsonElement? e) {
            if (e is not { ValueKind: JsonValueKind.String } s) { return null; }
            return DateTimeOffset.TryParse(s.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto)
                ? dto.LocalDateTime : null;
        }
    }

    /// <summary>Calls Target Scheduler's local, read-only HTTP API for its night preview.</summary>
    public static class TsPreviewClient {
        /// <summary>
        /// Without startTime TS previews from midday of the current date, which after midnight is the *next* night.
        /// So always pass "now" (ISO 8601 local time, which TS's query binding parses in any culture).
        /// </summary>
        public static string PreviewUrl(int port, string profileId, DateTime startTime) =>
            $"http://localhost:{port}/ts/v0/profiles/{Uri.EscapeDataString(profileId)}/preview" +
            $"?startTime={Uri.EscapeDataString(startTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture))}";

        internal static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

        /// <summary>TS's version, e.g. "5.11.0.0".</summary>
        internal static async Task<string> FetchVersionAsync(HttpClient http, int port, CancellationToken token) =>
            (await http.GetStringAsync($"http://localhost:{port}/ts/v0/version", token).ConfigureAwait(false)).Trim().Trim('"');

        public static Task<List<ForecastEntry>> FetchAsync(int port, string profileId, DateTime startTime, CancellationToken token) =>
            FetchAsync(Http, port, profileId, startTime, token);

        internal static async Task<List<ForecastEntry>> FetchAsync(HttpClient http, int port, string profileId, DateTime startTime, CancellationToken token) {
            using var response = await http.GetAsync(PreviewUrl(port, profileId, startTime), token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var entries = TsForecast.ParsePreview(json);

            // The preview names targets only: put each under its project (read-only API calls, no side effects).
            try {
                var map = await FetchTargetProjectsAsync(http, port, profileId, token).ConfigureAwait(false);
                return entries.Select(e => e.TargetId != null && map.TryGetValue(e.TargetId, out var p) ? e.WithProject(p) : e).ToList();
            } catch when (!token.IsCancellationRequested) {
                return entries; // projects then come from TS's own log where the target has run
            }
        }

        private static async Task<Dictionary<string, string>> FetchTargetProjectsAsync(HttpClient http, int port, string profileId, CancellationToken token) {
            string root = $"http://localhost:{port}/ts/v0";
            string projects = await http.GetStringAsync($"{root}/profiles/{Uri.EscapeDataString(profileId)}/projects", token).ConfigureAwait(false);
            // Collect each active project's targets first (async), then parse synchronously.
            var targetsByProject = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            TsForecast.ParseTargetProjects(projects, id => { targetsByProject[id] = null; return null; });
            foreach (var id in targetsByProject.Keys.ToList()) {
                targetsByProject[id] = await http.GetStringAsync($"{root}/projects/{Uri.EscapeDataString(id)}/targets", token).ConfigureAwait(false);
            }
            return TsForecast.ParseTargetProjects(projects, id => targetsByProject.TryGetValue(id, out var j) ? j : null);
        }
    }
}
