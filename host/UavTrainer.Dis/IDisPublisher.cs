namespace UavTrainer.Dis;

/// <summary>Kind of simulated entity, mapped to a DIS entity type.</summary>
public enum DisEntityKind { Uav, GroundVehicle, Person }

/// <summary>Host-side entity state, independent of OpenDisNet. Angles in degrees, speeds in m/s, NED frame.</summary>
public sealed record DisEntityState(
    ushort EntityNumber,
    DisEntityKind Kind,
    string Marking,
    double LatitudeDeg,
    double LongitudeDeg,
    double AltitudeMslM,
    double HeadingDeg,
    double PitchDeg,
    double RollDeg,
    double VelocityNorthMps,
    double VelocityEastMps,
    double VelocityDownMps);

/// <summary>Thin seam over the DIS library (see docs/demo-spec.md). Hosts depend on this, not on OpenDisNet.</summary>
public interface IDisPublisher
{
    void Publish(DisEntityState state);
}

/// <summary>Publisher that discards everything; used when DIS output is disabled.</summary>
public sealed class NullDisPublisher : IDisPublisher
{
    public void Publish(DisEntityState state) { }
}
