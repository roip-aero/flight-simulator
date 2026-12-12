using System.Diagnostics;
using System.Net;
using UavTrainer.Lessons;
using UavTrainer.Runtime;
using UavTrainer.Sitl;

namespace UavTrainer.Runtime.Tests;

public class LiveSitlTests
{
    static string SitlRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sitl", "params", "gcs.parm"))) dir = dir.Parent;
            return Path.Combine(dir!.FullName, "sitl");
        }
    }

    static async Task WaitFor(Func<bool> condition, int seconds, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Timed out waiting for {what}.");
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Real_class_starts_pauses_resumes_and_ends_a_sitl_gcs()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(GcsLaunchPlan.ResolveExecutable(SitlRoot))) return;

        using var env = new Env();
        await using var factory = new SitlGcsSessionFactory(new SitlGcsOptions(SitlRoot, n => new IPEndPoint(IPAddress.Loopback, 14550 + n - 1)));
        var lesson = Env.Lesson() with { Weather = new Weather(WindSpeedMps: 8, WindDirFromDeg: 270) };
        var cls = env.NewClass(lesson, gcs: 1);
        await using var rt = new ClassRuntime(cls, factory,
            new CompositeMalfunctionEffects(new DatalinkMalfunctionEffects(), new SitlMalfunctionEffects()),
            env.Store, weatherEffects: new SitlWindEffects());

        await rt.StartAsync();
        var gcs = () => rt.Live().Gcs.Single();
        await WaitFor(() => Math.Abs(gcs().Telemetry.LatitudeDeg - 32.4113) < 0.01, 30, "position near KAVQ");

        // Pause: SITL stops, telemetry stops changing, class time stops
        await rt.PauseAsync();
        var frozen = gcs().Telemetry;
        var t0 = rt.Clock.Elapsed;
        await Task.Delay(2000);
        Assert.Same(frozen, gcs().Telemetry);
        Assert.Equal(t0, rt.Clock.Elapsed);
        Assert.Equal(ClassState.Paused, rt.State);

        // Resume: telemetry flows again
        await rt.ResumeAsync();
        await WaitFor(() => !ReferenceEquals(frozen, gcs().Telemetry), 15, "telemetry after resume");

        // Datalink loss through the real router
        var m = await rt.InjectAsync(1, MalfunctionKind.DatalinkLoss);
        Assert.True(gcs().LinkDropped);
        await rt.ClearAsync(m.Id);
        Assert.False(gcs().LinkDropped);

        // SITL parameter malfunctions, confirmed by the real SITL
        await WaitFor(() => gcs().Telemetry.BatteryVolts > 12, 15, "healthy battery reading");
        var battery = await rt.InjectAsync(1, MalfunctionKind.LowBattery);
        await WaitFor(() => gcs().Telemetry.BatteryVolts < 11, 15, "battery sag in telemetry");
        await rt.ClearAsync(battery.Id);
        await WaitFor(() => gcs().Telemetry.BatteryVolts > 12, 15, "battery recovery");
        foreach (var (kind, motor) in new (MalfunctionKind, int?)[] { (MalfunctionKind.GpsLoss, null), (MalfunctionKind.PusherFailure, null), (MalfunctionKind.VtolMotorFailure, 2) })
            await rt.ClearAsync((await rt.InjectAsync(1, kind, motor)).Id);
        await rt.SetWeatherAsync(new Weather(WindSpeedMps: 12, WindDirFromDeg: 180, WindTurbulence: 1));
        Assert.DoesNotContain(rt.Events, ev => ev.Kind == "effect-error");

        // The recorder, fed by real telemetry
        var recordings = new RecordingStore(Path.Combine(env.Dir, "rt.db"));
        await using (var recorder = new ClassRecorder(rt, recordings))
        {
            recorder.Start();
            await Task.Delay(2500);
        }
        var track = recordings.Read(cls.Id).Samples;
        Assert.True(track.Count >= 3, $"only {track.Count} samples");
        Assert.All(track, p => Assert.Equal(32.4113, p.LatitudeDeg, 2));

        await rt.EndAsync();
        await Task.Delay(500);
        Assert.DoesNotContain(Process.GetProcesses(), p => p.ProcessName.StartsWith("ArduPlane"));
    }
}
