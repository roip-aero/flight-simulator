using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>
/// Runs one class: starts its seats, keeps class time, fires scheduled malfunctions, and applies live controls
/// (pause, resume, inject, clear, end). Persists the class state as it changes.
/// </summary>
public sealed class ClassRuntime : IAsyncDisposable
{
    readonly TrainingClass _class;
    readonly ISeatSessionFactory _factory;
    readonly IMalfunctionEffects _effects;
    readonly LessonStore _store;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Dictionary<int, ISeatSession> _seats = new();
    readonly Dictionary<Guid, ActiveMalfunction> _active = new();
    readonly HashSet<Guid> _fired = new();
    readonly List<RuntimeEvent> _events = new();
    readonly CancellationTokenSource _cts = new();
    Task? _loop;
    DateTime? _startedUtc;

    public ClassRuntime(TrainingClass cls, ISeatSessionFactory factory, IMalfunctionEffects effects, LessonStore store, ClassClock? clock = null)
    {
        _class = cls;
        _factory = factory;
        _effects = effects;
        _store = store;
        Clock = clock ?? new ClassClock();
    }

    public Guid ClassId => _class.Id;
    public ClassState State { get; private set; } = ClassState.Created;
    public ClassClock Clock { get; }
    public event Action<RuntimeEvent>? Event;

    public IReadOnlyList<RuntimeEvent> Events { get { lock (_events) return _events.ToArray(); } }

    // ---- lifecycle

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != ClassState.Created) throw new InvalidOperationException($"Class is {State}, not Created.");
            // Start every seat and wait for all of them, so a failure can't leave the others running untracked.
            var attempts = _class.Seats.Select(s => Task.Run(() => _factory.StartAsync(s, _class.Lesson, ct))).ToList();
            try { await Task.WhenAll(attempts); } catch { /* inspected below */ }
            var started = attempts.Where(t => t.IsCompletedSuccessfully).Select(t => t.Result).ToList();
            if (attempts.Any(t => !t.IsCompletedSuccessfully))
            {
                foreach (var s in started) await s.DisposeAsync();
                throw attempts.First(t => !t.IsCompletedSuccessfully).Exception!.InnerExceptions[0];
            }
            foreach (var s in started) _seats[s.Seat.Number] = s;

            _startedUtc = DateTime.UtcNow;
            State = ClassState.Running;
            Clock.Start();
            Persist();
            Emit("class-started", null, $"{_seats.Count} seat(s)");
            _loop = Task.Run(() => LoopAsync(_cts.Token));
        }
        finally { _gate.Release(); }
    }

    public async Task PauseAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != ClassState.Running) throw new InvalidOperationException($"Class is {State}, not Running.");
            Clock.Pause();
            State = ClassState.Paused;
            await Task.WhenAll(_seats.Values.Select(s => s.FreezeAsync(ct)));
            Persist();
            Emit("class-paused", null, "");
        }
        finally { _gate.Release(); }
    }

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != ClassState.Paused) throw new InvalidOperationException($"Class is {State}, not Paused.");
            await Task.WhenAll(_seats.Values.Select(s => s.UnfreezeAsync(ct)));
            State = ClassState.Running;
            Clock.Start();
            Persist();
            Emit("class-resumed", null, "");
        }
        finally { _gate.Release(); }
    }

    public async Task EndAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State == ClassState.Ended) return;
            _cts.Cancel();
            Clock.Pause();
            var wasLive = State is ClassState.Running or ClassState.Paused;
            State = ClassState.Ended;
            foreach (var s in _seats.Values) await s.DisposeAsync();
            _seats.Clear();
            _active.Clear();
            Persist();
            if (wasLive) Emit("class-ended", null, "");
        }
        finally { _gate.Release(); }
        if (_loop is not null) try { await _loop; } catch (OperationCanceledException) { }
    }

    // ---- malfunctions

    /// <summary>Instructor injects a malfunction on a seat, now. Returns the active entry; clear it by its id.</summary>
    public async Task<ActiveMalfunction> InjectAsync(int seat, MalfunctionKind kind, int? motorIndex = null, double? durationSeconds = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != ClassState.Running) throw new InvalidOperationException($"Class is {State}; malfunctions can only be injected while it is running.");
            if (!_seats.ContainsKey(seat)) throw new ArgumentException($"No seat {seat} in this class.", nameof(seat));
            if (kind == MalfunctionKind.VtolMotorFailure && motorIndex is not (>= 1 and <= 4)) throw new ArgumentException("VTOL motor failure needs a motor index 1..4.", nameof(motorIndex));
            var now = Clock.Elapsed.TotalSeconds;
            var m = new ActiveMalfunction(Guid.NewGuid(), seat, kind, motorIndex, now, Scheduled: false, durationSeconds is { } d ? now + d : null);
            await ActivateAsync(m, ct);
            return m;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> ClearAsync(Guid activeId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_active.ContainsKey(activeId)) return false;
            await DeactivateAsync(activeId, "cleared", ct);
            return true;
        }
        finally { _gate.Release(); }
    }

    public IReadOnlyList<ActiveMalfunction> ActiveMalfunctions { get { lock (_active) return _active.Values.ToArray(); } }

    // ---- scheduler

    /// <summary>One scheduler step: fires due scheduled malfunctions and expires timed ones. Called by the loop; public so tests can drive it.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != ClassState.Running) return;
            var elapsed = Clock.Elapsed.TotalSeconds;

            foreach (var id in _active.Values.Where(a => a.ExpiresAtSeconds is { } t && t <= elapsed).Select(a => a.Id).ToList())
                await DeactivateAsync(id, "expired", ct);

            foreach (var m in _class.Lesson.Malfunctions.Where(m => m.AtSeconds is { } t && t <= elapsed && !_fired.Contains(m.Id)))
            {
                _fired.Add(m.Id);
                if (!_seats.ContainsKey(m.Seat)) { Emit("malfunction-skipped", m.Seat, $"{m.Kind}: seat not in class"); continue; }
                await ActivateAsync(new ActiveMalfunction(m.Id, m.Seat, m.Kind, m.MotorIndex, elapsed, Scheduled: true,
                                                          m.DurationSeconds is { } d ? elapsed + d : null), ct);
            }
        }
        finally { _gate.Release(); }
    }

    async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(ct))
            try { await TickAsync(ct); } catch (OperationCanceledException) { throw; } catch (Exception ex) { Emit("scheduler-error", null, ex.Message); }
    }

    async Task ActivateAsync(ActiveMalfunction m, CancellationToken ct)
    {
        lock (_active) _active[m.Id] = m;
        Emit("malfunction-on", m.Seat, Describe(m) + (m.Scheduled ? " (scheduled)" : " (injected)"));
        await ApplyAsync(m, activated: true, ct);
    }

    async Task DeactivateAsync(Guid id, string why, CancellationToken ct)
    {
        var m = _active[id];
        lock (_active) _active.Remove(id);
        Emit("malfunction-off", m.Seat, $"{Describe(m)} ({why})");
        await ApplyAsync(m, activated: false, ct);
    }

    async Task ApplyAsync(ActiveMalfunction m, bool activated, CancellationToken ct)
    {
        if (!_seats.TryGetValue(m.Seat, out var seat)) return;
        var onSeat = ActiveMalfunctions.Where(a => a.Seat == m.Seat).ToList();
        try { await _effects.ApplyAsync(seat, m, activated, onSeat, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Emit("effect-error", m.Seat, $"{Describe(m)}: {ex.Message}"); }
    }

    static string Describe(ActiveMalfunction m) => m.MotorIndex is { } i ? $"{m.Kind} motor {i}" : m.Kind.ToString();

    // ---- live view

    public ClassLive Live() => new(
        _class.Id, State, Clock.Elapsed.TotalSeconds,
        _seats.Values.OrderBy(s => s.Seat.Number).Select(s => new SeatLive(s.Seat.Number, s.Telemetry, s.LinkDropped)).ToList(),
        ActiveMalfunctions);

    void Persist()
    {
        var ended = State == ClassState.Ended ? DateTime.UtcNow : (DateTime?)null;
        _store.SaveClass(_class with { State = State, StartedUtc = _startedUtc ?? _class.StartedUtc, EndedUtc = ended ?? _class.EndedUtc });
    }

    void Emit(string kind, int? seat, string detail)
    {
        var e = new RuntimeEvent(DateTime.UtcNow, Clock.Elapsed.TotalSeconds, kind, seat, detail);
        lock (_events) _events.Add(e);
        Event?.Invoke(e);
    }

    public async ValueTask DisposeAsync() => await EndAsync();
}
