using Nina.Plugin.TargetStatus.Data;
using System;
using System.Data.SQLite;
using System.IO;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    /// <summary>Runs the real queries against a throwaway DB built with TS's actual table definitions (schema v28).</summary>
    public sealed class TsDatabaseTests : IDisposable {
        private const string Profile = "ca1c068d-86ad-4972-a4b3-6a14477a1d95";
        private readonly string path = Path.Combine(Path.GetTempPath(), $"ts-test-{Guid.NewGuid():N}.sqlite");

        public TsDatabaseTests() {
            using var conn = new SQLiteConnection($"Data Source={path}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE project (Id INTEGER NOT NULL, profileId TEXT NOT NULL, name TEXT NOT NULL, state INTEGER, enablegrader INTEGER, PRIMARY KEY(Id));
CREATE TABLE target (Id INTEGER NOT NULL, name TEXT NOT NULL, active INTEGER NOT NULL, epochcode INTEGER NOT NULL, projectid INTEGER, PRIMARY KEY(Id));
CREATE TABLE exposuretemplate (Id INTEGER NOT NULL, profileId TEXT NOT NULL, name TEXT NOT NULL, filtername TEXT NOT NULL, defaultexposure REAL DEFAULT 60, PRIMARY KEY(Id));
CREATE TABLE exposureplan (Id INTEGER NOT NULL, profileId TEXT NOT NULL, exposure REAL NOT NULL, desired INTEGER, acquired INTEGER, accepted INTEGER, targetid INTEGER, exposureTemplateId INTEGER, enabled INTEGER DEFAULT 1, PRIMARY KEY(Id));
CREATE TABLE profilepreference (Id INTEGER NOT NULL, profileId TEXT NOT NULL, exposurethrottle REAL DEFAULT 125, delayGrading REAL DEFAULT 80, PRIMARY KEY(Id));

INSERT INTO project VALUES (1, @p, 'Andromeda', 1, 1), (2, @p, 'Old', 2, 0), (3, 'other-profile', 'Andromeda', 1, 1);
INSERT INTO target VALUES (10, 'M 31', 1, 2, 1), (20, 'M 31', 1, 2, 2), (30, 'M 31', 1, 2, 3), (40, 'Solo', 1, 2, 2);
INSERT INTO exposuretemplate VALUES (100, @p, 'L', 'L', 60), (101, @p, 'Ha', 'Ha', 300);
INSERT INTO exposureplan VALUES
  (1000, @p, -1, 20, 10, 8, 10, 100, 1),   -- uses template default 60s
  (1001, @p, 180, 10, 4, 4, 10, 101, 1),   -- explicit exposure
  (1002, @p, 60, 10, 0, 0, 10, 101, 0),    -- disabled: excluded
  (2000, @p, 60, 5, 5, 5, 20, 100, 1),
  (4000, @p, 60, 5, 1, 0, 40, 100, 1);
INSERT INTO profilepreference VALUES (1, @p, 150, 0);";
            cmd.Parameters.AddWithValue("@p", Profile);
            cmd.ExecuteNonQuery();
        }

        [Fact]
        public void ApiSettings_PreTs59Schema_IsNull() {
            Assert.Null(new TsDatabase(path).LoadApiSettings(Profile)); // this schema has no enableAPI / apiPort columns
        }

        [Fact]
        public void ApiSettings_ReadsEnableAndPort() {
            using (var conn = new SQLiteConnection($"Data Source={path}")) {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "ALTER TABLE profilepreference ADD COLUMN enableAPI INTEGER DEFAULT 0; ALTER TABLE profilepreference ADD COLUMN apiPort INTEGER DEFAULT 8188; UPDATE profilepreference SET enableAPI = 1;";
                cmd.ExecuteNonQuery();
            }
            SQLiteConnection.ClearAllPools();
            Assert.Equal(new TsApiSettings(true, 8188), new TsDatabase(path).LoadApiSettings(Profile.ToUpperInvariant()));
            Assert.Null(new TsDatabase(path).LoadApiSettings("no-such-profile"));
        }

        [Fact]
        public void LoadsEnabledPlansForProjectAndTarget_WithTemplateDefaultExposure() {
            var tp = new TsDatabase(path).LoadTarget(Profile.ToUpperInvariant(), "Andromeda", "M 31");
            Assert.Equal("Andromeda", tp.ProjectName);
            Assert.True(tp.GradingEnabled);
            Assert.Equal(150, tp.Settings.ExposureThrottlePercent);
            Assert.Equal(0, tp.Settings.DelayGradingPercent);
            Assert.Equal(2, tp.Plans.Count);
            Assert.Equal(("L", 60.0, 20, 10, 8), (tp.Plans[0].FilterName, tp.Plans[0].ExposureSeconds, tp.Plans[0].Desired, tp.Plans[0].Acquired, tp.Plans[0].Accepted));
            Assert.Equal(("Ha", 180.0), (tp.Plans[1].FilterName, tp.Plans[1].ExposureSeconds));
        }

        [Fact]
        public void SameTargetNameInOtherProject_IsSeparate() {
            var tp = new TsDatabase(path).LoadTarget(Profile, "Old", "M 31");
            Assert.False(tp.GradingEnabled);
            Assert.Single(tp.Plans);
            Assert.Equal(2000, tp.Plans[0].Id);
        }

        [Fact]
        public void UnknownProject_PrefersSingleActiveProject() {
            var tp = new TsDatabase(path).LoadTarget(Profile, null, "M 31"); // 'Andromeda' active, 'Old' not
            Assert.Equal("Andromeda", tp.ProjectName);
        }

        [Fact]
        public void UnknownProject_UniqueTargetName_Works() {
            Assert.Equal("Old", new TsDatabase(path).LoadTarget(Profile, null, "Solo").ProjectName);
        }

        [Fact]
        public void MissingTarget_ThrowsFriendlyError() {
            var ex = Assert.Throws<TsDatabaseException>(() => new TsDatabase(path).LoadTarget(Profile, "Andromeda", "Nope"));
            Assert.Contains("Nope", ex.Message);
        }

        [Fact]
        public void MissingDatabase_ThrowsFriendlyError() {
            Assert.Throws<TsDatabaseException>(() => new TsDatabase(path + ".missing").LoadTarget(Profile, "A", "B"));
        }

        [Fact]
        public void ConnectionIsReadOnly() {
            // Sanity check that the builder flags actually produce a read-only handle.
            var csb = new SQLiteConnectionStringBuilder { DataSource = path, ReadOnly = true };
            using var conn = new SQLiteConnection(csb.ConnectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE exposureplan SET acquired = 99";
            Assert.ThrowsAny<SQLiteException>(() => cmd.ExecuteNonQuery());
        }

        public void Dispose() {
            SQLiteConnection.ClearAllPools();
            try { File.Delete(path); } catch { }
        }
    }
}
