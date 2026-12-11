namespace UavTrainer.Sitl;

/// <summary>Where a seat's aircraft starts. Altitude is metres AMSL, heading degrees true.</summary>
public sealed record HomePosition(double LatitudeDeg, double LongitudeDeg, double AltitudeMslM, double HeadingDeg)
{
    /// <summary>Marana Regional (KAVQ), the default demo airfield.</summary>
    public static readonly HomePosition Kavq = new(32.4113, -111.2183, 619, 120);

    public override string ToString() => FormattableString.Invariant($"{LatitudeDeg},{LongitudeDeg},{AltitudeMslM},{HeadingDeg}");
}

/// <summary>One trainee seat: a SITL instance with its own MAVLink system id.</summary>
public sealed record SeatConfig(int Instance, int SysId, HomePosition Home)
{
    /// <summary>SERIAL0: the host router's connection. SITL exits if this client disconnects.</summary>
    public int HostPort => 5760 + 10 * Instance;

    /// <summary>SERIAL1, spare.</summary>
    public int SparePort => 5762 + 10 * Instance;

    public static SeatConfig ForInstance(int instance, HomePosition? home = null) =>
        new(instance, SysId: instance + 1, home ?? HomePosition.Kavq);
}
