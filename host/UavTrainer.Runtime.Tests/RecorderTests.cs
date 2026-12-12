using UavTrainer.Lessons;
using UavTrainer.Mavlink;
using UavTrainer.Runtime;

namespace UavTrainer.Runtime.Tests;

public class RecorderTests
{
    static readonly GcsTelemetry AtKavq = new() { LatitudeDeg = 32.4113, LongitudeDeg = -111.2183, AltitudeMslM = 619, HeadingDeg = 120, BatteryVolts = 12.6 };

    static (ClassRegistry, RecordingStore) Registry(Env e)
    {
        var rec = new RecordingStore(Path.Combine(e.Dir, "rt.db"));
        return (new ClassRegistry(e.Store, e.Factory, e.Effects, recordings: rec), rec);
    }

    [Fact]
    public async Task Records_events_and_tracks_and_keeps_them_after_the_class_ends()
    {
        using var e = new Env();
        var (registry, store) = Registry(e);
        var cls = e.NewClass(Env.Lesson());
        var rt = await registry.StartAsync(cls.Id);
        foreach (var g in e.Factory.Started) g.Telemetry = AtKavq with { GimbalPitchDeg = -30 };

        await rt.InjectAsync(1, MalfunctionKind.GpsLoss);
        await Task.Delay(1300); // a couple of sample intervals
        await registry.EndAsync(cls.Id);

        var r = store.Read(cls.Id);
        Assert.Equal(["class-started", "malfunction-on", "class-ended"], r.Events.Select(x => x.Kind));
        Assert.Equal(1, r.Events[1].GcsNumber);
        Assert.Equal([1, 2], r.Samples.Select(s => s.GcsNumber).Distinct().Order());
        var s = r.Samples[0];
        Assert.Equal(32.4113, s.LatitudeDeg, 6);
        Assert.Equal(-30, s.GimbalPitchDeg);
        Assert.Equal(12.6, s.BatteryVolts);
        Assert.Null(s.GimbalYawDeg);
        Assert.Equal(DateTimeKind.Utc, s.Utc.Kind);
    }

    [Fact]
    public async Task No_samples_while_paused_or_before_there_is_a_position()
    {
        using var e = new Env();
        var rec = new RecordingStore(Path.Combine(e.Dir, "rt.db"));
        var cls = e.NewClass(Env.Lesson(), gcs: 1);
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock());
        await using var recorder = new ClassRecorder(rt, rec); // loop not started: the test drives it
        await rt.StartAsync();
        var gcs = e.Factory.Started.Single();

        recorder.Sample(); // no position yet
        gcs.Telemetry = AtKavq;
        recorder.Sample();
        await rt.PauseAsync();
        recorder.Sample();
        recorder.Flush();

        var r = rec.Read(cls.Id);
        Assert.Single(r.Samples);
        Assert.Contains(r.Events, x => x.Kind == "class-paused");
    }

    [Fact]
    public async Task Recording_can_be_read_while_live_and_unknown_class_is_null()
    {
        using var e = new Env();
        var (registry, _) = Registry(e);
        await using var __ = registry;
        var cls = e.NewClass(Env.Lesson());
        await registry.StartAsync(cls.Id);
        Assert.Contains(registry.Recording(cls.Id)!.Events, x => x.Kind == "class-started");
        Assert.Null(registry.Recording(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_class_that_fails_to_start_leaves_no_recorder_running()
    {
        using var e = new Env();
        e.Factory.FailOnGcs = 2;
        var (registry, store) = Registry(e);
        var cls = e.NewClass(Env.Lesson());
        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.StartAsync(cls.Id));
        Assert.Empty(store.Read(cls.Id).Samples);
    }
}
