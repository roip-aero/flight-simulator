using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using UavTrainer.Mavlink;

namespace UavTrainer.Mavlink.Tests;

public class PayloadCameraTests
{
    const ushort RequestMessage = 512, SetZoom = 531;
    const float Step = 0, Continuous = 1, Range = 2;

    sealed class ManualTime : TimeProvider
    {
        long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(double seconds) => _ticks += (long)(seconds * TimeSpan.TicksPerSecond);
    }

    static byte[] Command(ushort command, float p1, float p2 = 0, byte comp = PayloadCamera.CompId, byte sys = 10)
    {
        var p = new byte[33];
        BinaryPrimitives.WriteSingleLittleEndian(p, p1);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(4), p2);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(28), command);
        p[30] = sys;
        p[31] = comp;
        return Frames.V2(76, p, sys: 255, comp: 190);
    }

    static MavlinkFrame Parse(byte[] raw) => new MavlinkFrameReader().Feed(raw).Single();

    static List<MavlinkFrame>? Send(PayloadCamera camera, byte[] raw) => camera.Answer(Parse(raw), 10)?.Select(Parse).ToList();

    static byte Result(MavlinkFrame ack)
    {
        Assert.Equal(77u, ack.MsgId);
        return ack.PayloadPadded(10)[2];
    }

    [Fact]
    public void Tells_qgc_it_is_a_camera_with_zoom()
    {
        var replies = Send(new PayloadCamera(), Command(RequestMessage, 259))!;
        Assert.Equal([77u, 259u], replies.Select(r => r.MsgId));
        Assert.All(replies, r => Assert.Equal((10, 100), (r.SysId, r.CompId)));
        Assert.Equal(0, Result(replies[0]));
        Assert.Equal([255, 190], replies[0].PayloadPadded(10)[8..10].ToArray()); // addressed to the QGC that asked
        Assert.Equal(64u, BinaryPrimitives.ReadUInt32LittleEndian(replies[1].PayloadPadded(237)[20..]));
    }

    [Fact]
    public void Range_zoom_is_clamped_confirmed_and_narrows_the_view()
    {
        var camera = new PayloadCamera();
        Assert.Equal(60, camera.HfovDeg, 6);

        var replies = Send(camera, Command(SetZoom, Range, 50))!;
        Assert.Equal([77u, 260u], replies.Select(r => r.MsgId));
        Assert.Equal(50f, BinaryPrimitives.ReadSingleLittleEndian(replies[1].PayloadPadded(14)[5..]));
        Assert.Equal(Math.Sqrt(60 * 3), camera.HfovDeg, 6); // halfway is the same factor from either end

        Send(camera, Command(SetZoom, Range, 250));
        Assert.Equal(3, camera.HfovDeg, 6);
    }

    [Fact]
    public void Continuous_zoom_runs_until_stopped()
    {
        var time = new ManualTime();
        var camera = new PayloadCamera(time);
        Send(camera, Command(SetZoom, Continuous, 1));
        time.Advance(2);
        Assert.Equal(50, camera.ZoomPct, 6);
        Send(camera, Command(SetZoom, Continuous, 0));
        time.Advance(5);
        Assert.Equal(50, camera.ZoomPct, 6);
        Send(camera, Command(SetZoom, Continuous, -1));
        time.Advance(60);
        Assert.Equal(0, camera.ZoomPct, 6);
    }

    [Fact]
    public void A_step_in_and_out_returns_to_the_start()
    {
        var camera = new PayloadCamera();
        Send(camera, Command(SetZoom, Range, 40));
        Send(camera, Command(SetZoom, Step, 1));
        Assert.Equal(45, camera.ZoomPct, 6);
        Send(camera, Command(SetZoom, Step, -1));
        Assert.Equal(40, camera.ZoomPct, 6);
    }

    [Fact]
    public void Refuses_what_it_cannot_do_without_changing_the_zoom()
    {
        var camera = new PayloadCamera();
        Assert.Equal(3, Result(Assert.Single(Send(camera, Command(RequestMessage, 261))!))); // no storage
        Assert.Equal(3, Result(Assert.Single(Send(camera, Command(SetZoom, 3, 50))!)));      // focal length
        Assert.Equal(2, Result(Assert.Single(Send(camera, Command(SetZoom, Range, float.NaN))!)));
        Assert.Equal(0, camera.ZoomPct);
    }

    [Fact]
    public void Leaves_everything_else_to_sitl()
    {
        var camera = new PayloadCamera();
        Assert.Null(Send(camera, Command(SetZoom, Range, 50, comp: 1)));
        Assert.Null(Send(camera, Command(SetZoom, Range, 50, sys: 11)));
        Assert.Null(Send(camera, Frames.V2(0, new byte[9], sys: 255, comp: 190)));
        Assert.Equal(0, camera.ZoomPct);
    }

    [Fact]
    public async Task The_router_presents_the_camera_to_qgc_and_datalink_loss_hides_it()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var server = await listener.AcceptTcpClientAsync();
        listener.Stop();
        var sitl = server.GetStream();
        using var qgc = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await using var router = new GcsRouter(client.GetStream(), new GcsRouterOptions((IPEndPoint)qgc.Client.LocalEndPoint!));
        router.Start();
        var routerPort = new IPEndPoint(IPAddress.Loopback, router.LocalUdpPort);

        // The camera's heartbeat follows the autopilot's, with the same system id
        await sitl.WriteAsync(Frames.V2(0, new byte[9], sys: 10));
        Assert.Equal(1, Parse((await Net.Receive(qgc))!).CompId);
        var heartbeat = Parse((await Net.Receive(qgc))!);
        Assert.Equal((10, 100, 30), (heartbeat.SysId, heartbeat.CompId, heartbeat.PayloadPadded(9)[4]));

        await qgc.SendAsync(Command(SetZoom, Range, 100), routerPort);
        Assert.Equal(0, Result(Parse((await Net.Receive(qgc))!)));
        Assert.Equal(260u, Parse((await Net.Receive(qgc))!).MsgId);
        Assert.Equal(3, router.Camera.HfovDeg, 6);

        router.LinkDropped = true;
        await qgc.SendAsync(Command(SetZoom, Range, 0), routerPort);
        await sitl.WriteAsync(Frames.V2(0, new byte[9], sys: 10));
        Assert.Null(await Net.Receive(qgc, 500));
        Assert.Equal(3, router.Camera.HfovDeg, 6);
    }
}
