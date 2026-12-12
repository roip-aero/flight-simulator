using UavTrainer.Dis;
using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>
/// Publishes one class's UAVs and scripted entities as DIS entity states, 5 times a second.
/// It keeps publishing while the class is paused (with zero velocity) so receivers don't time the entities out.
/// </summary>
public sealed class ClassDisFeed(ClassRuntime runtime, IDisPublisher publisher) : IAsyncDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    /// <summary>UAVs use their GCS number as entity number; scripted entities start after this.</summary>
    public const ushort CgfEntityBase = 100;

    readonly CancellationTokenSource _cts = new();
    Task? _loop;

    public void Start() => _loop ??= Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(_cts.Token))
            try { Publish(); }
            // A network that is down must not stop the class.
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"DIS publish failed: {ex.Message}"); }
    });

    public void Publish()
    {
        if (runtime.State is not (ClassState.Running or ClassState.Paused)) return;
        var moving = runtime.State == ClassState.Running;
        var live = runtime.Live();

        foreach (var g in live.Gcs)
        {
            var t = g.Telemetry;
            if (Math.Abs(t.LatitudeDeg) < 0.01 && Math.Abs(t.LongitudeDeg) < 0.01) continue; // no position yet
            publisher.Publish(new DisEntityState((ushort)g.GcsNumber, DisEntityKind.Uav, $"GCS{g.GcsNumber}",
                t.LatitudeDeg, t.LongitudeDeg, t.AltitudeMslM, t.HeadingDeg, t.PitchDeg, t.RollDeg,
                moving ? t.VelocityNorthMps : 0, moving ? t.VelocityEastMps : 0, moving ? t.VelocityDownMps : 0));
        }

        for (int i = 0; i < live.Entities.Count; i++)
        {
            var e = live.Entities[i];
            double heading = e.HeadingDeg * Math.PI / 180, speed = moving ? e.SpeedMps : 0;
            publisher.Publish(new DisEntityState((ushort)(CgfEntityBase + i + 1),
                e.Model == CgfModel.Person ? DisEntityKind.Person : DisEntityKind.GroundVehicle, e.Name,
                e.LatitudeDeg, e.LongitudeDeg, e.AltitudeMslM, e.HeadingDeg, 0, 0,
                speed * Math.Cos(heading), speed * Math.Sin(heading), 0));
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) try { await _loop; } catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
