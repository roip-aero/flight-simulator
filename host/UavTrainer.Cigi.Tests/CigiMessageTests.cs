using System.Buffers.Binary;
using UavTrainer.Cigi;

namespace UavTrainer.Cigi.Tests;

public class CigiMessageTests
{
    static float F32(byte[] p, int at) => BinaryPrimitives.ReadSingleLittleEndian(p.AsSpan(at));
    static double F64(byte[] p, int at) => BinaryPrimitives.ReadDoubleLittleEndian(p.AsSpan(at));
    static ushort U16(byte[] p, int at) => BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(at));

    /// <summary>The packet after IG Control.</summary>
    static byte[] Body(Action<CigiMessage> write)
    {
        var m = new CigiMessage(7);
        write(m);
        return m.ToArray()[24..];
    }

    [Fact]
    public void Ig_control_opens_every_message()
    {
        var b = new CigiMessage(0x01020304).ToArray();
        Assert.Equal([1, 24, 3, 0, 0x31, 0, 0x00, 0x80, 4, 3, 2, 1], b[..12]);
        Assert.Equal(24, b.Length);
    }

    [Fact]
    public void Entity_control_places_each_field()
    {
        var p = Body(m => m.Entity(101, 10, CigiEntityState.Active, 32.4, -111.2, 619, 370, 5, -10));
        Assert.Equal(48, p.Length);
        Assert.Equal([2, 48, 101, 0, 1, 0, 255, 0, 10, 0, 0, 0], p[..12]);
        Assert.Equal((-10f, 5f, 10f), (F32(p, 12), F32(p, 16), F32(p, 20)));
        Assert.Equal((32.4, -111.2, 619), (F64(p, 24), F64(p, 32), F64(p, 40)));
    }

    [Fact]
    public void View_control_attaches_to_the_uav_with_every_offset_valid()
    {
        var p = Body(m => m.View(0, 2, 1, -30, 45, forwardM: 0.5));
        Assert.Equal((32, 16, 0x3F), (p.Length, p[0], p[5]));
        Assert.Equal(2, U16(p, 6));
        Assert.Equal((0.5f, 1f, -30f, 45f), (F32(p, 8), F32(p, 20), F32(p, 24), F32(p, 28)));
    }

    [Fact]
    public void View_definition_is_symmetric_and_follows_the_aspect()
    {
        var p = Body(m => m.ViewFov(0, 60, 16.0 / 9));
        Assert.Equal((32, 21, 0x3C), (p.Length, p[0], p[5]));
        Assert.Equal((-30f, 30f), (F32(p, 16), F32(p, 20)));
        Assert.Equal(17.99, F32(p, 24), 2);   // 60 degrees wide at 16:9 is 36 high
        Assert.Equal(-F32(p, 24), F32(p, 28));
    }

    [Fact]
    public void Celestial_control_packs_time_and_date()
    {
        var p = Body(m => m.Celestial(new DateTime(2026, 10, 15, 17, 5, 0, DateTimeKind.Utc)));
        Assert.Equal((16, 9, 17, 5, 0x1F), (p.Length, p[0], p[2], p[3], p[4]));
        Assert.Equal(10_152_026u, BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8)));
    }

    [Fact]
    public void Atmosphere_carries_visibility_and_wind()
    {
        var p = Body(m => m.Atmosphere(2000, 8, 270));
        Assert.Equal((32, 10, 1), (p.Length, p[0], p[2]));
        Assert.Equal((2000f, 8f, 270f), (F32(p, 8), F32(p, 12), F32(p, 20)));
    }

    [Fact]
    public void Weather_layer_packs_type_coverage_and_height()
    {
        var p = Body(m => m.Layer(CigiLayer.CloudLayer1, true, 7, 40, 3000, 500, 20000));
        Assert.Equal((56, 12, 1, 0x71), (p.Length, p[0], p[4], p[6]));
        Assert.Equal((40f, 3000f, 500f), (F32(p, 20), F32(p, 24), F32(p, 28)));
    }

    [Fact]
    public void Payload_state_is_a_user_defined_packet()
    {
        Assert.Equal([201, 8, 3, 2, 0, 0, 0, 0], Body(m => m.PayloadState(cameraFailed: true, paused: true, CigiSensor.IrBlackHot)));
    }

    /// <summary>
    /// ig/tests decodes the same file, so the encoder and the IG's decoder cannot drift apart. After a deliberate
    /// layout change, replace ig/tests/class-frame.bin with the class-frame.actual.bin this leaves in the output folder.
    /// </summary>
    [Fact]
    public void The_ig_test_frame_is_current()
    {
        var m = new CigiMessage(7);
        m.Entity(1, 1, CigiEntityState.Active, 32.4, -111.2, 919, 90, 5, -10);
        m.Entity(101, 10, CigiEntityState.Active, 32.41, -111.21, 619, 180, 0, 0);
        m.Entity(102, 12, CigiEntityState.Remove, 32.42, -111.22, 620, 0, 0, 0);
        m.View(0, 1, 1, -30, 45, forwardM: 0.5, rightM: 0.25, downM: 0.125);
        m.ViewFov(0, 20, 16.0 / 9);
        m.Celestial(new DateTime(2026, 10, 15, 17, 5, 0, DateTimeKind.Utc));
        m.Atmosphere(2000, 8, 270);
        m.Layer(CigiLayer.CloudLayer1, true, 7, 40, 3000, 500, 20000);
        m.Layer(CigiLayer.Rain, false, 0, 100, 0, 3000, 20000);
        m.PayloadState(cameraFailed: true, paused: false, CigiSensor.IrBlackHot);

        var actual = m.ToArray();
        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "class-frame.actual.bin"), actual);
        Assert.Equal(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "class-frame.bin")), actual);
    }
}

public class GimbalAnglesTests
{
    static void Near((double, double, double) expected, (double RollDeg, double PitchDeg, double YawDeg) actual)
    {
        Assert.Equal(expected.Item1, actual.RollDeg, 6);
        Assert.Equal(expected.Item2, actual.PitchDeg, 6);
        Assert.Equal(expected.Item3, actual.YawDeg, 6);
    }

    [Fact]
    public void A_level_aircraft_changes_nothing() => Near((0, -30, 45), GimbalAngles.ToBody(0, 0, 0, -30, 45));

    [Fact]
    public void Aircraft_pitch_is_taken_out_when_looking_forward() => Near((0, -40, 0), GimbalAngles.ToBody(0, 10, 0, -30, 0));

    [Fact]
    public void A_bank_tilts_a_forward_looking_camera_back() => Near((-20, 0, 0), GimbalAngles.ToBody(20, 0, 0, 0, 0));

    [Fact]
    public void A_bank_becomes_pitch_when_looking_out_the_side() => Near((0, 20, 90), GimbalAngles.ToBody(20, 0, 0, 0, 90));
}
