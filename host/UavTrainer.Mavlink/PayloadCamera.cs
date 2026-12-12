using System.Buffers.Binary;

namespace UavTrainer.Mavlink;

/// <summary>What the payload shows. The values are the video stream ids QGC picks from, so they start at 1.</summary>
public enum PayloadSensor { Daylight = 1, IrWhiteHot = 2, IrBlackHot = 3 }

/// <summary>
/// The payload camera as QGC sees it: a MAVLink camera component on the UAV. SITL simulates the gimbal but no camera,
/// and without one QGC has no zoom control and no way to switch to IR. The host answers for it and the IG draws the result (docs/cigi.md).
/// </summary>
public sealed class PayloadCamera(TimeProvider? time = null)
{
    public const byte CompId = 100; // MAV_COMP_ID_CAMERA

    /// <summary>Horizontal field of view at zoom 0 and at zoom 100: about 22x.</summary>
    public const double WideHfovDeg = 60, TeleHfovDeg = 3;

    const double StepPct = 5, FullSpeedPctPerSecond = 25;

    const ushort CmdRequestMessage = 512, CmdRequestCameraInformation = 521, CmdRequestCameraSettings = 522,
                 CmdSetCameraZoom = 531, CmdVideoStart = 2502, CmdVideoStop = 2503, CmdRequestStreamInformation = 2504,
                 CmdRequestStreamStatus = 2505;
    const byte Accepted = 0, Denied = 2, Unsupported = 3; // MAV_RESULT
    const int ZoomStep = 0, ZoomContinuous = 1, ZoomRange = 2; // CAMERA_ZOOM_TYPE

    /// <summary>What the IG streams to QGC (G2), as told to QGC so the trainee need not set up its video.</summary>
    const ushort VideoPort = 5600, VideoWidth = 1280, VideoHeight = 720, VideoFps = 30;

    /// <summary>
    /// QGC's stream picker is the sensor switch. All three are the same video on the same port; picking one changes
    /// what the IG draws into it.
    /// </summary>
    static readonly string[] StreamNames = ["EO", "IR white hot", "IR black hot"];

    readonly TimeProvider _time = time ?? TimeProvider.System;
    readonly Lock _lock = new();
    double _zoomPct, _pctPerSecond; // as of _since; QGC starts and stops a zoom, the camera moves in between
    long _since;
    byte _seq;
    volatile PayloadSensor _sensor = PayloadSensor.Daylight;

    public PayloadSensor Sensor => _sensor;

    /// <summary>0 (wide) to 100 (tele).</summary>
    public double ZoomPct { get { lock (_lock) return CurrentZoom(); } }

    /// <summary>Equal zoom steps change the picture by equal factors, so zooming looks steady over the whole range.</summary>
    public double HfovDeg => WideHfovDeg * Math.Pow(TeleHfovDeg / WideHfovDeg, ZoomPct / 100);

    /// <summary>QGC looks for a camera when it first hears one, and drops it after 5 s of silence.</summary>
    public byte[] Heartbeat(byte sysId)
    {
        var p = new byte[9];
        p[4] = 30; // MAV_TYPE_CAMERA
        p[5] = 8;  // MAV_AUTOPILOT_INVALID: not a flight controller
        p[7] = 4;  // MAV_STATE_ACTIVE
        p[8] = 3;  // MAVLink version
        return Frame(sysId, GcsTelemetry.MsgHeartbeat, 50, p);
    }

    /// <summary>
    /// The replies to a frame from QGC, or null if it is not a command for this camera and belongs to SITL.
    /// </summary>
    /// <param name="sysId">The UAV's system id, which the camera shares.</param>
    public IReadOnlyList<byte[]>? Answer(MavlinkFrame frame, byte sysId)
    {
        if (frame.MsgId != MavlinkWriter.CommandLongId) return null;
        var p = frame.PayloadPadded(33);
        if (p[30] != sysId || p[31] != CompId) return null;

        var command = BinaryPrimitives.ReadUInt16LittleEndian(p[28..]);
        float param1 = BinaryPrimitives.ReadSingleLittleEndian(p), param2 = BinaryPrimitives.ReadSingleLittleEndian(p[4..]);
        byte[] Ack(byte result) => CommandAck(sysId, command, result, frame.SysId, frame.CompId);

        // Stream id 0 asks for all of them.
        IReadOnlyList<byte[]> Streams(float id, Func<byte, int, byte[]> message) =>
            id == 0 ? [Ack(Accepted), .. Enumerable.Range(1, StreamNames.Length).Select(i => message(sysId, i))]
            : IsStream(id) ? [Ack(Accepted), message(sysId, (int)id)]
            : [Ack(Denied)];

        return command switch
        {
            CmdRequestMessage when param1 == InformationId => [Ack(Accepted), Information(sysId)],
            CmdRequestMessage when param1 == StreamInformationId => Streams(param2, StreamInformation),
            CmdRequestMessage when param1 == StreamStatusId => Streams(param2, StreamStatus),
            CmdRequestStreamInformation => Streams(param1, StreamInformation),
            CmdRequestStreamStatus => Streams(param1, StreamStatus),
            CmdVideoStart => [Ack(Select(param1))],
            CmdVideoStop => [Ack(Accepted)], // QGC stops the old stream before starting the new one; the video runs on
            CmdRequestMessage when param1 == SettingsId => [Ack(Accepted), Settings(sysId)],
            CmdRequestCameraInformation => [Ack(Accepted), Information(sysId)],
            CmdRequestCameraSettings => [Ack(Accepted), Settings(sysId)],
            CmdSetCameraZoom => Zoom(param1, param2) is var result && result == Accepted
                ? [Ack(result), Settings(sysId)] // the command requires a CAMERA_SETTINGS in return
                : [Ack(result)],
            _ => [Ack(Unsupported)], // no storage, photos or recording
        };
    }

    static bool IsStream(float id) => id >= 1 && id <= StreamNames.Length && id == (int)id;

    byte Select(float stream)
    {
        if (stream == 0) return Accepted; // "all streams": nothing to choose
        if (!IsStream(stream)) return Denied;
        _sensor = (PayloadSensor)(int)stream;
        return Accepted;
    }

    byte Zoom(float type, float value)
    {
        if (!float.IsFinite(value)) return Denied;
        lock (_lock)
        {
            var now = CurrentZoom();
            switch ((int)type)
            {
                case ZoomStep: (_zoomPct, _pctPerSecond) = (now + Math.Sign(value) * StepPct, 0); break;
                case ZoomContinuous: (_zoomPct, _pctPerSecond) = (now, Math.Clamp(value, -1, 1) * FullSpeedPctPerSecond); break;
                case ZoomRange: (_zoomPct, _pctPerSecond) = (value, 0); break;
                default: return Unsupported;
            }
            _zoomPct = Math.Clamp(_zoomPct, 0, 100);
            _since = _time.GetTimestamp();
            return Accepted;
        }
    }

    double CurrentZoom() => _pctPerSecond == 0
        ? _zoomPct
        : Math.Clamp(_zoomPct + _pctPerSecond * _time.GetElapsedTime(_since).TotalSeconds, 0, 100);

    const uint InformationId = 259, SettingsId = 260, StreamInformationId = 269, StreamStatusId = 270, CommandAckId = 77;

    byte[] Information(byte sysId)
    {
        // QGC asks for this once, when it meets the camera, and then shows the first stream as picked. Follow it, or
        // a QGC that reconnects would say EO over an IR picture.
        _sensor = PayloadSensor.Daylight;
        var p = new byte[237];
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(20), 64 | 256); // CAMERA_CAP_FLAGS: HAS_BASIC_ZOOM and HAS_VIDEO_STREAM
        "UAV Trainer"u8.CopyTo(p.AsSpan(30));
        "Payload"u8.CopyTo(p.AsSpan(62));
        return Frame(sysId, InformationId, 92, p);
    }

    byte[] Settings(byte sysId)
    {
        var p = new byte[14];
        p[4] = 1; // CAMERA_MODE_VIDEO
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(5), (float)ZoomPct);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(9), float.NaN); // focus is not reported
        return Frame(sysId, SettingsId, 146, p);
    }

    // Both messages open with the same stream description.
    byte[] Stream(int length, int id)
    {
        var p = new byte[length];
        BinaryPrimitives.WriteSingleLittleEndian(p, VideoFps);
        // RUNNING on the picked one. Not THERMAL on the others: QGC leaves thermal streams out of its picker.
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(8), (ushort)(id == (int)_sensor ? 1 : 0));
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(10), VideoWidth);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(12), VideoHeight);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(16), (ushort)Math.Round(HfovDeg));
        p[18] = (byte)id;
        return p;
    }

    byte[] StreamInformation(byte sysId, int id)
    {
        var p = Stream(217, id);
        p[19] = (byte)StreamNames.Length;
        p[20] = 1; // VIDEO_STREAM_TYPE_RTPUDP, whose address is just the port
        System.Text.Encoding.ASCII.GetBytes(StreamNames[id - 1], p.AsSpan(21, 32));
        System.Text.Encoding.ASCII.GetBytes(VideoPort.ToString(), p.AsSpan(53, 160));
        p[213] = 1; // VIDEO_STREAM_ENCODING_H264
        return Frame(sysId, StreamInformationId, 109, p);
    }

    byte[] StreamStatus(byte sysId, int id) => Frame(sysId, StreamStatusId, 59, Stream(19, id));

    byte[] CommandAck(byte sysId, ushort command, byte result, byte toSys, byte toComp)
    {
        var p = new byte[10];
        BinaryPrimitives.WriteUInt16LittleEndian(p, command);
        p[2] = result;
        p[8] = toSys;
        p[9] = toComp;
        return Frame(sysId, CommandAckId, 143, p);
    }

    // Heartbeats and answers come from different threads.
    byte[] Frame(byte sysId, uint msgId, byte crcExtra, byte[] payload)
    {
        lock (_lock) return MavlinkWriter.Frame(_seq++, msgId, crcExtra, payload, sysId, CompId);
    }
}
