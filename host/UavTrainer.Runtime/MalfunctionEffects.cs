using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>
/// Effects the runtime owns today. Datalink loss only needs the router. The SITL parameter mapping
/// (engines, GPS, battery, wind) and camera failure over CIGI belong to S8/S7 and plug in by wrapping this.
/// </summary>
public sealed class DatalinkMalfunctionEffects : IMalfunctionEffects
{
    public Task ApplyAsync(ISeatSession seat, ActiveMalfunction changed, bool activated, IReadOnlyList<ActiveMalfunction> active, CancellationToken ct = default)
    {
        if (changed.Kind == MalfunctionKind.DatalinkLoss)
            seat.LinkDropped = active.Any(m => m.Kind == MalfunctionKind.DatalinkLoss);
        return Task.CompletedTask;
    }
}

/// <summary>Runs several effect handlers in order.</summary>
public sealed class CompositeMalfunctionEffects(params IMalfunctionEffects[] handlers) : IMalfunctionEffects
{
    public async Task ApplyAsync(ISeatSession seat, ActiveMalfunction changed, bool activated, IReadOnlyList<ActiveMalfunction> active, CancellationToken ct = default)
    {
        foreach (var h in handlers) await h.ApplyAsync(seat, changed, activated, active, ct);
    }
}
