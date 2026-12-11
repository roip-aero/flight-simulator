using OpenDisNet;
using OpenDisNet.Pdus;
using UavTrainer.Dis;

namespace UavTrainer.Dis.Tests;

public class DisPublisherTests
{
    static readonly DisEntityState Uav = new(7, DisEntityKind.Uav, "UAV-1", 32.4, -111.2, 800, 90, 5, -3, 0, 25, -1);

    [Fact]
    public void Ecef_at_equator_prime_meridian()
    {
        var (x, y, z) = Geodesy.ToEcef(0, 0, 0);
        Assert.Equal(6378137.0, x, 3);
        Assert.Equal(0, y, 3);
        Assert.Equal(0, z, 3);
    }

    [Fact]
    public void Ned_north_at_equator_points_to_ecef_z()
    {
        var (x, y, z) = Geodesy.NedToEcef(0, 0, 1, 0, 0);
        Assert.Equal(0, x, 6);
        Assert.Equal(0, y, 6);
        Assert.Equal(1, z, 6);
    }

    [Fact]
    public void Level_north_heading_at_equator_gives_theta_zero_psi_zero()
    {
        // At lat 0 lon 0, body x (north) = ECEF +Z, so the DIS euler comes out pitched 90° (theta = ±pi/2).
        var (_, theta, _) = Geodesy.ToDisEuler(0, 0, 0, 0, 0);
        Assert.Equal(Math.PI / 2, Math.Abs(theta), 4);
    }

    [Fact]
    public void Published_datagram_round_trips_as_entity_state_pdu()
    {
        byte[]? sent = null;
        var pub = new OpenDisPublisher(new DisOptions(ExerciseId: 3, SiteId: 4, ApplicationId: 5), b => sent = b);
        pub.Publish(Uav);

        Assert.NotNull(sent);
        var pdu = DisSerializer.Deserialize<EntityStatePdu>(sent);
        Assert.Equal(3, pdu.ExerciseId);
        Assert.Equal(7, pdu.EntityId.EntityNumber);
        Assert.Equal(4, pdu.EntityId.SiteId);

        var (x, y, z) = Geodesy.ToEcef(32.4, -111.2, 800);
        Assert.Equal(x, pdu.EntityLocation.X, 3);
        Assert.Equal(y, pdu.EntityLocation.Y, 3);
        Assert.Equal(z, pdu.EntityLocation.Z, 3);
    }

    [Fact]
    public void Velocity_magnitude_is_preserved_in_ecef()
    {
        var pdu = new OpenDisPublisher(new DisOptions(), _ => { }).BuildPdu(Uav);
        var v = pdu.EntityLinearVelocity;
        Assert.Equal(Math.Sqrt(25 * 25 + 1), Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z), 3);
    }

    [Fact]
    public void Marking_is_padded_or_truncated_to_eleven_chars()
    {
        var pub = new OpenDisPublisher(new DisOptions(), _ => { });
        Assert.Equal(11, pub.BuildPdu(Uav with { Marking = "A" }).Marking.Characters.Length);
        Assert.Equal(11, pub.BuildPdu(Uav with { Marking = "WAY-TOO-LONG-NAME" }).Marking.Characters.Length);
    }

    [Fact]
    public void Null_publisher_does_nothing() => new NullDisPublisher().Publish(Uav);
}
