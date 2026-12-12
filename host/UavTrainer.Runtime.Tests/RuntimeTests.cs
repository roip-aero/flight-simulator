using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using UavTrainer.Lessons;
using UavTrainer.Mavlink;
using UavTrainer.Runtime;

namespace UavTrainer.Runtime.Tests;

sealed class FakeGcs(ClassGcs gcs) : IGcsSession
{
    public ClassGcs Gcs => gcs;
    public GcsTelemetry Telemetry { get; set; } = new();
    public double PayloadHfovDeg { get; set; } = PayloadCamera.WideHfovDeg;
    public PayloadSensor PayloadSensor { get; set; } = PayloadSensor.Daylight;
    public bool LinkDropped { get; set; }
    public bool Frozen { get; private set; }
    public bool Disposed { get; private set; }
    public readonly Dictionary<string, float> Params = new();
    public bool Confirms = true;
    public Task<bool> SetParamAsync(string name, float value, CancellationToken ct = default)
    {
        if (Confirms) lock (Params) Params[name] = value;
        return Task.FromResult(Confirms);
    }
    public Task FreezeAsync(CancellationToken ct = default) { Frozen = true; return Task.CompletedTask; }
    public Task UnfreezeAsync(CancellationToken ct = default) { Frozen = false; return Task.CompletedTask; }
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}

sealed class FakeFactory : IGcsSessionFactory
{
    public List<FakeGcs> Started = new();
    public int FailOnGcs = -1;
    public Task<IGcsSession> StartAsync(ClassGcs gcs, Lesson lesson, CancellationToken ct = default)
    {
        if (gcs.Number == FailOnGcs) throw new InvalidOperationException("SITL did not start.");
        var s = new FakeGcs(gcs);
        lock (Started) Started.Add(s);
        return Task.FromResult<IGcsSession>(s);
    }
}

sealed class RecordingEffects : IMalfunctionEffects
{
    public List<(Guid Id, MalfunctionKind Kind, bool On)> Calls = new();
    public Task ApplyAsync(IGcsSession gcs, ActiveMalfunction changed, bool activated, IReadOnlyList<ActiveMalfunction> active, CancellationToken ct = default)
    {
        Calls.Add((changed.Id, changed.Kind, activated));
        return Task.CompletedTask;
    }
}

sealed class Env : IDisposable
{
    public readonly string Dir = Directory.CreateTempSubdirectory("rt").FullName;
    public readonly LessonStore Store;
    public readonly FakeFactory Factory = new();
    public readonly RecordingEffects Effects = new();
    public TimeSpan Now;
    public Env() => Store = new LessonStore(Path.Combine(Dir, "rt.db"));
    public ClassClock Clock() => new(() => Now);
    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }

    public static Lesson Lesson(params Malfunction[] ms) => new(
        Guid.NewGuid(), "L", new HomePosition("KAVQ", 32.4113, -111.2183, 619, 120),
        new DateTime(2026, 6, 1, 16, 0, 0, DateTimeKind.Utc), new Weather(), [], ms, []);

    public TrainingClass NewClass(Lesson lesson, int gcs = 2)
    {
        Store.SaveLesson(lesson);
        var c = new TrainingClass(Guid.NewGuid(), lesson.Id, lesson,
            Enumerable.Range(1, gcs).Select(n => new ClassGcs(n, n - 1, n)).ToList(), ClassState.Created, DateTime.UtcNow, null, null);
        Store.SaveClass(c);
        return c;
    }
}

public class ClassRuntimeTests
{
    [Fact]
    public async Task Start_launches_every_gcs_marks_running_and_persists()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson());
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await rt.StartAsync();
        Assert.Equal(ClassState.Running, rt.State);
        Assert.Equal(2, e.Factory.Started.Count);
        Assert.Equal(ClassState.Running, e.Store.GetClass(cls.Id)!.State);
        Assert.NotNull(e.Store.GetClass(cls.Id)!.StartedUtc);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rt.StartAsync());
    }

    [Fact]
    public async Task A_gcs_that_fails_to_start_stops_the_others_and_the_class_stays_created()
    {
        using var e = new Env();
        e.Factory.FailOnGcs = 2;
        var cls = e.NewClass(Env.Lesson());
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await Assert.ThrowsAsync<InvalidOperationException>(() => rt.StartAsync());
        Assert.All(e.Factory.Started, s => Assert.True(s.Disposed));
        Assert.Equal(ClassState.Created, rt.State);
    }

    [Fact]
    public async Task Scheduled_malfunction_fires_once_at_its_time_and_not_before()
    {
        using var e = new Env();
        var m = new Malfunction(Guid.NewGuid(), 1, MalfunctionKind.GpsLoss, AtSeconds: 360);
        var cls = e.NewClass(Env.Lesson(m));
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await rt.StartAsync();

        e.Now = TimeSpan.FromSeconds(359);
        await rt.TickAsync();
        Assert.Empty(e.Effects.Calls);

        e.Now = TimeSpan.FromSeconds(361);
        await rt.TickAsync();
        await rt.TickAsync();
        var call = Assert.Single(e.Effects.Calls);
        Assert.Equal((m.Id, MalfunctionKind.GpsLoss, true), call);
        Assert.Contains(rt.Events, ev => ev.Kind == "malfunction-on" && ev.GcsNumber == 1 && ev.Detail.Contains("scheduled"));
    }

    [Fact]
    public async Task Manual_only_malfunctions_never_fire_on_their_own()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson(new Malfunction(Guid.NewGuid(), 1, MalfunctionKind.CameraFailure)));
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await rt.StartAsync();
        e.Now = TimeSpan.FromHours(1);
        await rt.TickAsync();
        Assert.Empty(e.Effects.Calls);
    }

    [Fact]
    public async Task Pausing_stops_class_time_so_the_schedule_waits()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson(new Malfunction(Guid.NewGuid(), 1, MalfunctionKind.GpsLoss, AtSeconds: 100)));
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await rt.StartAsync();

        e.Now = TimeSpan.FromSeconds(60);
        await rt.PauseAsync();
        Assert.All(e.Factory.Started, s => Assert.True(s.Frozen));
        Assert.Equal(ClassState.Paused, e.Store.GetClass(cls.Id)!.State);

        e.Now = TimeSpan.FromSeconds(500); // a long pause
        await rt.TickAsync();
        Assert.Empty(e.Effects.Calls);
        Assert.Equal(60, rt.Clock.Elapsed.TotalSeconds, 3);

        await rt.ResumeAsync();
        Assert.All(e.Factory.Started, s => Assert.False(s.Frozen));
        e.Now = TimeSpan.FromSeconds(530); // 30 s after resume -> class time 90
        await rt.TickAsync();
        Assert.Empty(e.Effects.Calls);
        e.Now = TimeSpan.FromSeconds(541); // class time 101
        await rt.TickAsync();
        Assert.Single(e.Effects.Calls);
    }

    [Fact]
    public async Task Inject_and_clear_apply_and_remove_the_effect()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson());
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await rt.StartAsync();

        var m = await rt.InjectAsync(2, MalfunctionKind.VtolMotorFailure, motorIndex: 3);
        Assert.Single(rt.ActiveMalfunctions);
        Assert.False(m.Scheduled);
        Assert.True(await rt.ClearAsync(m.Id));
        Assert.False(await rt.ClearAsync(m.Id));
        Assert.Empty(rt.ActiveMalfunctions);
        Assert.Equal([true, false], e.Effects.Calls.Select(c => c.On));
    }

    [Fact]
    public async Task Timed_injection_expires()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson());
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await rt.StartAsync();
        await rt.InjectAsync(1, MalfunctionKind.GpsLoss, durationSeconds: 30);
        e.Now = TimeSpan.FromSeconds(31);
        await rt.TickAsync();
        Assert.Empty(rt.ActiveMalfunctions);
        Assert.Contains(rt.Events, ev => ev.Kind == "malfunction-off" && ev.Detail.Contains("expired"));
    }

    [Fact]
    public async Task Inject_is_rejected_when_not_running_or_for_bad_input()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson());
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await Assert.ThrowsAsync<InvalidOperationException>(() => rt.InjectAsync(1, MalfunctionKind.GpsLoss));
        await rt.StartAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => rt.InjectAsync(3, MalfunctionKind.GpsLoss));
        await Assert.ThrowsAsync<ArgumentException>(() => rt.InjectAsync(1, MalfunctionKind.VtolMotorFailure));
        await rt.PauseAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => rt.InjectAsync(1, MalfunctionKind.GpsLoss));
    }

    [Fact]
    public async Task Datalink_loss_drops_the_link_and_clearing_restores_it()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson());
        await using var rt = new ClassRuntime(cls, e.Factory, new DatalinkMalfunctionEffects(), e.Store, e.Clock());
        await rt.StartAsync();
        var gcs1 = e.Factory.Started.Single(s => s.Gcs.Number == 1);
        var gcs2 = e.Factory.Started.Single(s => s.Gcs.Number == 2);

        var m = await rt.InjectAsync(1, MalfunctionKind.DatalinkLoss);
        Assert.True(gcs1.LinkDropped);
        Assert.False(gcs2.LinkDropped);
        await rt.ClearAsync(m.Id);
        Assert.False(gcs1.LinkDropped);
    }

    [Fact]
    public async Task A_failing_effect_is_reported_and_does_not_break_the_runtime()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson());
        await using var rt = new ClassRuntime(cls, e.Factory, new Throwing(), e.Store, e.Clock());
        await rt.StartAsync();
        await rt.InjectAsync(1, MalfunctionKind.GpsLoss);
        Assert.Contains(rt.Events, ev => ev.Kind == "effect-error");
        Assert.Equal(ClassState.Running, rt.State);
    }

    sealed class Throwing : IMalfunctionEffects
    {
        public Task ApplyAsync(IGcsSession s, ActiveMalfunction c, bool a, IReadOnlyList<ActiveMalfunction> all, CancellationToken ct = default) =>
            throw new IOException("param not confirmed");
    }

    [Fact]
    public async Task End_stops_gcs_and_persists_ended()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson());
        var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await rt.StartAsync();
        await rt.EndAsync();
        Assert.All(e.Factory.Started, s => Assert.True(s.Disposed));
        var stored = e.Store.GetClass(cls.Id)!;
        Assert.Equal(ClassState.Ended, stored.State);
        Assert.NotNull(stored.EndedUtc);
        Assert.NotNull(stored.StartedUtc);
    }

    [Fact]
    public async Task Live_view_lists_gcs_and_active_malfunctions()
    {
        using var e = new Env();
        var cls = e.NewClass(Env.Lesson());
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await rt.StartAsync();
        await rt.InjectAsync(2, MalfunctionKind.LowBattery);
        e.Now = TimeSpan.FromSeconds(12);
        var live = rt.Live();
        Assert.Equal(ClassState.Running, live.State);
        Assert.Equal(12, live.ElapsedSeconds, 3);
        Assert.Equal([1, 2], live.Gcs.Select(s => s.GcsNumber));
        Assert.Equal(MalfunctionKind.LowBattery, Assert.Single(live.ActiveMalfunctions).Kind);
    }
}

public class SitlEffectTests
{
    static async Task<(Env, ClassRuntime)> Running(Weather? weather = null, params Malfunction[] ms)
    {
        var e = new Env();
        var lesson = Env.Lesson(ms);
        if (weather is not null) lesson = lesson with { Weather = weather };
        var rt = new ClassRuntime(e.NewClass(lesson), e.Factory,
            new CompositeMalfunctionEffects(new DatalinkMalfunctionEffects(), new SitlMalfunctionEffects(),
                new CameraMalfunctionEffects(new FakeCigiLink())),
            e.Store, e.Clock(), new SitlWindEffects());
        await rt.StartAsync();
        return (e, rt);
    }

    static FakeGcs Gcs(Env e, int n) => e.Factory.Started.Single(s => s.Gcs.Number == n);

    [Fact]
    public async Task Lesson_wind_is_applied_to_every_gcs_at_start()
    {
        var (e, rt) = await Running(new Weather(WindSpeedMps: 8, WindDirFromDeg: 270, WindTurbulence: 2));
        using var _ = e; await using var __ = rt;
        foreach (var n in new[] { 1, 2 })
        {
            Assert.Equal(8, Gcs(e, n).Params["SIM_WIND_SPD"]);
            Assert.Equal(270, Gcs(e, n).Params["SIM_WIND_DIR"]);
            Assert.Equal(2, Gcs(e, n).Params["SIM_WIND_TURB"]);
        }
    }

    [Fact]
    public async Task Gps_loss_touches_only_its_gcs_and_clearing_restores_it()
    {
        var (e, rt) = await Running();
        using var _ = e; await using var __ = rt;
        var m = await rt.InjectAsync(1, MalfunctionKind.GpsLoss);
        Assert.Equal(0, Gcs(e, 1).Params["SIM_GPS1_ENABLE"]);
        Assert.False(Gcs(e, 2).Params.ContainsKey("SIM_GPS1_ENABLE"));
        await rt.ClearAsync(m.Id);
        Assert.Equal(1, Gcs(e, 1).Params["SIM_GPS1_ENABLE"]);
    }

    [Fact]
    public async Task Engine_failures_combine_into_one_mask()
    {
        var (e, rt) = await Running();
        using var _ = e; await using var __ = rt;
        var pusher = await rt.InjectAsync(1, MalfunctionKind.PusherFailure);
        Assert.Equal(0b0000_0100, Gcs(e, 1).Params["SIM_ENGINE_FAIL"]);
        var m1 = await rt.InjectAsync(1, MalfunctionKind.VtolMotorFailure, motorIndex: 1);
        var m4 = await rt.InjectAsync(1, MalfunctionKind.VtolMotorFailure, motorIndex: 4);
        Assert.Equal(0b1001_0100, Gcs(e, 1).Params["SIM_ENGINE_FAIL"]);
        Assert.Equal(0, Gcs(e, 1).Params["SIM_ENGINE_MUL"]);
        await rt.ClearAsync(m1.Id);
        Assert.Equal(0b1000_0100, Gcs(e, 1).Params["SIM_ENGINE_FAIL"]);
        await rt.ClearAsync(pusher.Id);
        await rt.ClearAsync(m4.Id);
        Assert.Equal(0, Gcs(e, 1).Params["SIM_ENGINE_FAIL"]);
    }

    [Fact]
    public async Task Low_battery_sags_the_voltage_and_clearing_restores_it()
    {
        var (e, rt) = await Running();
        using var _ = e; await using var __ = rt;
        var m = await rt.InjectAsync(2, MalfunctionKind.LowBattery);
        Assert.Equal(SitlMalfunctionEffects.LowBatteryVolts, Gcs(e, 2).Params["SIM_BATT_VOLTAGE"]);
        await rt.ClearAsync(m.Id);
        Assert.Equal(SitlMalfunctionEffects.HealthyBatteryVolts, Gcs(e, 2).Params["SIM_BATT_VOLTAGE"]);
    }

    [Fact]
    public async Task An_unconfirmed_parameter_and_an_unsupported_camera_failure_are_reported()
    {
        var (e, rt) = await Running();
        using var _ = e; await using var __ = rt;
        Gcs(e, 1).Confirms = false;
        await rt.InjectAsync(1, MalfunctionKind.GpsLoss);
        Assert.Contains(rt.Events, ev => ev.Kind == "effect-error" && ev.Detail.Contains("SIM_GPS1_ENABLE"));
        await rt.InjectAsync(2, MalfunctionKind.CameraFailure);
        Assert.Contains(rt.Events, ev => ev.Kind == "effect-error" && ev.GcsNumber == 2 && ev.Detail.Contains("CIGI"));
    }
}

public sealed class ApiTests : IAsyncLifetime
{
    readonly Env _env = new();
    WebApplication _app = null!;
    HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateBuilder();
        b.WebHost.UseTestServer();
        b.Configuration["Data:Path"] = Path.Combine(_env.Dir, "api.db");
        b.Services.AddLessons(b.Configuration);
        b.Services.AddSingleton<IGcsSessionFactory>(_env.Factory);
        b.Services.AddSingleton<IMalfunctionEffects>(new DatalinkMalfunctionEffects());
        b.Services.AddSingleton<IWeatherEffects, SitlWindEffects>();
        b.Services.AddSingleton(new RecordingStore(Path.Combine(_env.Dir, "api.db")));
        b.Services.AddSingleton<ClassRegistry>();
        b.Services.AddSignalR();
        _app = b.Build();
        _app.MapLessonApi();
        _app.MapRuntimeApi();
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    public async Task DisposeAsync() { _http.Dispose(); await _app.DisposeAsync(); _env.Dispose(); }

    static readonly System.Text.Json.JsonSerializerOptions J = LessonJson.Options;

    async Task<TrainingClass> NewClass()
    {
        var lesson = (await (await _http.PostAsJsonAsync("/api/lessons", Env.Lesson(), J)).Content.ReadFromJsonAsync<Lesson>(J))!;
        var res = await _http.PostAsJsonAsync("/api/classes", new CreateClassRequest(lesson.Id, 2), J);
        return (await res.Content.ReadFromJsonAsync<TrainingClass>(J))!;
    }

    [Fact]
    public async Task Full_class_flow_over_http()
    {
        var cls = await NewClass();
        var url = $"/api/classes/{cls.Id}";

        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"{url}/live")).StatusCode);

        var start = await _http.PostAsync($"{url}/start", null);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        Assert.Equal(ClassState.Running, (await start.Content.ReadFromJsonAsync<ClassLive>(J))!.State);
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsync($"{url}/start", null)).StatusCode);

        var inject = await _http.PostAsJsonAsync($"{url}/malfunctions", new InjectRequest(1, MalfunctionKind.DatalinkLoss), J);
        Assert.Equal(HttpStatusCode.Created, inject.StatusCode);
        var active = (await inject.Content.ReadFromJsonAsync<ActiveMalfunction>(J))!;
        Assert.True(_env.Factory.Started.Single(s => s.Gcs.Number == 1).LinkDropped);

        var live = (await _http.GetFromJsonAsync<ClassLive>($"{url}/live", J))!;
        Assert.Single(live.ActiveMalfunctions);

        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync($"{url}/malfunctions", new InjectRequest(9, MalfunctionKind.GpsLoss), J)).StatusCode);

        var weather = await _http.PutAsJsonAsync($"{url}/weather", new Weather(WindSpeedMps: 6, WindDirFromDeg: 90, VisibilityM: 800), J);
        Assert.Equal(HttpStatusCode.OK, weather.StatusCode);
        Assert.Equal(800, (await weather.Content.ReadFromJsonAsync<ClassLive>(J))!.Weather.VisibilityM);
        Assert.All(_env.Factory.Started, s => Assert.Equal(6, s.Params["SIM_WIND_SPD"]));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync($"{url}/weather", new Weather(WindSpeedMps: 99), J)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsync($"{url}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _http.DeleteAsync($"{url}/malfunctions/{active.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsync($"{url}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsync($"{url}/resume", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"{url}/malfunctions/{active.Id}")).StatusCode);
        Assert.False(_env.Factory.Started.Single(s => s.Gcs.Number == 1).LinkDropped);

        var events = await _http.GetStringAsync($"{url}/events");
        Assert.Contains("class-started", events);
        Assert.Contains("malfunction-on", events);

        var end = await _http.PostAsync($"{url}/end", null);
        Assert.Equal(ClassState.Ended, (await end.Content.ReadFromJsonAsync<TrainingClass>(J))!.State);
        Assert.All(_env.Factory.Started, s => Assert.True(s.Disposed));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"{url}/live")).StatusCode);

        var recording = (await _http.GetFromJsonAsync<Recording>($"{url}/recording", J))!;
        Assert.Contains(recording.Events, x => x.Kind == "class-ended");
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/classes/{Guid.NewGuid()}/recording")).StatusCode);
    }

    [Fact]
    public async Task Ending_a_class_that_never_started_just_marks_it_ended_and_unknown_is_404()
    {
        var cls = await NewClass();
        var end = await _http.PostAsync($"/api/classes/{cls.Id}/end", null);
        Assert.Equal(ClassState.Ended, (await end.Content.ReadFromJsonAsync<TrainingClass>(J))!.State);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/classes/{Guid.NewGuid()}/end", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/classes/{Guid.NewGuid()}/start", null)).StatusCode);
    }
}
