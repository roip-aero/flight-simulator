using System.Collections.Concurrent;
using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>
/// Records one class: every runtime event, and each GCS's and scripted entity's state at a fixed rate while the class is running.
/// Writes about once a second, so a host crash loses at most that much.
/// </summary>
public sealed class ClassRecorder : IAsyncDisposable
{
    public static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(500);

    readonly ClassRuntime _runtime;
    readonly RecordingStore _store;
    readonly ConcurrentQueue<RuntimeEvent> _events = new();
    readonly List<TrackSample> _samples = new();
    readonly List<CgfSample> _entities = new();
    readonly object _gate = new();
    readonly CancellationTokenSource _cts = new();
    Task? _loop;

    /// <summary>Attach before the class starts, so its first events are captured.</summary>
    public ClassRecorder(ClassRuntime runtime, RecordingStore store)
    {
        _runtime = runtime;
        _store = store;
        runtime.Event += _events.Enqueue;
    }

    public void Start() => _loop ??= Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(SampleInterval);
        int ticks = 0;
        while (await timer.WaitForNextTickAsync(_cts.Token))
        {
            Sample();
            if (++ticks % 2 == 0) TryFlush();
        }
    });

    /// <summary>Takes one sample of every GCS and scripted entity. Does nothing unless the class is running.</summary>
    public void Sample()
    {
        if (_runtime.State != ClassState.Running) return;
        var live = _runtime.Live();
        var now = DateTime.UtcNow;
        lock (_gate)
        {
            foreach (var e in live.Entities)
                _entities.Add(new CgfSample(live.ElapsedSeconds, now, e.Id, e.Name, e.Model,
                    e.LatitudeDeg, e.LongitudeDeg, e.AltitudeMslM, e.HeadingDeg, e.SpeedMps));
            foreach (var g in live.Gcs)
            {
                var t = g.Telemetry;
                // No position yet (SITL's estimator is still starting): a point at 0,0 would wreck the track.
                if (Math.Abs(t.LatitudeDeg) < 0.01 && Math.Abs(t.LongitudeDeg) < 0.01) continue;
                _samples.Add(new TrackSample(live.ElapsedSeconds, now, g.GcsNumber,
                    t.LatitudeDeg, t.LongitudeDeg, t.AltitudeMslM, t.RollDeg, t.PitchDeg, t.YawDeg, t.HeadingDeg,
                    t.CustomMode, t.Armed, t.BatteryVolts, t.GimbalPitchDeg, t.GimbalYawDeg, g.LinkDropped));
            }
        }
    }

    public void Flush()
    {
        lock (_gate)
        {
            var events = new List<RuntimeEvent>();
            while (_events.TryDequeue(out var e)) events.Add(e);
            try
            {
                _store.Append(_runtime.ClassId, events, _samples, _entities);
                _samples.Clear();
                _entities.Clear();
            }
            catch
            {
                foreach (var e in events) _events.Enqueue(e); // keep for the next attempt
                throw;
            }
        }
    }

    // A full disk or a locked file must not stop the class.
    void TryFlush()
    {
        try { Flush(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError($"Recording class {_runtime.ClassId} failed: {ex.Message}"); }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) try { await _loop; } catch (OperationCanceledException) { }
        _runtime.Event -= _events.Enqueue;
        TryFlush();
        _cts.Dispose();
    }
}
