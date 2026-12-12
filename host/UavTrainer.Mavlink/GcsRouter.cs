using System.Net;
using System.Net.Sockets;

namespace UavTrainer.Mavlink;

public sealed record GcsRouterOptions(IPEndPoint Qgc, int LocalUdpPort = 0, double ExtendedSysStateHz = 2);

/// <summary>
/// Per-GCS MAVLink router: SITL (stream) &lt;-&gt; host &lt;-&gt; trainee's QGC (UDP).
/// Forwards frames byte for byte, decodes telemetry for the host, can drop the QGC link to simulate datalink loss,
/// and lets the host send its own commands to SITL. Answers QGC itself for the payload camera, which SITL has none of.
/// </summary>
public sealed class GcsRouter : IAsyncDisposable
{
    readonly Stream _sitl;
    readonly GcsRouterOptions _options;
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

    public GcsRouter(Stream sitl, GcsRouterOptions options)
    {
        _sitl = sitl;
        _options = options;
        _qgc = options.Qgc;
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, options.LocalUdpPort));
    }

    public GcsTelemetry Telemetry { get; private set; } = new();
    public PayloadCamera Camera { get; } = new();
    public event Action<GcsTelemetry>? TelemetryChanged;
    /// <summary>Last value SITL reported for each parameter (from PARAM_VALUE), by name.</summary>
    public IReadOnlyDictionary<string, float> Params => _params;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, float> _params = new();
    byte _sitlSys = 1;

    /// <summary>
    /// Sets a SITL parameter and waits for SITL to echo the new value back (PARAM_VALUE), retrying a few times.
    /// Returns false if SITL never confirmed it.
    /// </summary>
    public async Task<bool> SetParamAsync(string name, float value, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(3));
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await SendToSitlAsync(MavlinkWriter.ParamSet(NextHostSeq(), _sitlSys, 1, name, value), ct);
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(50, ct);
                if (_params.TryGetValue(name, out var v) && v == value) return true;
            }
        }
        return false;
    }

    /// <summary>Reads a parameter from SITL, or null if SITL never answered (unknown name, or not ready).</summary>
    public async Task<float?> GetParamAsync(string name, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        _params.TryRemove(name, out _);
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(3));
        while (DateTime.UtcNow < deadline)
        {
            await SendToSitlAsync(MavlinkWriter.ParamRequestRead(NextHostSeq(), _sitlSys, 1, name), ct);
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(50, ct);
                if (_params.TryGetValue(name, out var v)) return v;
            }
        }
        return null;
    }

    /// <summary>True once the autopilot's first heartbeat arrived, so SITL is up and its system id is known.</summary>
    public bool AutopilotSeen => _intervalRequested;

    /// <summary>The autopilot's MAVLink system id, as observed.</summary>
    public byte SitlSystemId => _sitlSys;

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
                    // Riding on the autopilot's heartbeat keeps the camera in step with it: both stop when SITL is frozen.
                    if (frame.MsgId == GcsTelemetry.MsgHeartbeat && frame.CompId == 1)
                        await _udp.SendAsync(Camera.Heartbeat(frame.SysId), _qgc, ct);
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
                    if (Camera.Answer(frame, _sitlSys) is { } replies)
                        foreach (var reply in replies) await _udp.SendAsync(reply, _qgc, ct);
                    else await SendToSitlAsync(frame.Raw, ct);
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
        if (frame.MsgId == MavlinkWriter.ParamValueId && frame.Payload.Length >= 8)
        {
            // PARAM_VALUE wire order: value f32, count u16, index u16, param_id char[16], type u8
            var p = frame.PayloadPadded(25);
            var id = System.Text.Encoding.ASCII.GetString(p.Slice(8, 16)).TrimEnd('\0');
            _params[id] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(p);
        }
        if (frame.CompId == 1) _sitlSys = frame.SysId;

        var updated = Telemetry.Apply(frame);
        if (!ReferenceEquals(updated, Telemetry))
        {
            Telemetry = updated;
            TelemetryChanged?.Invoke(updated);
        }

        // First autopilot heartbeat tells us its ids; EXTENDED_SYS_STATE is not in any default stream.
        if (!_intervalRequested && frame.MsgId == GcsTelemetry.MsgHeartbeat && frame.CompId == 1)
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
