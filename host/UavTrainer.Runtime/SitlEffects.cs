using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

/// <summary>
/// Malfunctions that are SITL parameters. Each call recomputes the parameter from everything active on the seat, so
/// overlapping failures (two motors, or a motor and the pusher) combine and clearing one leaves the others.
/// </summary>
public sealed class SitlMalfunctionEffects : IMalfunctionEffects
{
    // ArduPlane quadplane outputs (sitl/README.md): pusher = output 3, VTOL motors 1..4 = outputs 5..8.
    const int PusherBit = 2, FirstVtolBit = 4;

    public const float HealthyBatteryVolts = 12.6f;   // SIM_BATT_VOLTAGE default
    public const float LowBatteryVolts = 10.5f;       // 3.5 V per cell, below BATT_LOW_VOLT

    public async Task ApplyAsync(ISeatSession seat, ActiveMalfunction changed, bool activated, IReadOnlyList<ActiveMalfunction> active, CancellationToken ct = default)
    {
        switch (changed.Kind)
        {
            case MalfunctionKind.GpsLoss:
                await Set(seat, "SIM_GPS1_ENABLE", Has(active, MalfunctionKind.GpsLoss) ? 0 : 1, ct);
                break;
            case MalfunctionKind.PusherFailure:
            case MalfunctionKind.VtolMotorFailure:
                // Failed motors run at SIM_ENGINE_MUL of their thrust: 0 = dead.
                await Set(seat, "SIM_ENGINE_MUL", 0, ct);
                await Set(seat, "SIM_ENGINE_FAIL", EngineFailMask(active), ct);
                break;
            case MalfunctionKind.LowBattery:
                await Set(seat, "SIM_BATT_VOLTAGE", Has(active, MalfunctionKind.LowBattery) ? LowBatteryVolts : HealthyBatteryVolts, ct);
                break;
            case MalfunctionKind.CameraFailure:
                if (activated) throw new NotSupportedException("Camera failure needs the CIGI sender to the IG (S7); the video is unaffected.");
                break;
        }
    }

    public static int EngineFailMask(IEnumerable<ActiveMalfunction> active)
    {
        int mask = 0;
        foreach (var m in active)
        {
            if (m.Kind == MalfunctionKind.PusherFailure) mask |= 1 << PusherBit;
            if (m.Kind == MalfunctionKind.VtolMotorFailure && m.MotorIndex is >= 1 and <= 4) mask |= 1 << (FirstVtolBit + m.MotorIndex.Value - 1);
        }
        return mask;
    }

    static bool Has(IReadOnlyList<ActiveMalfunction> active, MalfunctionKind kind) => active.Any(m => m.Kind == kind);

    static async Task Set(ISeatSession seat, string name, float value, CancellationToken ct)
    {
        if (!await seat.SetParamAsync(name, value, ct)) throw new IOException($"SITL did not confirm {name}={value}.");
    }
}

/// <summary>Applies the class's weather to one seat.</summary>
public interface IWeatherEffects
{
    Task ApplyAsync(ISeatSession seat, Weather weather, CancellationToken ct = default);
}

/// <summary>Wind acts on the flight model. Clouds, fog and rain are the IG's job (S7, G5).</summary>
public sealed class SitlWindEffects : IWeatherEffects
{
    public async Task ApplyAsync(ISeatSession seat, Weather weather, CancellationToken ct = default)
    {
        foreach (var (name, value) in new[]
        {
            ("SIM_WIND_DIR", (float)weather.WindDirFromDeg),
            ("SIM_WIND_TURB", (float)weather.WindTurbulence),
            ("SIM_WIND_SPD", (float)weather.WindSpeedMps),
        })
            if (!await seat.SetParamAsync(name, value, ct)) throw new IOException($"SITL did not confirm {name}={value}.");
    }
}
