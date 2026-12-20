using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.IO;

namespace Nina.Plugin.TargetStatus.Data {

    public sealed record TsApiSettings(bool Enabled, int Port);

    /// <summary>As stored by TS; the epoch code is NINA's <c>Epoch</c>. The altitude limits are the project's (maximum 0: none).</summary>
    public sealed record TsCoordinates(double RaHours, double DecDegrees, int EpochCode, double MinAltitude, double MaxAltitude);

    public sealed class TsDatabaseException : Exception {
        public TsDatabaseException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// Read-only access to Target Scheduler's SQLite database.
    /// Every call opens a short-lived read-only connection and closes it immediately: TS uses a rollback
    /// journal, so a held read lock could delay its writes. Nothing here ever writes.
    /// </summary>
    public sealed class TsDatabase {
        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NINA", "SchedulerPlugin", "schedulerdb.sqlite");

        private readonly string path;

        public TsDatabase(string path = null) {
            this.path = path ?? DefaultPath;
        }

        /// <param name="projectName">
        /// Null when the project is unknown (image-metadata fallback). Then the target name must identify
        /// exactly one target, preferring targets in active projects.
        /// </param>
        public TargetProgress LoadTarget(string profileId, string projectName, string targetName) {
            if (!File.Exists(path)) {
                throw new TsDatabaseException($"Target Scheduler database not found: {path}");
            }

            try {
                using var conn = Open();
                var (targetId, resolvedProject, gradingEnabled) = FindTarget(conn, profileId, projectName, targetName);
                var settings = LoadSettings(conn, profileId);
                var plans = LoadPlans(conn, targetId);
                return new TargetProgress(resolvedProject, targetName, gradingEnabled, settings, plans);
            } catch (TsDatabaseException) {
                throw;
            } catch (Exception ex) {
                throw new TsDatabaseException($"Could not read Target Scheduler database: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Target Scheduler's API settings for a profile (TS 5.9+: profile preferences → API Preferences).
        /// Null when the database, the profile's preference row or the columns don't exist (the API is off by default).
        /// </summary>
        public TsApiSettings LoadApiSettings(string profileId) {
            if (!File.Exists(path)) { return null; }
            try {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT IFNULL(enableAPI, 0), IFNULL(apiPort, 0)
FROM profilepreference
WHERE lower(profileId) = lower(@profileId)
LIMIT 1";
                cmd.Parameters.AddWithValue("@profileId", profileId);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) { return null; }
                return new TsApiSettings(Convert.ToInt64(r.GetValue(0)) != 0, Convert.ToInt32(r.GetValue(1)));
            } catch (SQLiteException ex) when (ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)) {
                return null; // Target Scheduler older than 5.9: no API
            } catch (Exception ex) {
                throw new TsDatabaseException($"Could not read Target Scheduler API settings: {ex.Message}", ex);
            }
        }

        /// <summary>Coordinates and altitude limits of every target, by target GUID.</summary>
        public Dictionary<string, TsCoordinates> LoadCoordinates() {
            var map = new Dictionary<string, TsCoordinates>(StringComparer.OrdinalIgnoreCase);
            try {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT t.guid, t.ra, t.dec, t.epochcode, IFNULL(p.minimumaltitude, 0), IFNULL(p.maximumAltitude, 0)
FROM target t
JOIN project p ON p.Id = t.projectid
WHERE t.guid IS NOT NULL AND t.ra IS NOT NULL AND t.dec IS NOT NULL";
                using var r = cmd.ExecuteReader();
                while (r.Read()) {
                    map[Convert.ToString(r.GetValue(0))] = new TsCoordinates(Convert.ToDouble(r.GetValue(1)), Convert.ToDouble(r.GetValue(2)), Convert.ToInt32(r.GetValue(3)),
                        Convert.ToDouble(r.GetValue(4)), Convert.ToDouble(r.GetValue(5)));
                }
                return map;
            } catch (Exception ex) {
                throw new TsDatabaseException($"Could not read Target Scheduler's target coordinates: {ex.Message}", ex);
            }
        }

        /// <summary>One target's coordinates and its project's altitude limits, found the same way as <see cref="LoadTarget"/>.</summary>
        public TsCoordinates LoadTargetSky(string profileId, string projectName, string targetName) {
            if (!File.Exists(path)) { throw new TsDatabaseException($"Target Scheduler database not found: {path}"); }
            try {
                using var conn = Open();
                var (targetId, _, _) = FindTarget(conn, profileId, projectName, targetName);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT t.ra, t.dec, t.epochcode, IFNULL(p.minimumaltitude, 0), IFNULL(p.maximumAltitude, 0)
FROM target t
JOIN project p ON p.Id = t.projectid
WHERE t.Id = @id";
                cmd.Parameters.AddWithValue("@id", targetId);
                using var r = cmd.ExecuteReader();
                if (!r.Read() || r.IsDBNull(0) || r.IsDBNull(1)) { throw new TsDatabaseException($"Target '{targetName}' has no coordinates"); }
                return new TsCoordinates(Convert.ToDouble(r.GetValue(0)), Convert.ToDouble(r.GetValue(1)), Convert.ToInt32(r.GetValue(2)),
                                         Convert.ToDouble(r.GetValue(3)), Convert.ToDouble(r.GetValue(4)));
            } catch (TsDatabaseException) {
                throw;
            } catch (Exception ex) {
                throw new TsDatabaseException($"Could not read Target Scheduler's target coordinates: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Target GUID → its enabled exposure plans with their counts, for every target of one NINA profile. A copied
        /// profile keeps its targets' GUIDs, so without the profile the same target would be counted twice.
        /// </summary>
        public Dictionary<string, List<ExposurePlanRow>> LoadAllPlans(string profileId) {
            var map = new Dictionary<string, List<ExposurePlanRow>>(StringComparer.OrdinalIgnoreCase);
            try {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT t.guid, ep.Id,
       et.filtername,
       CASE WHEN ep.exposure < 0 THEN et.defaultexposure ELSE ep.exposure END,
       IFNULL(ep.desired, 0), IFNULL(ep.acquired, 0), IFNULL(ep.accepted, 0)
FROM exposureplan ep
JOIN exposuretemplate et ON et.Id = ep.exposureTemplateId
JOIN target t ON t.Id = ep.targetid
JOIN project p ON p.Id = t.projectid
WHERE t.guid IS NOT NULL
  AND lower(p.profileId) = lower(@profileId)
  AND IFNULL(ep.enabled, 1) = 1
ORDER BY ep.Id";
                cmd.Parameters.AddWithValue("@profileId", profileId);
                using var r = cmd.ExecuteReader();
                while (r.Read()) {
                    string guid = Convert.ToString(r.GetValue(0));
                    if (!map.TryGetValue(guid, out var rows)) { map[guid] = rows = new List<ExposurePlanRow>(); }
                    rows.Add(new ExposurePlanRow(
                        Id: Convert.ToInt32(r.GetValue(1)),
                        FilterName: r.GetString(2),
                        ExposureSeconds: r.IsDBNull(3) ? 0 : Convert.ToDouble(r.GetValue(3)),
                        Desired: Convert.ToInt32(r.GetValue(4)),
                        Acquired: Convert.ToInt32(r.GetValue(5)),
                        Accepted: Convert.ToInt32(r.GetValue(6))));
                }
                return map;
            } catch (Exception ex) {
                throw new TsDatabaseException($"Could not read Target Scheduler's exposure plans: {ex.Message}", ex);
            }
        }

        private SQLiteConnection Open() {
            var csb = new SQLiteConnectionStringBuilder {
                DataSource = path,
                ReadOnly = true,
                Pooling = false,      // don't keep the file open between refreshes
                DefaultTimeout = 5,   // seconds; wait briefly if TS is mid-write
                FailIfMissing = true,
            };
            var conn = new SQLiteConnection(csb.ConnectionString);
            conn.Open();
            using (var cmd = conn.CreateCommand()) {
                cmd.CommandText = "PRAGMA query_only = 1; PRAGMA busy_timeout = 3000;";
                cmd.ExecuteNonQuery();
            }
            return conn;
        }

        private static (long targetId, string projectName, bool gradingEnabled) FindTarget(
            SQLiteConnection conn, string profileId, string projectName, string targetName) {
            using var cmd = conn.CreateCommand();
            // Profile ids are GUID strings; compare case-insensitively to be safe.
            cmd.CommandText = @"
SELECT t.Id, p.name, IFNULL(p.enablegrader, 0), IFNULL(p.state, 0)
FROM target t
JOIN project p ON p.Id = t.projectid
WHERE lower(p.profileId) = lower(@profileId)
  AND t.name = @targetName
  AND (@projectName IS NULL OR p.name = @projectName)
ORDER BY (IFNULL(p.state, 0) = 1) DESC, t.active DESC, t.Id";
            cmd.Parameters.AddWithValue("@profileId", profileId);
            cmd.Parameters.AddWithValue("@targetName", targetName);
            cmd.Parameters.AddWithValue("@projectName", (object)projectName ?? DBNull.Value);

            var matches = new List<(long id, string project, bool grading, bool activeProject)>();
            using (var r = cmd.ExecuteReader()) {
                while (r.Read()) {
                    matches.Add((r.GetInt64(0), r.GetString(1), r.GetInt64(2) != 0, r.GetInt64(3) == 1));
                }
            }

            if (matches.Count == 0) {
                string where = projectName == null ? "" : $" in project '{projectName}'";
                throw new TsDatabaseException($"Target '{targetName}'{where} not found for the active NINA profile");
            }

            if (projectName == null && matches.Count > 1) {
                // Fallback mode: the same target name can live in several projects. Only accept the
                // guess when exactly one of them is in an active project.
                int activeCount = matches.FindAll(m => m.activeProject).Count;
                if (activeCount != 1) {
                    throw new TsDatabaseException(
                        $"Target '{targetName}' exists in {matches.Count} projects; waiting for a Target Scheduler message to tell which");
                }
            }

            var m0 = matches[0];
            return (m0.id, m0.project, m0.grading);
        }

        private static CompletionSettings LoadSettings(SQLiteConnection conn, string profileId) {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT exposurethrottle, delayGrading
FROM profilepreference
WHERE lower(profileId) = lower(@profileId)
LIMIT 1";
            cmd.Parameters.AddWithValue("@profileId", profileId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) { return new CompletionSettings(); } // TS uses defaults when no row exists
            var d = new CompletionSettings();
            return new CompletionSettings(
                r.IsDBNull(0) ? d.ExposureThrottlePercent : r.GetDouble(0),
                r.IsDBNull(1) ? d.DelayGradingPercent : r.GetDouble(1));
        }

        private static List<ExposurePlanRow> LoadPlans(SQLiteConnection conn, long targetId) {
            using var cmd = conn.CreateCommand();
            // exposure = -1 means "use the template's default exposure". Disabled plans are ignored by
            // the TS planner (SchedulerPlanLoader removes them), so they are excluded here too.
            cmd.CommandText = @"
SELECT ep.Id,
       et.filtername,
       CASE WHEN ep.exposure < 0 THEN et.defaultexposure ELSE ep.exposure END,
       IFNULL(ep.desired, 0), IFNULL(ep.acquired, 0), IFNULL(ep.accepted, 0)
FROM exposureplan ep
JOIN exposuretemplate et ON et.Id = ep.exposureTemplateId
WHERE ep.targetid = @targetId
  AND IFNULL(ep.enabled, 1) = 1
ORDER BY ep.Id";
            cmd.Parameters.AddWithValue("@targetId", targetId);

            var rows = new List<ExposurePlanRow>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) {
                rows.Add(new ExposurePlanRow(
                    Id: Convert.ToInt32(r.GetValue(0)),
                    FilterName: r.GetString(1),
                    ExposureSeconds: r.IsDBNull(2) ? 0 : Convert.ToDouble(r.GetValue(2)),
                    Desired: Convert.ToInt32(r.GetValue(3)),
                    Acquired: Convert.ToInt32(r.GetValue(4)),
                    Accepted: Convert.ToInt32(r.GetValue(5))));
            }
            return rows;
        }
    }
}
