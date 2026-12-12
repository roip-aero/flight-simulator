using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;

namespace UavTrainer.Runtime;

/// <summary>Live channel from the host to the instructor app, at <c>/hubs/class</c>. Commands go through the REST API.</summary>
public sealed class ClassHub : Hub;

/// <summary>One "live" message: the class as it is now, and its latest events.</summary>
public sealed record LiveUpdate(ClassLive Live, IReadOnlyList<RuntimeEvent> Events);

/// <summary>
/// Pushes every live class to the connected apps as "live" messages, and "ended" (with the class id) once a class is gone.
/// There is one instructor, so every connection gets every class.
/// </summary>
public sealed class ClassBroadcaster(ClassRegistry registry, IHubContext<ClassHub> hub) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);
    public const int EventTail = 50;

    readonly HashSet<Guid> _seen = new();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(ct))
            try { await BroadcastAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { System.Diagnostics.Trace.TraceWarning($"Live feed failed: {ex.Message}"); }
    }

    public async Task BroadcastAsync(CancellationToken ct = default)
    {
        var live = registry.Live;
        foreach (var id in _seen.Except(live.Select(r => r.ClassId)).ToList())
        {
            _seen.Remove(id);
            await hub.Clients.All.SendAsync("ended", id, ct);
        }
        foreach (var r in live)
        {
            _seen.Add(r.ClassId);
            await hub.Clients.All.SendAsync("live", new LiveUpdate(r.Live(), r.Events.TakeLast(EventTail).ToList()), ct);
        }
    }
}
