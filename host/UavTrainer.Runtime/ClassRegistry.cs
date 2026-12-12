using System.Collections.Concurrent;
using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>The live classes of this host.</summary>
public sealed class ClassRegistry(LessonStore store, IGcsSessionFactory gcs, IMalfunctionEffects effects, IWeatherEffects? weather = null, RecordingStore? recordings = null) : IAsyncDisposable
{
    readonly ConcurrentDictionary<Guid, ClassRuntime> _live = new();

    readonly ConcurrentDictionary<Guid, ClassRecorder> _recorders = new();

    public ClassRuntime? Get(Guid id) => _live.TryGetValue(id, out var r) ? r : null;

    /// <summary>Starts a class that was created but not started. Throws if it is unknown or already started.</summary>
    public async Task<ClassRuntime> StartAsync(Guid classId, CancellationToken ct = default)
    {
        var cls = store.GetClass(classId) ?? throw new KeyNotFoundException($"No class {classId}.");
        if (cls.State != ClassState.Created) throw new InvalidOperationException($"Class is {cls.State}, not Created.");
        var runtime = new ClassRuntime(cls, gcs, effects, store, weatherEffects: weather);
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
        return runtime;
    }

    /// <summary>Ends a class, live or not. Returns the stored class, or null if unknown.</summary>
    public async Task<TrainingClass?> EndAsync(Guid classId, CancellationToken ct = default)
    {
        if (_live.TryRemove(classId, out var runtime))
        {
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
