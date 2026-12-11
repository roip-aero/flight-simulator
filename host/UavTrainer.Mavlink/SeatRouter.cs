using System.Net;
using System.Net.Sockets;

namespace UavTrainer.Mavlink;

public sealed record SeatRouterOptions(IPEndPoint Qgc, int LocalUdpPort = 0, double ExtendedSysStateHz = 2);

/// <summary>
/// Per-seat MAVLink router: SITL (stream) &lt;-&gt; host &lt;-&gt; trainee's QGC (UDP).
/// Forwards frames byte for byte, decodes telemetry for the host, can drop the QGC link to simulate datalink loss,
/// and lets the host send its own commands to SITL.
/// </summary>
public sealed class SeatRouter : IAsyncDisposable
{
    readonly Stream _sitl;
    readonly SeatRouterOptions _options;
    readonly UdpClient _udp;
    readonly SemaphoreSlim _sitlWrite = new(1, 1);
    readonly CancellationTokenSource _cts = new();
    readonly MavlinkFrameReader _sitlReader = new();
    readonly MavlinkFrameReader _qgcReader = new();
    Task[] _loops = [];
    IPEndPoint _qgc;
    byte _hostSeq;
    bool _intervalRequested;
    volatile bool _linkDropped;

    public SeatRouter(Stream sitl, SeatRouterOptions options)
    {
        _sitl = sitl;
        _options = options;
        _qgc = options.Qgc;
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, options.LocalUdpPort));
    }

    public SeatTelemetry Telemetry { get; private set; } = new();
    public event Action<SeatTelemetry>? TelemetryChanged;
    public int LocalUdpPort => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;

    /// <summary>Datalink loss: while set, no frame passes either way between SITL and QGC. Host telemetry keeps flowing.</summary>
    public bool LinkDropped { get => _linkDropped; set => _linkDropped = value; }

    public long FramesFromSitl { get; private set; }
    public long FramesDropped { get; private set; }

    public void Start() => _loops = [Task.Run(() => SitlLoop(_cts.Token)), Task.Run(() => QgcLoop(_cts.Token))];

    /// <summary>Host-originated frame to SITL (commands, parameters). Not affected by <see cref="LinkDropped"/>.</summary>
    public async Task SendToSitlAsync(byte[] frame, CancellationToken ct = default)
    {
        await _sitlWrite.WaitAsync(ct);
        try { await _sitl.WriteAsync(frame, ct); await _sitl.FlushAsync(ct); }
        finally { _sitlWrite.Release(); }
    }

    public byte NextHostSeq() => _hostSeq++;

    async Task SitlLoop(CancellationToken ct)
    {
        var buf = new byte[4096];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await _sitl.ReadAsync(buf, ct);
                if (n == 0) break;
                foreach (var frame in _sitlReader.Feed(buf.AsSpan(0, n)))
                {
                    FramesFromSitl++;
                    Observe(frame);
                    if (_linkDropped) { FramesDropped++; continue; }
                    await _udp.SendAsync(frame.Raw, _qgc, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    async Task QgcLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var r = await _udp.ReceiveAsync(ct);
                _qgc = r.RemoteEndPoint; // QGC replies from its own source port; follow it
                foreach (var frame in _qgcReader.Feed(r.Buffer))
                {
                    if (_linkDropped) { FramesDropped++; continue; }
                    await SendToSitlAsync(frame.Raw, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    void Observe(MavlinkFrame frame)
    {
        var updated = Telemetry.Apply(frame);
        if (!ReferenceEquals(updated, Telemetry))
        {
            Telemetry = updated;
            TelemetryChanged?.Invoke(updated);
        }

        // First autopilot heartbeat tells us its ids; EXTENDED_SYS_STATE is not in any default stream.
        if (!_intervalRequested && frame.MsgId == SeatTelemetry.MsgHeartbeat && frame.CompId == 1)
        {
            _intervalRequested = true;
            var req = MavlinkWriter.SetMessageInterval(NextHostSeq(), frame.SysId, frame.CompId,
                                                       MavlinkWriter.ExtendedSysStateId, _options.ExtendedSysStateHz);
            _ = SendToSitlAsync(req);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _udp.Dispose();
        try { await Task.WhenAll(_loops); } catch { }
        _cts.Dispose();
    }
}
