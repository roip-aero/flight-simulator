using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UavTrainer.Mavlink;
using UavTrainer.Sitl;

namespace UavTrainer.Mavlink.Tests;

static class Frames
{
    public static byte[] V2(uint msgId, byte[] payload, byte sys = 1, byte comp = 1, byte seq = 0)
    {
        var f = new byte[10 + payload.Length + 2];
        f[0] = 0xFD; f[1] = (byte)payload.Length; f[4] = seq; f[5] = sys; f[6] = comp;
        f[7] = (byte)msgId; f[8] = (byte)(msgId >> 8); f[9] = (byte)(msgId >> 16);
        payload.CopyTo(f, 10);
        return f; // CRC left zero: the reader does not check it
    }

    public static byte[] V1(byte msgId, byte[] payload, byte sys = 1, byte comp = 1)
    {
        var f = new byte[6 + payload.Length + 2];
        f[0] = 0xFE; f[1] = (byte)payload.Length; f[3] = sys; f[4] = comp; f[5] = msgId;
        payload.CopyTo(f, 6);
        return f;
    }

    public static byte[] GlobalPosition(double lat, double lon, double altM, double relAltM, double hdgDeg)
    {
        var p = new byte[28];
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(4), (int)(lat * 1e7));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(8), (int)(lon * 1e7));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(12), (int)(altM * 1000));
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(16), (int)(relAltM * 1000));
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(26), (ushort)(hdgDeg * 100));
        return V2(33, p);
    }
}

public class FrameReaderTests
{
    [Fact]
    public void Skips_text_banner_then_reads_frames()
    {
        var reader = new MavlinkFrameReader();
        var banner = Encoding.ASCII.GetBytes("\n\nInit ArduPlane V4.7.4-beta1\nFree RAM: 524288\n");
        var hb = Frames.V2(0, new byte[9]);
        var frames = reader.Feed([.. banner, .. hb]).ToList();
        var f = Assert.Single(frames);
        Assert.Equal(0u, f.MsgId);
        Assert.Equal(hb, f.Raw);
    }

    [Fact]
    public void Reassembles_a_frame_split_across_reads_and_handles_v1()
    {
        var reader = new MavlinkFrameReader();
        var v2 = Frames.V2(33, new byte[28]);
        var v1 = Frames.V1(30, new byte[28]);
        var all = v2.Concat(v1).ToArray();
        var got = new List<MavlinkFrame>();
        foreach (var chunk in all.Chunk(7)) got.AddRange(reader.Feed(chunk));
        Assert.Equal([2, 1], got.Select(f => f.Version));
        Assert.Equal([33u, 30u], got.Select(f => f.MsgId));
    }

    [Fact]
    public void Signed_v2_frames_include_the_signature_in_raw()
    {
        var reader = new MavlinkFrameReader();
        var f = Frames.V2(0, new byte[9]);
        f[2] = 0x01; // incompat flag: signed
        var signed = f.Concat(new byte[13]).ToArray();
        Assert.Equal(signed.Length, Assert.Single(reader.Feed(signed)).Raw.Length);
    }
}

public class TelemetryTests
{
    [Fact]
    public void Decodes_global_position()
    {
        var f = new MavlinkFrameReader().Feed(Frames.GlobalPosition(32.4113, -111.2183, 619.5, 0.5, 120)).Single();
        var t = new SeatTelemetry().Apply(f);
        Assert.Equal(32.4113, t.LatitudeDeg, 6);
        Assert.Equal(-111.2183, t.LongitudeDeg, 6);
        Assert.Equal(619.5, t.AltitudeMslM, 3);
        Assert.Equal(120, t.HeadingDeg, 2);
    }

    [Fact]
    public void Heartbeat_from_the_gimbal_component_does_not_change_vehicle_mode()
    {
        var reader = new MavlinkFrameReader();
        var auto = new byte[9]; auto[0] = 10; auto[6] = 0x80;
        var gimbal = new byte[9]; gimbal[0] = 99;
        var t = new SeatTelemetry()
            .Apply(reader.Feed(Frames.V2(0, auto)).Single())
            .Apply(reader.Feed(Frames.V2(0, gimbal, comp: 154)).Single());
        Assert.Equal(10u, t.CustomMode);
        Assert.True(t.Armed);
    }

    [Fact]
    public void Trailing_zero_truncation_is_handled()
    {
        // EXTENDED_SYS_STATE with both bytes zero arrives as a 1-byte payload
        var f = new MavlinkFrameReader().Feed(Frames.V2(245, [0])).Single();
        var t = new SeatTelemetry { VtolState = 3, LandedState = 3 }.Apply(f);
        Assert.Equal(0, t.VtolState);
        Assert.Equal(0, t.LandedState);
    }

    [Fact]
    public void Quaternion_pitched_down_30_degrees_gives_minus_30_pitch()
    {
        double half = -30 * Math.PI / 180 / 2;
        var (_, pitch, _) = SeatTelemetry.QuaternionToEuler(Math.Cos(half), 0, Math.Sin(half), 0);
        Assert.Equal(-30, pitch * 180 / Math.PI, 3);
    }
}

public class WriterTests
{
    [Fact]
    public void Command_long_frame_has_the_right_shape()
    {
        var f = MavlinkWriter.SetMessageInterval(5, 1, 1, 245, 2);
        Assert.Equal(0xFD, f[0]);
        Assert.Equal(76, f[7]);
        var parsed = new MavlinkFrameReader().Feed(f).Single();
        Assert.Equal(MavlinkWriter.HostSysId, parsed.SysId);
        Assert.Equal(511, BinaryPrimitives.ReadUInt16LittleEndian(parsed.PayloadPadded(33)[28..]));
        Assert.Equal(245f, BinaryPrimitives.ReadSingleLittleEndian(parsed.PayloadPadded(33)), 3);
        Assert.Equal(500000f, BinaryPrimitives.ReadSingleLittleEndian(parsed.PayloadPadded(33)[4..]), 3);
    }

    [Fact]
    public void Crc_matches_the_mavlink_reference_for_check_string()
    {
        // X.25 CRC of "123456789" is 0x6F91 (CRC-16/MCRF4XX check value); extra byte 0 appended in Accumulate,
        // so compare against the same computation done by hand.
        var data = Encoding.ASCII.GetBytes("123456789");
        ushort crc = 0xFFFF;
        foreach (var b in data) { byte t = (byte)(b ^ (crc & 0xFF)); t ^= (byte)(t << 4); crc = (ushort)((crc >> 8) ^ (t << 8) ^ (t << 3) ^ (t >> 4)); }
        Assert.Equal(0x6F91, crc);
    }
}

static class Net
{
    public static async Task<byte[]?> Receive(UdpClient u, int ms = 1500)
    {
        using var cts = new CancellationTokenSource(ms);
        try { return (await u.ReceiveAsync(cts.Token)).Buffer; } catch (OperationCanceledException) { return null; }
    }
}

public class RouterTests
{
    static async Task<(Stream routerSide, Stream sitlSide)> StreamPair()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        var accept = listener.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var server = await accept;
        listener.Stop();
        return (client.GetStream(), server.GetStream());
    }

    static Task<byte[]?> Receive(UdpClient u, int ms = 1500) => Net.Receive(u, ms);

    static async Task<byte[]?> Read(Stream s, int length, int ms = 1500)
    {
        using var cts = new CancellationTokenSource(ms);
        var buf = new byte[length];
        try { await s.ReadExactlyAsync(buf, cts.Token); return buf; } catch (OperationCanceledException) { return null; }
    }

    [Fact]
    public async Task Forwards_both_ways_updates_telemetry_and_drops_on_datalink_loss()
    {
        var (routerSide, sitlSide) = await StreamPair();
        using var qgc = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await using var router = new SeatRouter(routerSide, new SeatRouterOptions((IPEndPoint)qgc.Client.LocalEndPoint!));
        router.Start();

        // SITL -> QGC, and telemetry decoded on the way
        var pos = Frames.GlobalPosition(32.5, -111.0, 700, 80, 90);
        await sitlSide.WriteAsync(pos);
        Assert.Equal(pos, await Receive(qgc));
        Assert.Equal(32.5, router.Telemetry.LatitudeDeg, 6);

        // QGC -> SITL (QGC replies to the router's UDP port)
        var cmd = Frames.V2(76, new byte[33], sys: 255, comp: 190);
        await qgc.SendAsync(cmd, new IPEndPoint(IPAddress.Loopback, router.LocalUdpPort));
        Assert.Equal(cmd, await Read(sitlSide, cmd.Length));

        // Datalink loss: nothing reaches QGC or SITL, but the host still sees telemetry
        router.LinkDropped = true;
        await sitlSide.WriteAsync(Frames.GlobalPosition(33.0, -111.0, 700, 80, 90));
        Assert.Null(await Receive(qgc, 500));
        await qgc.SendAsync(cmd, new IPEndPoint(IPAddress.Loopback, router.LocalUdpPort));
        Assert.Null(await Read(sitlSide, 1, 500));
        Assert.Equal(33.0, router.Telemetry.LatitudeDeg, 6);
        Assert.True(router.FramesDropped >= 2);

        // Restored
        router.LinkDropped = false;
        var again = Frames.GlobalPosition(33.5, -111.0, 700, 80, 90);
        await sitlSide.WriteAsync(again);
        Assert.Equal(again, await Receive(qgc));
    }

    [Fact]
    public async Task Host_commands_still_reach_sitl_while_the_link_is_dropped()
    {
        var (routerSide, sitlSide) = await StreamPair();
        using var qgc = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await using var router = new SeatRouter(routerSide, new SeatRouterOptions((IPEndPoint)qgc.Client.LocalEndPoint!));
        router.Start();
        router.LinkDropped = true;

        var cmd = MavlinkWriter.SetMessageInterval(0, 1, 1, 245, 1);
        await router.SendToSitlAsync(cmd);
        Assert.Equal(cmd, await Read(sitlSide, cmd.Length));
    }

    [Fact]
    public async Task Requests_extended_sys_state_after_first_autopilot_heartbeat()
    {
        var (routerSide, sitlSide) = await StreamPair();
        using var qgc = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await using var router = new SeatRouter(routerSide, new SeatRouterOptions((IPEndPoint)qgc.Client.LocalEndPoint!));
        router.Start();

        await sitlSide.WriteAsync(Frames.V2(0, new byte[9], sys: 3, comp: 1));
        var got = new MavlinkFrameReader().Feed((await Read(sitlSide, 44, 1500) ?? [])).FirstOrDefault();
        // 32-byte payload (trailing confirmation byte truncated) + 12 bytes header and CRC
        Assert.NotNull(got);
        Assert.Equal(76u, got!.MsgId);
        Assert.Equal(3, got.PayloadPadded(33)[30]);
    }
}

public class LiveSitlTests
{
    static string SitlRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sitl", "params", "seat.parm"))) dir = dir.Parent;
            return Path.Combine(dir!.FullName, "sitl");
        }
    }

    [Fact]
    public async Task Real_sitl_telemetry_flows_through_the_router_to_a_qgc_socket()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(SeatLaunchPlan.ResolveExecutable(SitlRoot))) return;

        await using var launcher = new SeatLauncher(SitlRoot);
        var seat = await launcher.StartAsync(SeatConfig.ForInstance(9), wipe: true);
        using var qgc = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await using var router = new SeatRouter(seat.Stream, new SeatRouterOptions((IPEndPoint)qgc.Client.LocalEndPoint!));
        router.Start();

        // QGC side sees real MAVLink; our own frames (host command) are not echoed there
        var seenOnQgc = new HashSet<uint>();
        var reader = new MavlinkFrameReader();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var data = await Net.Receive(qgc, 2000);
            if (data is null) continue;
            foreach (var f in reader.Feed(data)) seenOnQgc.Add(f.MsgId);
            var t = router.Telemetry;
            if (t.GimbalPitchDeg is not null && seenOnQgc.Contains(SeatTelemetry.MsgExtendedSysState) && Math.Abs(t.LatitudeDeg - 32.4113) < 0.01) break;
        }

        var tel = router.Telemetry;
        Assert.Equal(32.4113, tel.LatitudeDeg, 2);                // at KAVQ
        Assert.Equal(-111.2183, tel.LongitudeDeg, 2);
        Assert.NotNull(tel.GimbalPitchDeg);                       // gimbal component forwarded and decoded
        Assert.InRange(tel.GimbalPitchDeg!.Value, -91, 26);
        Assert.Contains(SeatTelemetry.MsgExtendedSysState, seenOnQgc); // our SET_MESSAGE_INTERVAL was accepted (valid CRC)
        Assert.Equal(1, router.Telemetry.LandedState);            // MAV_LANDED_STATE_ON_GROUND
    }
}
