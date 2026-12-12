using UavTrainer.Cigi;
using UavTrainer.Lessons;
using UavTrainer.Mavlink;

namespace UavTrainer.Runtime;

/// <summary>
/// Drives each GCS's IG over CIGI 20 times a second: every UAV and scripted entity, the payload view on that GCS's
/// UAV, time of day and weather. See docs/cigi.md for what the IG can expect.
/// </summary>
public sealed class ClassCigiFeed(ClassRuntime runtime, ICigiLink link) : IAsyncDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

    /// <summary>UAVs use their GCS number as entity id; scripted entities start after this, as in DIS.</summary>
    public const ushort CgfEntityBase = ClassDisFeed.CgfEntityBase;

    public const ushort UavType = 1, TruckType = 10, CarType = 11, PersonType = 12;

    const int Cumulus = 7;
    const double PayloadAspect = 16.0 / 9;
    const double CloudThicknessM = 500;

    readonly CancellationTokenSource _cts = new();
    Task? _loop;
    uint _frame;

    public void Start() => _loop ??= Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(_cts.Token))
            try { Send(); }
            // An IG that is switched off must not stop the class.
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"CIGI send failed: {ex.Message}"); }
    });

    /// <summary>One message to every GCS that has an IG.</summary>
    /// <param name="removing">True on the last message of a class: tells the IG to drop its entities.</param>
    public void Send(bool removing = false)
    {
        if (!removing && runtime.State is not (ClassState.Running or ClassState.Paused)) return;
        var live = runtime.Live();
        var state = removing ? CigiEntityState.Remove : CigiEntityState.Active;
        _frame++;

        foreach (var gcs in live.Gcs)
        {
            if (!link.Has(gcs.GcsNumber)) continue;
            var message = new CigiMessage(_frame);

            foreach (var g in live.Gcs)
            {
                var t = g.Telemetry;
                if (!HasPosition(t.LatitudeDeg, t.LongitudeDeg)) continue;
                message.Entity((ushort)g.GcsNumber, UavType, state, t.LatitudeDeg, t.LongitudeDeg, t.AltitudeMslM,
                               t.HeadingDeg, t.PitchDeg, t.RollDeg);
            }

            for (int i = 0; i < live.Entities.Count; i++)
            {
                var e = live.Entities[i];
                var type = e.Model switch { CgfModel.Person => PersonType, CgfModel.Car => CarType, _ => TruckType };
                message.Entity((ushort)(CgfEntityBase + i + 1), type, state, e.LatitudeDeg, e.LongitudeDeg, e.AltitudeMslM,
                               e.HeadingDeg, 0, 0);
            }

            var own = gcs.Telemetry;
            if (HasPosition(own.LatitudeDeg, own.LongitudeDeg))
            {
                var (roll, pitch, yaw) = GimbalAngles.ToBody(own.RollDeg, own.PitchDeg,
                    own.GimbalRollDeg ?? 0, own.GimbalPitchDeg ?? 0, own.GimbalYawDeg ?? 0);
                message.View(0, (ushort)gcs.GcsNumber, roll, pitch, yaw);
            }

            message.ViewFov(0, gcs.PayloadHfovDeg, PayloadAspect);

            var w = live.Weather;
            message.Celestial(DateTime.SpecifyKind(runtime.Lesson.SimTimeUtc, DateTimeKind.Utc).AddSeconds(live.ElapsedSeconds));
            message.Atmosphere(w.VisibilityM, w.WindSpeedMps, w.WindDirFromDeg);
            message.Layer(CigiLayer.CloudLayer1, w.CloudCoverPct > 0, Cumulus, w.CloudCoverPct, w.CloudBaseM, CloudThicknessM, w.VisibilityM);
            message.Layer(CigiLayer.Rain, w.Precipitation == Precipitation.Rain, 0, 100, 0, w.CloudBaseM, w.VisibilityM);
            message.PayloadState(
                live.ActiveMalfunctions.Any(m => m.Kind == MalfunctionKind.CameraFailure && m.GcsNumber == gcs.GcsNumber),
                live.State == ClassState.Paused,
                gcs.PayloadSensor switch
                {
                    PayloadSensor.IrWhiteHot => CigiSensor.IrWhiteHot,
                    PayloadSensor.IrBlackHot => CigiSensor.IrBlackHot,
                    _ => CigiSensor.Daylight,
                });

            link.Send(gcs.GcsNumber, message.ToArray());
        }
    }

    // SITL reports 0, 0 until its estimator has a position.
    static bool HasPosition(double lat, double lon) => Math.Abs(lat) > 0.01 || Math.Abs(lon) > 0.01;

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) try { await _loop; } catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
