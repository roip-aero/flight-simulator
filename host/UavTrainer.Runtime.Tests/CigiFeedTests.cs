using System.Buffers.Binary;
using UavTrainer.Cigi;
using UavTrainer.Lessons;
using UavTrainer.Mavlink;
using UavTrainer.Runtime;

namespace UavTrainer.Runtime.Tests;

sealed class FakeCigiLink(params int[] igs) : ICigiLink
{
    public readonly List<(int Gcs, byte[] Datagram)> Sent = new();
    public bool Has(int gcsNumber) => igs.Contains(gcsNumber);
    public void Send(int gcsNumber, byte[] datagram) => Sent.Add((gcsNumber, datagram));
}

public class CigiFeedTests
{
    static List<byte[]> Packets(byte[] datagram)
    {
        var list = new List<byte[]>();
        for (int at = 0; at < datagram.Length; at += datagram[at + 1]) list.Add(datagram[at..(at + datagram[at + 1])]);
        return list;
    }

    static ushort EntityId(byte[] p, int at = 2) => BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(at));

    static async Task<(Env, ClassRuntime, FakeCigiLink, ClassCigiFeed)> Running(params int[] igs)
    {
        var e = new Env();
        var lesson = Env.Lesson() with { CgfEntities = [new CgfEntity(Guid.NewGuid(), "Truck", CgfModel.Truck,
            [new GeoPoint(32.41, -111.22), new GeoPoint(32.41, -111.20)], 10, new CgfTrigger())] };
        var link = new FakeCigiLink(igs);
        var rt = new ClassRuntime(e.NewClass(lesson), e.Factory,
            new CompositeMalfunctionEffects(new CameraMalfunctionEffects(link)), e.Store, e.Clock());
        await rt.StartAsync();
        foreach (var gcs in e.Factory.Started)
            gcs.Telemetry = new GcsTelemetry { LatitudeDeg = 32.4113, LongitudeDeg = -111.2183, AltitudeMslM = 700, HeadingDeg = 90, GimbalPitchDeg = -30 };
        return (e, rt, link, new ClassCigiFeed(rt, link));
    }

    [Fact]
    public async Task Each_ig_sees_everything_and_looks_from_its_own_uav()
    {
        var (e, rt, link, feed) = await Running(1, 2);
        using var _ = e; await using var __ = rt; await using var ___ = feed;
        feed.Send();

        Assert.Equal([1, 2], link.Sent.Select(s => s.Gcs).Order());
        foreach (var (gcs, datagram) in link.Sent)
        {
            var packets = Packets(datagram);
            Assert.Equal(CigiMessage.IgControlId, packets[0][0]);
            Assert.Equal([1, 2, 101], packets.Where(p => p[0] == CigiMessage.EntityControlId).Select(p => (int)EntityId(p)));
            Assert.Equal(gcs, EntityId(packets.Single(p => p[0] == CigiMessage.ViewControlId), 6));
            Assert.Single(packets, p => p[0] == CigiMessage.CelestialControlId);
            Assert.Single(packets, p => p[0] == CigiMessage.AtmosphereControlId);
        }
    }

    [Theory]
    [InlineData(PayloadSensor.Daylight, CigiSensor.Daylight)]
    [InlineData(PayloadSensor.IrWhiteHot, CigiSensor.IrWhiteHot)]
    [InlineData(PayloadSensor.IrBlackHot, CigiSensor.IrBlackHot)]
    public async Task The_trainees_sensor_reaches_only_their_ig(PayloadSensor picked, CigiSensor sent)
    {
        var (e, rt, link, feed) = await Running(1, 2);
        using var _ = e; await using var __ = rt; await using var ___ = feed;
        e.Factory.Started.Single(g => g.Gcs.Number == 2).PayloadSensor = picked;
        feed.Send();

        byte Sensor(int gcs) => Packets(link.Sent.Single(s => s.Gcs == gcs).Datagram).Single(p => p[0] == CigiMessage.PayloadStateId)[3];
        Assert.Equal((0, (byte)sent), (Sensor(1), Sensor(2)));
    }

    [Fact]
    public async Task Each_ig_gets_its_own_trainees_zoom()
    {
        var (e, rt, link, feed) = await Running(1, 2);
        using var _ = e; await using var __ = rt; await using var ___ = feed;
        e.Factory.Started.Single(g => g.Gcs.Number == 2).PayloadHfovDeg = 10;
        feed.Send();

        float Right(int gcs) => BinaryPrimitives.ReadSingleLittleEndian(
            Packets(link.Sent.Single(s => s.Gcs == gcs).Datagram).Single(p => p[0] == CigiMessage.ViewDefinitionId).AsSpan(20));
        Assert.Equal((30f, 5f), (Right(1), Right(2)));
    }

    [Fact]
    public async Task A_gcs_without_an_ig_gets_nothing()
    {
        var (e, rt, link, feed) = await Running(2);
        using var _ = e; await using var __ = rt; await using var ___ = feed;
        feed.Send();
        Assert.Equal(2, Assert.Single(link.Sent).Gcs);
    }

    [Fact]
    public async Task Camera_failure_and_pause_reach_only_the_right_ig_and_ending_removes_entities()
    {
        var (e, rt, link, feed) = await Running(1, 2);
        using var _ = e; await using var __ = rt; await using var ___ = feed;

        await rt.InjectAsync(2, MalfunctionKind.CameraFailure);
        await rt.PauseAsync();
        feed.Send();
        byte Flags(int gcs) => Packets(link.Sent.Last(s => s.Gcs == gcs).Datagram).Single(p => p[0] == CigiMessage.PayloadStateId)[2];
        Assert.Equal((2, 3), (Flags(1), Flags(2)));
        Assert.DoesNotContain(rt.Events, ev => ev.Kind == "effect-error");

        feed.Send(removing: true);
        Assert.All(Packets(link.Sent[^1].Datagram).Where(p => p[0] == CigiMessage.EntityControlId),
                   p => Assert.Equal((byte)CigiEntityState.Remove, p[4]));
    }
}
