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
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sitl", "params", "seat.parm"))) dir = dir.Parent;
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
    public async Task Real_class_starts_pauses_resumes_and_ends_a_sitl_seat()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(SeatLaunchPlan.ResolveExecutable(SitlRoot))) return;

        using var env = new Env();
        await using var factory = new SitlSeatSessionFactory(new SitlSeatOptions(SitlRoot, n => new IPEndPoint(IPAddress.Loopback, 14550 + n - 1)));
        var cls = env.NewClass(Env.Lesson(), seats: 1);
        await using var rt = new ClassRuntime(cls, factory, new DatalinkMalfunctionEffects(), env.Store);

        await rt.StartAsync();
        var seat = () => rt.Live().Seats.Single();
        await WaitFor(() => Math.Abs(seat().Telemetry.LatitudeDeg - 32.4113) < 0.01, 30, "position near KAVQ");

        // Pause: SITL stops, telemetry stops changing, class time stops
        await rt.PauseAsync();
        var frozen = seat().Telemetry;
        var t0 = rt.Clock.Elapsed;
        await Task.Delay(2000);
        Assert.Same(frozen, seat().Telemetry);
        Assert.Equal(t0, rt.Clock.Elapsed);
        Assert.Equal(ClassState.Paused, rt.State);

        // Resume: telemetry flows again
        await rt.ResumeAsync();
        await WaitFor(() => !ReferenceEquals(frozen, seat().Telemetry), 15, "telemetry after resume");

        // Datalink loss through the real router
        var m = await rt.InjectAsync(1, MalfunctionKind.DatalinkLoss);
        Assert.True(seat().LinkDropped);
        await rt.ClearAsync(m.Id);
        Assert.False(seat().LinkDropped);

        await rt.EndAsync();
        await Task.Delay(500);
        Assert.DoesNotContain(Process.GetProcesses(), p => p.ProcessName.StartsWith("ArduPlane"));
    }
}
