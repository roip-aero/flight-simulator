using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UavTrainer.Lessons;

namespace UavTrainer.Lessons.Tests;

static class Samples
{
    public static Lesson FindTheTruck() => new(
        Guid.NewGuid(), "Find the truck",
        new HomePosition("KAVQ runway 12", 32.4113, -111.2183, 619, 120),
        new DateTime(2026, 6, 1, 16, 0, 0, DateTimeKind.Utc),
        new Weather(WindSpeedMps: 8, WindDirFromDeg: 270, WindTurbulence: 1, CloudCoverPct: 30),
        [new CgfEntity(Guid.NewGuid(), "Truck", CgfModel.Truck,
            [new GeoPoint(32.45, -111.20), new GeoPoint(32.47, -111.18)], 12, new CgfTrigger(CgfTriggerKind.AtTime, 60))],
        [new Malfunction(Guid.NewGuid(), 1, MalfunctionKind.GpsLoss, AtSeconds: 360),
         new Malfunction(Guid.NewGuid(), 2, MalfunctionKind.VtolMotorFailure, MotorIndex: 3)],
        [new Waypoint(32.5, -111.2, 400)]);
}

public class StoreTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("lessons").FullName;
    LessonStore NewStore() => new(Path.Combine(_dir, "t.db"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Lesson_round_trips_with_every_field()
    {
        var s = NewStore();
        var l = Samples.FindTheTruck();
        s.SaveLesson(l);
        var back = s.GetLesson(l.Id)!;
        Assert.Equal(l.Name, back.Name);
        Assert.Equal(l.Home, back.Home);
        Assert.Equal(l.Weather, back.Weather);
        Assert.Equal(l.SimTimeUtc, back.SimTimeUtc);
        Assert.Equal(l.CgfEntities[0].Path, back.CgfEntities[0].Path);
        Assert.Equal(l.Malfunctions.Select(m => (m.Kind, m.Seat, m.AtSeconds, m.MotorIndex)),
                     back.Malfunctions.Select(m => (m.Kind, m.Seat, m.AtSeconds, m.MotorIndex)));
        Assert.Equal(l.Waypoints, back.Waypoints);
    }

    [Fact]
    public void Save_replaces_and_delete_removes_and_list_is_by_name()
    {
        var s = NewStore();
        var b = Samples.FindTheTruck() with { Name = "b lesson" };
        var a = Samples.FindTheTruck() with { Name = "A lesson" };
        s.SaveLesson(b); s.SaveLesson(a);
        s.SaveLesson(b with { Name = "c lesson" });
        Assert.Equal(["A lesson", "c lesson"], s.ListLessons().Select(x => x.Name));
        Assert.True(s.DeleteLesson(a.Id));
        Assert.False(s.DeleteLesson(a.Id));
        Assert.Single(s.ListLessons());
    }

    [Fact]
    public void Data_survives_reopening_the_database()
    {
        var l = Samples.FindTheTruck();
        NewStore().SaveLesson(l);
        Assert.NotNull(NewStore().GetLesson(l.Id));
    }

    [Fact]
    public void Class_keeps_a_snapshot_of_the_lesson()
    {
        var s = NewStore();
        var l = Samples.FindTheTruck();
        s.SaveLesson(l);
        var cls = new TrainingClass(Guid.NewGuid(), l.Id, l, [new ClassSeat(1, 0, 1)], ClassState.Created, DateTime.UtcNow, null, null);
        s.SaveClass(cls);
        s.SaveLesson(l with { Name = "edited later" });
        Assert.Equal("Find the truck", s.GetClass(cls.Id)!.Lesson.Name);
    }
}

public class ValidatorTests
{
    [Fact] public void Sample_lesson_is_valid() => Assert.Empty(LessonValidator.Validate(Samples.FindTheTruck()));

    [Fact]
    public void Reports_each_problem()
    {
        var l = Samples.FindTheTruck() with
        {
            Name = " ",
            Weather = new Weather(WindSpeedMps: 99, CloudCoverPct: 120),
            Malfunctions = [new Malfunction(Guid.NewGuid(), 4, MalfunctionKind.VtolMotorFailure, MotorIndex: 9),
                            new Malfunction(Guid.NewGuid(), 1, MalfunctionKind.GpsLoss, MotorIndex: 2)],
        };
        var errors = LessonValidator.Validate(l);
        Assert.Contains(errors, e => e.Contains("Name"));
        Assert.Contains(errors, e => e.Contains("Wind speed"));
        Assert.Contains(errors, e => e.Contains("Cloud cover"));
        Assert.Contains(errors, e => e.Contains("seat must be"));
        Assert.Contains(errors, e => e.Contains("motor index 1..4"));
        Assert.Contains(errors, e => e.Contains("only applies"));
    }
}

public sealed class ApiTests : IAsyncLifetime
{
    readonly string _dir = Directory.CreateTempSubdirectory("api").FullName;
    WebApplication _app = null!;
    HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateBuilder();
        b.WebHost.UseTestServer();
        b.Configuration["Data:Path"] = Path.Combine(_dir, "api.db");
        b.Services.AddLessons(b.Configuration);
        _app = b.Build();
        _app.MapLessonApi();
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    public async Task DisposeAsync() { _http.Dispose(); await _app.DisposeAsync(); try { Directory.Delete(_dir, true); } catch { } }

    static readonly JsonSerializerOptions J = LessonJson.Options;

    [Fact]
    public async Task Crud_round_trip_uses_string_enums_and_server_assigned_ids()
    {
        var res = await _http.PostAsJsonAsync("/api/lessons", Samples.FindTheTruck(), J);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var created = (await res.Content.ReadFromJsonAsync<Lesson>(J))!;

        var raw = await _http.GetStringAsync($"/api/lessons/{created.Id}");
        Assert.Contains("\"GpsLoss\"", raw);
        Assert.Contains("\"Truck\"", raw);

        var put = await _http.PutAsJsonAsync($"/api/lessons/{created.Id}", created with { Name = "Renamed" }, J);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("Renamed", (await _http.GetFromJsonAsync<Lesson>($"/api/lessons/{created.Id}", J))!.Name);

        Assert.Single((await _http.GetFromJsonAsync<List<Lesson>>("/api/lessons", J))!);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/lessons/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/lessons/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task Invalid_lesson_is_rejected_with_errors_and_not_stored()
    {
        var bad = Samples.FindTheTruck() with { Weather = new Weather(WindSpeedMps: 500) };
        var res = await _http.PostAsJsonAsync("/api/lessons", bad, J);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("Wind speed", await res.Content.ReadAsStringAsync());
        Assert.Empty((await _http.GetFromJsonAsync<List<Lesson>>("/api/lessons", J))!);
    }

    [Fact]
    public async Task Export_then_import_creates_a_copy_with_a_new_id()
    {
        var created = (await (await _http.PostAsJsonAsync("/api/lessons", Samples.FindTheTruck(), J)).Content.ReadFromJsonAsync<Lesson>(J))!;
        var export = await _http.GetAsync($"/api/lessons/{created.Id}/export");
        Assert.Equal("Find-the-truck.lesson.json", export.Content.Headers.ContentDisposition!.FileName);
        var json = await export.Content.ReadAsStringAsync();
        Assert.Contains("\"schemaVersion\":1", json);

        var import = await _http.PostAsync("/api/lessons/import", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        var copy = (await import.Content.ReadFromJsonAsync<Lesson>(J))!;
        Assert.NotEqual(created.Id, copy.Id);
        Assert.Equal(created.Name, copy.Name);
        Assert.Equal(2, (await _http.GetFromJsonAsync<List<Lesson>>("/api/lessons", J))!.Count);
    }

    [Fact]
    public async Task Import_rejects_unknown_schema_version()
    {
        var json = JsonSerializer.Serialize(new LessonExport(99, Samples.FindTheTruck()), J);
        var res = await _http.PostAsync("/api/lessons/import", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("schema version", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Class_lifecycle_creates_seats_snapshots_the_lesson_and_ends()
    {
        var lesson = (await (await _http.PostAsJsonAsync("/api/lessons", Samples.FindTheTruck(), J)).Content.ReadFromJsonAsync<Lesson>(J))!;

        var bad = await _http.PostAsJsonAsync("/api/classes", new CreateClassRequest(lesson.Id, 4), J);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var unknown = await _http.PostAsJsonAsync("/api/classes", new CreateClassRequest(Guid.NewGuid(), 2), J);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        var res = await _http.PostAsJsonAsync("/api/classes", new CreateClassRequest(lesson.Id, 2), J);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var cls = (await res.Content.ReadFromJsonAsync<TrainingClass>(J))!;
        Assert.Equal([0, 1], cls.Seats.Select(s => s.SitlInstance));
        Assert.Equal([1, 2], cls.Seats.Select(s => s.SysId));
        Assert.Equal(ClassState.Created, cls.State);

        var ended = (await (await _http.PostAsync($"/api/classes/{cls.Id}/end", null)).Content.ReadFromJsonAsync<TrainingClass>(J))!;
        Assert.Equal(ClassState.Ended, ended.State);
        Assert.NotNull(ended.EndedUtc);
        Assert.Single((await _http.GetFromJsonAsync<List<TrainingClass>>("/api/classes", J))!);
    }
}
