using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace UavTrainer.Lessons;

/// <summary>SQLite persistence for lessons and classes. Documents are stored as JSON next to the columns we query by.</summary>
public sealed class LessonStore
{
    readonly string _connectionString;

    public LessonStore(string databasePath)
    {
        if (databasePath != ":memory:")
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        Init();
    }

    SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    void Init()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS lessons (
                id TEXT PRIMARY KEY, name TEXT NOT NULL, json TEXT NOT NULL, updated_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS classes (
                id TEXT PRIMARY KEY, lesson_id TEXT NOT NULL, state TEXT NOT NULL,
                created_utc TEXT NOT NULL, json TEXT NOT NULL);
            """;
        cmd.ExecuteNonQuery();
    }

    // ---- lessons

    public IReadOnlyList<Lesson> ListLessons()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM lessons ORDER BY name COLLATE NOCASE";
        using var r = cmd.ExecuteReader();
        var list = new List<Lesson>();
        while (r.Read()) list.Add(Deserialize<Lesson>(r.GetString(0)));
        return list;
    }

    public Lesson? GetLesson(Guid id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM lessons WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        return cmd.ExecuteScalar() is string json ? Deserialize<Lesson>(json) : null;
    }

    /// <summary>Inserts or replaces the lesson with this id.</summary>
    public void SaveLesson(Lesson lesson)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO lessons (id, name, json, updated_utc) VALUES ($id, $name, $json, $now)
            ON CONFLICT(id) DO UPDATE SET name = $name, json = $json, updated_utc = $now
            """;
        cmd.Parameters.AddWithValue("$id", lesson.Id.ToString());
        cmd.Parameters.AddWithValue("$name", lesson.Name);
        cmd.Parameters.AddWithValue("$json", Serialize(lesson));
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public bool DeleteLesson(Guid id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM lessons WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        return cmd.ExecuteNonQuery() > 0;
    }

    // ---- classes

    public IReadOnlyList<TrainingClass> ListClasses()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM classes ORDER BY created_utc DESC";
        using var r = cmd.ExecuteReader();
        var list = new List<TrainingClass>();
        while (r.Read()) list.Add(Deserialize<TrainingClass>(r.GetString(0)));
        return list;
    }

    public TrainingClass? GetClass(Guid id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM classes WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        return cmd.ExecuteScalar() is string json ? Deserialize<TrainingClass>(json) : null;
    }

    public void SaveClass(TrainingClass cls)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO classes (id, lesson_id, state, created_utc, json) VALUES ($id, $lesson, $state, $created, $json)
            ON CONFLICT(id) DO UPDATE SET state = $state, json = $json
            """;
        cmd.Parameters.AddWithValue("$id", cls.Id.ToString());
        cmd.Parameters.AddWithValue("$lesson", cls.LessonId.ToString());
        cmd.Parameters.AddWithValue("$state", cls.State.ToString());
        cmd.Parameters.AddWithValue("$created", cls.CreatedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$json", Serialize(cls));
        cmd.ExecuteNonQuery();
    }

    static string Serialize<T>(T value) => JsonSerializer.Serialize(value, LessonJson.Options);
    static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, LessonJson.Options)!;
}
