using System.Collections.Concurrent;
using UavTrainer.Cigi;
using UavTrainer.Dis;
using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>The live classes of this host.</summary>
public sealed class ClassRegistry(LessonStore store, IGcsSessionFactory gcs, IMalfunctionEffects effects, IWeatherEffects? weather = null, RecordingStore? recordings = null, IDisPublisher? dis = null, ITerrainHeight? terrain = null, ICigiLink? cigi = null) : IAsyncDisposable
{
    readonly ConcurrentDictionary<Guid, ClassRuntime> _live = new();

    readonly ConcurrentDictionary<Guid, ClassRecorder> _recorders = new();

    readonly ConcurrentDictionary<Guid, ClassDisFeed> _feeds = new();

    readonly ConcurrentDictionary<Guid, ClassCigiFeed> _igFeeds = new();

    /// <summary>The classes running or paused right now.</summary>
    public IReadOnlyList<ClassRuntime> Live => _live.Values.Where(r => r.State is ClassState.Running or ClassState.Paused).ToList();

    public ClassRuntime? Get(Guid id) => _live.TryGetValue(id, out var r) ? r : null;

    /// <summary>Starts a class that was created but not started. Throws if it is unknown or already started.</summary>
    public async Task<ClassRuntime> StartAsync(Guid classId, CancellationToken ct = default)
    {
        var cls = store.GetClass(classId) ?? throw new KeyNotFoundException($"No class {classId}.");
        if (cls.State != ClassState.Created) throw new InvalidOperationException($"Class is {cls.State}, not Created.");
        var runtime = new ClassRuntime(cls, gcs, effects, store, weatherEffects: weather, terrain: terrain);
        if (!_live.TryAdd(classId, runtime)) throw new InvalidOperationException("Class is already live.");
        var recorder = recordings is null ? null : new ClassRecorder(runtime, recordings);
        try { await runtime.StartAsync(ct); }
        catch
        {
            _live.TryRemove(classId, out _);
            if (recorder is not null) await recorder.DisposeAsync();
            throw;
        }
        if (recorder is not null)
        {
            _recorders[classId] = recorder;
            recorder.Start();
        }
        if (dis is not null and not NullDisPublisher)
        {
            var feed = _feeds[classId] = new ClassDisFeed(runtime, dis);
            feed.Start();
        }
        if (cigi is not null)
        {
            var feed = _igFeeds[classId] = new ClassCigiFeed(runtime, cigi);
            feed.Start();
        }
        return runtime;
    }

    /// <summary>Ends a class, live or not. Returns the stored class, or null if unknown.</summary>
    public async Task<TrainingClass?> EndAsync(Guid classId, CancellationToken ct = default)
    {
        if (_live.TryRemove(classId, out var runtime))
        {
            if (_feeds.TryRemove(classId, out var feed)) await feed.DisposeAsync();
            if (_igFeeds.TryRemove(classId, out var igFeed))
            {
                await igFeed.DisposeAsync();
                // While the telemetry is still there.
                try { igFeed.Send(removing: true); }
                catch (System.Net.Sockets.SocketException ex) { System.Diagnostics.Trace.TraceWarning($"CIGI send failed: {ex.Message}"); }
            }
            await runtime.EndAsync(ct);
            // After EndAsync, so the class-ended event is in the recording.
            if (_recorders.TryRemove(classId, out var recorder)) await recorder.DisposeAsync();
        }
        else if (store.GetClass(classId) is { State: not ClassState.Ended } cls)
            store.SaveClass(cls with { State = ClassState.Ended, EndedUtc = DateTime.UtcNow });
        return store.GetClass(classId);
    }

    /// <summary>What has been recorded so far; null if the class is unknown.</summary>
    public Recording? Recording(Guid classId)
    {
        if (recordings is null || store.GetClass(classId) is null) return null;
        if (_recorders.TryGetValue(classId, out var recorder)) recorder.Flush();
        return recordings.Read(classId);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var id in _live.Keys.ToArray()) await EndAsync(id);
        if (gcs is IAsyncDisposable d) await d.DisposeAsync();
    }
}
