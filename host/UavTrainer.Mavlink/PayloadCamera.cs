using System.Buffers.Binary;

namespace UavTrainer.Mavlink;

/// <summary>
/// The payload camera as QGC sees it: a MAVLink camera component on the UAV. SITL simulates the gimbal but no camera,
/// and without one QGC has no zoom control. The host answers for it and the IG draws the result (docs/cigi.md).
/// </summary>
public sealed class PayloadCamera(TimeProvider? time = null)
{
    public const byte CompId = 100; // MAV_COMP_ID_CAMERA

    /// <summary>Horizontal field of view at zoom 0 and at zoom 100: about 22x.</summary>
    public const double WideHfovDeg = 60, TeleHfovDeg = 3;

    const double StepPct = 5, FullSpeedPctPerSecond = 25;

    const ushort CmdRequestMessage = 512, CmdRequestCameraInformation = 521, CmdRequestCameraSettings = 522,
                 CmdSetCameraZoom = 531;
    const byte Accepted = 0, Denied = 2, Unsupported = 3; // MAV_RESULT
    const int ZoomStep = 0, ZoomContinuous = 1, ZoomRange = 2; // CAMERA_ZOOM_TYPE

    readonly TimeProvider _time = time ?? TimeProvider.System;
    readonly Lock _lock = new();
    double _zoomPct, _pctPerSecond; // as of _since; QGC starts and stops a zoom, the camera moves in between
    long _since;
    byte _seq;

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

        return command switch
        {
            CmdRequestMessage when param1 == InformationId => [Ack(Accepted), Information(sysId)],
            CmdRequestMessage when param1 == SettingsId => [Ack(Accepted), Settings(sysId)],
            CmdRequestCameraInformation => [Ack(Accepted), Information(sysId)],
            CmdRequestCameraSettings => [Ack(Accepted), Settings(sysId)],
            CmdSetCameraZoom => Zoom(param1, param2) is var result && result == Accepted
                ? [Ack(result), Settings(sysId)] // the command requires a CAMERA_SETTINGS in return
                : [Ack(result)],
            _ => [Ack(Unsupported)], // no storage, photos or recording
        };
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

    const uint InformationId = 259, SettingsId = 260, CommandAckId = 77;

    byte[] Information(byte sysId)
    {
        var p = new byte[237];
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(20), 64); // CAMERA_CAP_FLAGS_HAS_BASIC_ZOOM, nothing else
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
