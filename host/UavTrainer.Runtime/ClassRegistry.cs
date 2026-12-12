using System.Collections.Concurrent;
using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>The live classes of this host.</summary>
public sealed class ClassRegistry(LessonStore store, ISeatSessionFactory seats, IMalfunctionEffects effects, IWeatherEffects? weather = null) : IAsyncDisposable
{
    readonly ConcurrentDictionary<Guid, ClassRuntime> _live = new();

    public ClassRuntime? Get(Guid id) => _live.TryGetValue(id, out var r) ? r : null;

    /// <summary>Starts a class that was created but not started. Throws if it is unknown or already started.</summary>
    public async Task<ClassRuntime> StartAsync(Guid classId, CancellationToken ct = default)
    {
        var cls = store.GetClass(classId) ?? throw new KeyNotFoundException($"No class {classId}.");
        if (cls.State != ClassState.Created) throw new InvalidOperationException($"Class is {cls.State}, not Created.");
        var runtime = new ClassRuntime(cls, seats, effects, store, weatherEffects: weather);
        if (!_live.TryAdd(classId, runtime)) throw new InvalidOperationException("Class is already live.");
        try { await runtime.StartAsync(ct); }
        catch { _live.TryRemove(classId, out _); throw; }
        return runtime;
    }

    /// <summary>Ends a class, live or not. Returns the stored class, or null if unknown.</summary>
    public async Task<TrainingClass?> EndAsync(Guid classId, CancellationToken ct = default)
    {
        if (_live.TryRemove(classId, out var runtime)) await runtime.EndAsync(ct);
        else if (store.GetClass(classId) is { State: not ClassState.Ended } cls)
            store.SaveClass(cls with { State = ClassState.Ended, EndedUtc = DateTime.UtcNow });
        return store.GetClass(classId);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var id in _live.Keys.ToArray()) await EndAsync(id);
        if (seats is IAsyncDisposable d) await d.DisposeAsync();
    }
}
