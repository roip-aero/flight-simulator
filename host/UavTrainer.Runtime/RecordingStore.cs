using Microsoft.Data.Sqlite;

namespace UavTrainer.Runtime;

/// <summary>One GCS's state at one moment of a class.</summary>
public sealed record TrackSample(
    double ElapsedSeconds, DateTime Utc, int GcsNumber,
    double LatitudeDeg, double LongitudeDeg, double AltitudeMslM,
    double RollDeg, double PitchDeg, double YawDeg, double HeadingDeg,
    uint Mode, bool Armed, double? BatteryVolts,
    double? GimbalPitchDeg, double? GimbalYawDeg, bool LinkDropped);

/// <summary>One scripted entity at one moment of a class.</summary>
public sealed record CgfSample(
    double ElapsedSeconds, DateTime Utc, Guid EntityId, string Name, UavTrainer.Lessons.CgfModel Model,
    double LatitudeDeg, double LongitudeDeg, double AltitudeMslM, double HeadingDeg, double SpeedMps);

/// <summary>Everything recorded for a class, ready for the debrief.</summary>
public sealed record Recording(Guid ClassId, IReadOnlyList<RuntimeEvent> Events, IReadOnlyList<TrackSample> Samples, IReadOnlyList<CgfSample> Entities);

/// <summary>Append-only SQLite log of class sessions, in the same database as the lessons.</summary>
public sealed class RecordingStore
{
    readonly string _connectionString;

    public RecordingStore(string databasePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();

        using var c = Open();
        Execute(c, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS recording_events (
                class_id TEXT NOT NULL, elapsed REAL NOT NULL, utc TEXT NOT NULL, kind TEXT NOT NULL, gcs INTEGER, detail TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS recording_samples (
                class_id TEXT NOT NULL, elapsed REAL NOT NULL, utc TEXT NOT NULL, gcs INTEGER NOT NULL,
                lat REAL, lon REAL, alt REAL, roll REAL, pitch REAL, yaw REAL, heading REAL,
                mode INTEGER, armed INTEGER, battery REAL, gimbal_pitch REAL, gimbal_yaw REAL, link_dropped INTEGER);
            CREATE TABLE IF NOT EXISTS recording_entities (
                class_id TEXT NOT NULL, elapsed REAL NOT NULL, utc TEXT NOT NULL, entity_id TEXT NOT NULL, name TEXT NOT NULL, model TEXT NOT NULL,
                lat REAL, lon REAL, alt REAL, heading REAL, speed REAL);
            CREATE INDEX IF NOT EXISTS ix_entities ON recording_entities (class_id, elapsed);
            CREATE INDEX IF NOT EXISTS ix_events ON recording_events (class_id, elapsed);
            CREATE INDEX IF NOT EXISTS ix_samples ON recording_samples (class_id, elapsed);
            """);
    }

    public void Append(Guid classId, IReadOnlyCollection<RuntimeEvent> events, IReadOnlyCollection<TrackSample> samples, IReadOnlyCollection<CgfSample> entities)
    {
        if (events.Count == 0 && samples.Count == 0 && entities.Count == 0) return;
        using var c = Open();
        using var tx = c.BeginTransaction();

        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO recording_events VALUES ($c, $e, $u, $k, $g, $d)";
            foreach (var ev in events)
            {
                cmd.Parameters.Clear();
                Bind(cmd, ("$c", classId.ToString()), ("$e", ev.ElapsedSeconds), ("$u", ev.Utc.ToString("O")),
                          ("$k", ev.Kind), ("$g", ev.GcsNumber), ("$d", ev.Detail));
                cmd.ExecuteNonQuery();
            }
        }
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO recording_samples VALUES ($c,$e,$u,$g,$lat,$lon,$alt,$roll,$pitch,$yaw,$hdg,$mode,$armed,$batt,$gp,$gy,$link)";
            foreach (var s in samples)
            {
                cmd.Parameters.Clear();
                Bind(cmd, ("$c", classId.ToString()), ("$e", s.ElapsedSeconds), ("$u", s.Utc.ToString("O")), ("$g", s.GcsNumber),
                          ("$lat", s.LatitudeDeg), ("$lon", s.LongitudeDeg), ("$alt", s.AltitudeMslM),
                          ("$roll", s.RollDeg), ("$pitch", s.PitchDeg), ("$yaw", s.YawDeg), ("$hdg", s.HeadingDeg),
                          ("$mode", (long)s.Mode), ("$armed", s.Armed), ("$batt", s.BatteryVolts),
                          ("$gp", s.GimbalPitchDeg), ("$gy", s.GimbalYawDeg), ("$link", s.LinkDropped));
                cmd.ExecuteNonQuery();
            }
        }
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO recording_entities VALUES ($c,$e,$u,$id,$name,$model,$lat,$lon,$alt,$hdg,$speed)";
            foreach (var s in entities)
            {
                cmd.Parameters.Clear();
                Bind(cmd, ("$c", classId.ToString()), ("$e", s.ElapsedSeconds), ("$u", s.Utc.ToString("O")), ("$id", s.EntityId.ToString()),
                          ("$name", s.Name), ("$model", s.Model.ToString()), ("$lat", s.LatitudeDeg), ("$lon", s.LongitudeDeg),
                          ("$alt", s.AltitudeMslM), ("$hdg", s.HeadingDeg), ("$speed", s.SpeedMps));
                cmd.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    public Recording Read(Guid classId)
    {
        using var c = Open();
        var events = new List<RuntimeEvent>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT elapsed, utc, kind, gcs, detail FROM recording_events WHERE class_id = $c ORDER BY elapsed, rowid";
            cmd.Parameters.AddWithValue("$c", classId.ToString());
            using var r = cmd.ExecuteReader();
            while (r.Read())
                events.Add(new RuntimeEvent(Utc(r.GetString(1)), r.GetDouble(0), r.GetString(2),
                                            r.IsDBNull(3) ? null : r.GetInt32(3), r.GetString(4)));
        }
        var samples = new List<TrackSample>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT * FROM recording_samples WHERE class_id = $c ORDER BY elapsed, gcs";
            cmd.Parameters.AddWithValue("$c", classId.ToString());
            using var r = cmd.ExecuteReader();
            double? Opt(int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
            while (r.Read())
                samples.Add(new TrackSample(r.GetDouble(1), Utc(r.GetString(2)), r.GetInt32(3),
                    r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8), r.GetDouble(9), r.GetDouble(10),
                    (uint)r.GetInt64(11), r.GetBoolean(12), Opt(13), Opt(14), Opt(15), r.GetBoolean(16)));
        }
        var entities = new List<CgfSample>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT * FROM recording_entities WHERE class_id = $c ORDER BY elapsed, rowid";
            cmd.Parameters.AddWithValue("$c", classId.ToString());
            using var r = cmd.ExecuteReader();
            while (r.Read())
                entities.Add(new CgfSample(r.GetDouble(1), Utc(r.GetString(2)), Guid.Parse(r.GetString(3)), r.GetString(4),
                    Enum.Parse<UavTrainer.Lessons.CgfModel>(r.GetString(5)),
                    r.GetDouble(6), r.GetDouble(7), r.GetDouble(8), r.GetDouble(9), r.GetDouble(10)));
        }
        return new Recording(classId, events, samples, entities);
    }

    static DateTime Utc(string s) => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind);

    static void Bind(SqliteCommand cmd, params (string Name, object? Value)[] values)
    {
        foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    static void Execute(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
