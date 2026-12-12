using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>
/// Runs one class: starts its GCS, keeps class time, fires scheduled malfunctions, and applies live controls
/// (pause, resume, inject, clear, end), and moves the
/// scripted entities. Persists the class state as it changes.
/// </summary>
public sealed class ClassRuntime : IAsyncDisposable
{
    readonly TrainingClass _class;
    readonly IGcsSessionFactory _factory;
    readonly IMalfunctionEffects _effects;
    readonly IWeatherEffects? _weatherEffects;
    readonly LessonStore _store;
    readonly CgfRunner _cgf;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Dictionary<int, IGcsSession> _gcs = new();
    // The same sessions in GCS order, for readers that don't hold the gate (live view, recorder, DIS).
    volatile IGcsSession[] _sessions = [];
    readonly Dictionary<Guid, ActiveMalfunction> _active = new();
    readonly HashSet<Guid> _fired = new();
    readonly List<RuntimeEvent> _events = new();
    readonly CancellationTokenSource _cts = new();
    Task? _loop;
    DateTime? _startedUtc;

    public ClassRuntime(TrainingClass cls, IGcsSessionFactory factory, IMalfunctionEffects effects, LessonStore store, ClassClock? clock = null, IWeatherEffects? weatherEffects = null, ITerrainHeight? terrain = null)
    {
        _cgf = new CgfRunner(cls.Lesson.CgfEntities ?? [], terrain, cls.Lesson.Home.AltMslM);
        _weatherEffects = weatherEffects;
        Weather = cls.Lesson.Weather;
        _class = cls;
        _factory = factory;
        _effects = effects;
        _store = store;
        Clock = clock ?? new ClassClock();
    }

    public Guid ClassId => _class.Id;
    public Lesson Lesson => _class.Lesson;
    public ClassState State { get; private set; } = ClassState.Created;
    public ClassClock Clock { get; }

    /// <summary>The class's current weather: the lesson's until the instructor changes it.</summary>
    public Weather Weather { get; private set; }
    public event Action<RuntimeEvent>? Event;

    public IReadOnlyList<RuntimeEvent> Events { get { lock (_events) return _events.ToArray(); } }

    // ---- lifecycle

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != ClassState.Created) throw new InvalidOperationException($"Class is {State}, not Created.");
            // Start every GCS and wait for all of them, so a failure can't leave the others running untracked.
            var attempts = _class.Gcs.Select(s => Task.Run(() => _factory.StartAsync(s, _class.Lesson, ct))).ToList();
            try { await Task.WhenAll(attempts); } catch { /* inspected below */ }
            var started = attempts.Where(t => t.IsCompletedSuccessfully).Select(t => t.Result).ToList();
            if (attempts.Any(t => !t.IsCompletedSuccessfully))
            {
                foreach (var s in started) await s.DisposeAsync();
                throw attempts.First(t => !t.IsCompletedSuccessfully).Exception!.InnerExceptions[0];
            }
            foreach (var s in started) _gcs[s.Gcs.Number] = s;
            _sessions = started.OrderBy(s => s.Gcs.Number).ToArray();

            await ApplyWeatherAsync(ct);
            _startedUtc = DateTime.UtcNow;
            State = ClassState.Running;
            Clock.Start();
            Persist();
            Emit("class-started", null, $"{_gcs.Count} GCS");
            UpdateEntities();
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
            await Task.WhenAll(_gcs.Values.Select(s => s.FreezeAsync(ct)));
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
            await Task.WhenAll(_gcs.Values.Select(s => s.UnfreezeAsync(ct)));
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
            _sessions = [];
            foreach (var s in _gcs.Values) await s.DisposeAsync();
            _gcs.Clear();
            _active.Clear();
            Persist();
            if (wasLive) Emit("class-ended", null, "");
        }
        finally { _gate.Release(); }
        if (_loop is not null) try { await _loop; } catch (OperationCanceledException) { }
    }

    // ---- weather

    /// <summary>Changes the weather for every GCS in the class.</summary>
    public async Task SetWeatherAsync(Weather weather, CancellationToken ct = default)
    {
        var errors = LessonValidator.ValidateWeather(weather);
        if (errors.Count > 0) throw new ArgumentException(string.Join(" ", errors), nameof(weather));
        await _gate.WaitAsync(ct);
        try
        {
            if (State != ClassState.Running) throw new InvalidOperationException($"Class is {State}; weather can only be changed while it is running.");
            Weather = weather;
            Emit("weather", null, $"wind {weather.WindSpeedMps} m/s from {weather.WindDirFromDeg}, visibility {weather.VisibilityM} m, cloud {weather.CloudCoverPct}%, {weather.Precipitation}");
            await ApplyWeatherAsync(ct);
        }
        finally { _gate.Release(); }
    }

    async Task ApplyWeatherAsync(CancellationToken ct)
    {
        if (_weatherEffects is null) return;
        await Task.WhenAll(_gcs.Values.Select(async gcs =>
        {
            try { await _weatherEffects.ApplyAsync(gcs, Weather, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Emit("effect-error", gcs.Gcs.Number, $"weather: {ex.Message}"); }
        }));
    }

    // ---- malfunctions

    /// <summary>Instructor injects a malfunction on a GCS, now. Returns the active entry; clear it by its id.</summary>
    public async Task<ActiveMalfunction> InjectAsync(int gcsNumber, MalfunctionKind kind, int? motorIndex = null, double? durationSeconds = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != ClassState.Running) throw new InvalidOperationException($"Class is {State}; malfunctions can only be injected while it is running.");
            if (!_gcs.ContainsKey(gcsNumber)) throw new ArgumentException($"No GCS {gcsNumber} in this class.", nameof(gcsNumber));
            if (kind == MalfunctionKind.VtolMotorFailure && motorIndex is not (>= 1 and <= 4)) throw new ArgumentException("VTOL motor failure needs a motor index 1..4.", nameof(motorIndex));
            var now = Clock.Elapsed.TotalSeconds;
            var m = new ActiveMalfunction(Guid.NewGuid(), gcsNumber, kind, motorIndex, now, Scheduled: false, durationSeconds is { } d ? now + d : null);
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
            // A frozen SITL can't confirm the change.
            if (State != ClassState.Running) throw new InvalidOperationException($"Class is {State}; malfunctions can only be cleared while it is running.");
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
                if (!_gcs.ContainsKey(m.GcsNumber)) { Emit("malfunction-skipped", m.GcsNumber, $"{m.Kind}: GCS not in class"); continue; }
                await ActivateAsync(new ActiveMalfunction(m.Id, m.GcsNumber, m.Kind, m.MotorIndex, elapsed, Scheduled: true,
                                                          m.DurationSeconds is { } d ? elapsed + d : null), ct);
            }

            UpdateEntities();
        }
        finally { _gate.Release(); }
    }

    void UpdateEntities()
    {
        foreach (var e in _cgf.Update(Clock.Elapsed.TotalSeconds, LiveGcs()))
            Emit($"cgf-{e.Status.ToString().ToLowerInvariant()}", null, e.Name);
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
        Emit("malfunction-on", m.GcsNumber, Describe(m) + (m.Scheduled ? " (scheduled)" : " (injected)"));
        await ApplyAsync(m, activated: true, ct);
    }

    async Task DeactivateAsync(Guid id, string why, CancellationToken ct)
    {
        var m = _active[id];
        lock (_active) _active.Remove(id);
        Emit("malfunction-off", m.GcsNumber, $"{Describe(m)} ({why})");
        await ApplyAsync(m, activated: false, ct);
    }

    async Task ApplyAsync(ActiveMalfunction m, bool activated, CancellationToken ct)
    {
        if (!_gcs.TryGetValue(m.GcsNumber, out var gcs)) return;
        var onGcs = ActiveMalfunctions.Where(a => a.GcsNumber == m.GcsNumber).ToList();
        try { await _effects.ApplyAsync(gcs, m, activated, onGcs, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Emit("effect-error", m.GcsNumber, $"{Describe(m)}: {ex.Message}"); }
    }

    static string Describe(ActiveMalfunction m) => m.MotorIndex is { } i ? $"{m.Kind} motor {i}" : m.Kind.ToString();

    // ---- live view

    public ClassLive Live() => new(
        _class.Id, State, Clock.Elapsed.TotalSeconds,
        LiveGcs(), ActiveMalfunctions, Weather, _cgf.States);

    List<GcsLive> LiveGcs() =>
        _sessions.Select(s => new GcsLive(s.Gcs.Number, s.Telemetry, s.LinkDropped, s.PayloadHfovDeg, s.PayloadSensor)).ToList();

    void Persist()
    {
        var ended = State == ClassState.Ended ? DateTime.UtcNow : (DateTime?)null;
        _store.SaveClass(_class with { State = State, StartedUtc = _startedUtc ?? _class.StartedUtc, EndedUtc = ended ?? _class.EndedUtc });
    }

    void Emit(string kind, int? gcsNumber, string detail)
    {
        var e = new RuntimeEvent(DateTime.UtcNow, Clock.Elapsed.TotalSeconds, kind, gcsNumber, detail);
        lock (_events) _events.Add(e);
        Event?.Invoke(e);
    }

    public async ValueTask DisposeAsync() => await EndAsync();
}
