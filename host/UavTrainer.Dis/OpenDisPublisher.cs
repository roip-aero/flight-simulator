using System.Net;
using System.Net.Sockets;
using OpenDisNet;
using OpenDisNet.Enumerations;
using OpenDisNet.Pdus;

namespace UavTrainer.Dis;

public sealed record DisOptions(
    byte ExerciseId = 1,
    ushort SiteId = 1,
    ushort ApplicationId = 1,
    string Address = "255.255.255.255",
    int Port = 3000);

/// <summary>Publishes Entity State PDUs (DIS v7) over UDP using OpenDisNet.</summary>
public sealed class OpenDisPublisher : IDisPublisher, IDisposable
{
    readonly DisOptions _options;
    readonly Func<byte[], int, Task>? _send;
    readonly UdpClient? _udp;
    readonly IPEndPoint? _endpoint;

    public OpenDisPublisher(DisOptions options)
    {
        _options = options;
        _udp = new UdpClient { EnableBroadcast = true };
        _endpoint = new IPEndPoint(IPAddress.Parse(options.Address), options.Port);
    }

    /// <summary>Test seam: send datagrams to a delegate instead of a socket.</summary>
    public OpenDisPublisher(DisOptions options, Action<byte[]> sink)
    {
        _options = options;
        _send = (b, n) => { sink(b.AsSpan(0, n).ToArray()); return Task.CompletedTask; };
    }

    public void Publish(DisEntityState state)
    {
        var data = DisSerializer.Serialize(BuildPdu(state));
        if (_send is not null) _send(data, data.Length).GetAwaiter().GetResult();
        else _udp!.Send(data, data.Length, _endpoint!);
    }

    public EntityStatePdu BuildPdu(DisEntityState s)
    {
        var (x, y, z) = Geodesy.ToEcef(s.LatitudeDeg, s.LongitudeDeg, s.AltitudeMslM);
        var (vx, vy, vz) = Geodesy.NedToEcef(s.LatitudeDeg, s.LongitudeDeg, s.VelocityNorthMps, s.VelocityEastMps, s.VelocityDownMps);
        var (psi, theta, phi) = Geodesy.ToDisEuler(s.LatitudeDeg, s.LongitudeDeg, s.HeadingDeg, s.PitchDeg, s.RollDeg);

        var pdu = new EntityStatePdu();
        pdu.ExerciseId = _options.ExerciseId;
        pdu.EntityId.SiteId = _options.SiteId;
        pdu.EntityId.ApplicationId = _options.ApplicationId;
        pdu.EntityId.EntityNumber = s.EntityNumber;
        pdu.ForceId = ForceId.Friendly;
        pdu.EntityType = TypeFor(s.Kind);
        pdu.EntityLocation = new Vector3Double { X = x, Y = y, Z = z };
        pdu.EntityLinearVelocity = new Vector3Float { X = (float)vx, Y = (float)vy, Z = (float)vz };
        pdu.EntityOrientation.Psi = psi;
        pdu.EntityOrientation.Theta = theta;
        pdu.EntityOrientation.Phi = phi;
        pdu.Marking.CharacterSet = EntityMarkingCharacterSet.Ascii;
        pdu.Marking.Characters = System.Text.Encoding.ASCII.GetBytes(s.Marking.PadRight(11)[..11]);
        return pdu;
    }

    static EntityType TypeFor(DisEntityKind kind) => kind switch
    {
        DisEntityKind.Uav => new EntityType { EntityKind = EntityKind.Platform, Domain = new Domain { Value = 2 }, Country = Country.UnitedStatesOfAmericaUsa, Category = 50 },
        DisEntityKind.GroundVehicle => new EntityType { EntityKind = EntityKind.Platform, Domain = new Domain { Value = 1 }, Country = Country.UnitedStatesOfAmericaUsa, Category = 1 },
        _ => new EntityType { EntityKind = EntityKind.LifeForm, Domain = new Domain { Value = 1 }, Country = Country.UnitedStatesOfAmericaUsa, Category = 1 },
    };

    public void Dispose() => _udp?.Dispose();
}
