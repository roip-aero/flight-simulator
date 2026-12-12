using UavTrainer.Lessons;
using UavTrainer.Mavlink;

namespace UavTrainer.Runtime;

/// <summary>One live GCS: its SITL, its MAVLink router, and the controls the runtime needs.</summary>
public interface IGcsSession : IAsyncDisposable
{
    ClassGcs Gcs { get; }
    GcsTelemetry Telemetry { get; }

    /// <summary>The payload camera's horizontal field of view, set by the trainee's zoom.</summary>
    double PayloadHfovDeg { get; }

    /// <summary>Daylight or IR, picked by the trainee.</summary>
    PayloadSensor PayloadSensor { get; }

    /// <summary>Datalink loss: drops all MAVLink between SITL and the trainee's QGC.</summary>
    bool LinkDropped { get; set; }

    /// <summary>Sets a SITL parameter and waits for SITL to confirm it.</summary>
    Task<bool> SetParamAsync(string name, float value, CancellationToken ct = default);

    /// <summary>Stops the simulation (SITL process suspended).</summary>
    Task FreezeAsync(CancellationToken ct = default);

    Task UnfreezeAsync(CancellationToken ct = default);
}

public interface IGcsSessionFactory
{
    Task<IGcsSession> StartAsync(ClassGcs gcs, Lesson lesson, CancellationToken ct = default);
}

/// <summary>Turns a malfunction becoming active or clear into SITL / link / IG changes.</summary>
public interface IMalfunctionEffects
{
    /// <param name="active">All malfunctions now active on this GCS, including the one just changed when it was activated.</param>
    Task ApplyAsync(IGcsSession gcs, ActiveMalfunction changed, bool activated, IReadOnlyList<ActiveMalfunction> active, CancellationToken ct = default);
}

/// <summary>A malfunction currently in effect on a GCS.</summary>
public sealed record ActiveMalfunction(
    Guid Id,
    int GcsNumber,
    MalfunctionKind Kind,
    int? MotorIndex,
    double SinceSeconds,
    bool Scheduled,
    double? ExpiresAtSeconds);

/// <summary>Something that happened in a class, for the recorder (S9) and the live view (U3).</summary>
public sealed record RuntimeEvent(DateTime Utc, double ElapsedSeconds, string Kind, int? GcsNumber, string Detail);

public sealed record GcsLive(int GcsNumber, GcsTelemetry Telemetry, bool LinkDropped,
    double PayloadHfovDeg = PayloadCamera.WideHfovDeg, PayloadSensor PayloadSensor = PayloadSensor.Daylight);

public sealed record ClassLive(
    Guid ClassId,
    ClassState State,
    double ElapsedSeconds,
    IReadOnlyList<GcsLive> Gcs,
    IReadOnlyList<ActiveMalfunction> ActiveMalfunctions,
    Weather Weather,
    IReadOnlyList<CgfState> Entities);
