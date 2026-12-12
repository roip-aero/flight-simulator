using UavTrainer.Lessons;
using UavTrainer.Mavlink;

namespace UavTrainer.Runtime;

/// <summary>One live seat: its SITL, its MAVLink router, and the controls the runtime needs.</summary>
public interface ISeatSession : IAsyncDisposable
{
    ClassSeat Seat { get; }
    SeatTelemetry Telemetry { get; }

    /// <summary>Datalink loss: drops all MAVLink between SITL and the trainee's QGC.</summary>
    bool LinkDropped { get; set; }

    /// <summary>Sets a SITL parameter and waits for SITL to confirm it.</summary>
    Task<bool> SetParamAsync(string name, float value, CancellationToken ct = default);

    /// <summary>Stops the simulation (SITL process suspended).</summary>
    Task FreezeAsync(CancellationToken ct = default);

    Task UnfreezeAsync(CancellationToken ct = default);
}

public interface ISeatSessionFactory
{
    Task<ISeatSession> StartAsync(ClassSeat seat, Lesson lesson, CancellationToken ct = default);
}

/// <summary>Turns a malfunction becoming active or clear into SITL / link / IG changes.</summary>
public interface IMalfunctionEffects
{
    /// <param name="active">All malfunctions now active on this seat, including the one just changed when it was activated.</param>
    Task ApplyAsync(ISeatSession seat, ActiveMalfunction changed, bool activated, IReadOnlyList<ActiveMalfunction> active, CancellationToken ct = default);
}

/// <summary>A malfunction currently in effect on a seat.</summary>
public sealed record ActiveMalfunction(
    Guid Id,
    int Seat,
    MalfunctionKind Kind,
    int? MotorIndex,
    double SinceSeconds,
    bool Scheduled,
    double? ExpiresAtSeconds);

/// <summary>Something that happened in a class, for the recorder (S9) and the live view (U3).</summary>
public sealed record RuntimeEvent(DateTime Utc, double ElapsedSeconds, string Kind, int? Seat, string Detail);

public sealed record SeatLive(int Seat, SeatTelemetry Telemetry, bool LinkDropped);

public sealed record ClassLive(
    Guid ClassId,
    ClassState State,
    double ElapsedSeconds,
    IReadOnlyList<SeatLive> Seats,
    IReadOnlyList<ActiveMalfunction> ActiveMalfunctions,
    Weather Weather);
