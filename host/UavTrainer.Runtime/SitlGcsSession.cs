using System.Net;
using UavTrainer.Lessons;
using UavTrainer.Mavlink;
using UavTrainer.Sitl;

namespace UavTrainer.Runtime;

public sealed record SitlGcsOptions(string SitlRoot, Func<int, IPEndPoint> QgcForGcs, string? Executable = null);

/// <summary>Starts a real SITL per GCS plus its MAVLink router.</summary>
public sealed class SitlGcsSessionFactory : IGcsSessionFactory, IAsyncDisposable
{
    readonly SitlGcsOptions _options;
    readonly GcsLauncher _launcher;

    public SitlGcsSessionFactory(SitlGcsOptions options)
    {
        _options = options;
        _launcher = new GcsLauncher(options.SitlRoot, options.Executable);
    }

    public async Task<IGcsSession> StartAsync(ClassGcs gcs, Lesson lesson, CancellationToken ct = default)
    {
        var h = lesson.Home;
        var config = new GcsConfig(gcs.SitlInstance, gcs.SysId, new Sitl.HomePosition(h.Lat, h.Lon, h.AltMslM, h.HeadingDeg));
        var process = await _launcher.StartAsync(config, wipe: true, ct: ct);
        var router = new GcsRouter(process.Stream, new GcsRouterOptions(_options.QgcForGcs(gcs.Number)));
        router.Start();
        var session = new SitlGcsSession(gcs, config.Instance, process, router, _launcher);

        // Ready means the autopilot is talking: parameters sent before that are lost.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!router.AutopilotSeen)
        {
            if (DateTime.UtcNow > deadline || process.HasExited)
            {
                await session.DisposeAsync();
                throw new InvalidOperationException($"SITL for GCS {gcs.Number} sent no heartbeat.");
            }
            await Task.Delay(100, ct);
        }
        return session;
    }

    public ValueTask DisposeAsync() => _launcher.DisposeAsync();
}

sealed class SitlGcsSession(ClassGcs gcs, int instance, GcsProcess process, GcsRouter router, GcsLauncher launcher) : IGcsSession
{
    // GCS params set this to 1 (sitl/params/gcs.parm). While frozen no GCS heartbeat reaches SITL, so the
    // failsafe is switched off around the freeze or the UAV would RTL the moment it resumes.
    const string GcsFailsafe = "FS_GCS_ENABL";
    static readonly TimeSpan HeartbeatGrace = TimeSpan.FromSeconds(2);

    public ClassGcs Gcs => gcs;
    public GcsTelemetry Telemetry => router.Telemetry;

    public bool LinkDropped { get => router.LinkDropped; set => router.LinkDropped = value; }

    public Task<bool> SetParamAsync(string name, float value, CancellationToken ct = default) =>
        router.SetParamAsync(name, value, ct: ct);

    public async Task FreezeAsync(CancellationToken ct = default)
    {
        await router.SetParamAsync(GcsFailsafe, 0, ct: ct);
        process.Suspend();
    }

    public async Task UnfreezeAsync(CancellationToken ct = default)
    {
        process.Resume();
        await Task.Delay(HeartbeatGrace, ct); // let QGC's queued heartbeats arrive first
        await router.SetParamAsync(GcsFailsafe, 1, ct: ct);
    }

    public async ValueTask DisposeAsync()
    {
        await router.DisposeAsync();
        await launcher.StopAsync(instance);
    }
}
