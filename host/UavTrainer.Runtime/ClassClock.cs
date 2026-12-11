namespace UavTrainer.Runtime;

/// <summary>Class elapsed time. Stops while the class is paused, so scheduled malfunctions pause with it.</summary>
public sealed class ClassClock
{
    readonly Func<TimeSpan> _now;
    TimeSpan _accumulated;
    TimeSpan? _runningSince;

    public ClassClock(Func<TimeSpan>? monotonicNow = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _now = monotonicNow ?? (() => sw.Elapsed);
    }

    public bool Running => _runningSince is not null;

    public TimeSpan Elapsed => _accumulated + (_runningSince is { } t ? _now() - t : TimeSpan.Zero);

    public void Start() => _runningSince ??= _now();

    public void Pause()
    {
        if (_runningSince is not { } t) return;
        _accumulated += _now() - t;
        _runningSince = null;
    }
}
