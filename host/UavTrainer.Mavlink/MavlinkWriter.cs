using System.Buffers.Binary;

namespace UavTrainer.Mavlink;

/// <summary>Builds the few MAVLink v2 frames the host itself originates.</summary>
public static class MavlinkWriter
{
    public const uint CommandLongId = 76;
    const byte CommandLongCrcExtra = 152;

    public const ushort CmdSetMessageInterval = 511;
    public const uint ExtendedSysStateId = 245;

    // The host is not a GCS heartbeat source: SITL's FS_GCS failsafe must see only the trainee's QGC.
    public const byte HostSysId = 254;
    public const byte HostCompId = 190;

    public static byte[] CommandLong(byte seq, byte targetSys, byte targetComp, ushort command, params float[] p)
    {
        var payload = new byte[33];
        for (int i = 0; i < 7; i++)
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(i * 4), i < p.Length ? p[i] : 0f);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(28), command);
        payload[30] = targetSys;
        payload[31] = targetComp;
        payload[32] = 0; // confirmation
        return Frame(seq, CommandLongId, CommandLongCrcExtra, payload);
    }

    /// <summary>MAV_CMD_SET_MESSAGE_INTERVAL: ask the autopilot to stream <paramref name="messageId"/> at the given rate.</summary>
    public static byte[] SetMessageInterval(byte seq, byte targetSys, byte targetComp, uint messageId, double hz) =>
        CommandLong(seq, targetSys, targetComp, CmdSetMessageInterval, messageId, (float)(1_000_000.0 / hz));


    public const uint ParamSetId = 23, ParamValueId = 22;
    const byte ParamSetCrcExtra = 168;

    /// <summary>PARAM_SET for a float parameter (ArduPilot takes every param as a float on the wire, type REAL32).</summary>
    public static byte[] ParamSet(byte seq, byte targetSys, byte targetComp, string name, float value)
    {
        if (name.Length is 0 or > 16) throw new ArgumentException("Parameter name must be 1..16 characters.", nameof(name));
        var payload = new byte[23];
        BinaryPrimitives.WriteSingleLittleEndian(payload, value);
        payload[4] = targetSys;
        payload[5] = targetComp;
        System.Text.Encoding.ASCII.GetBytes(name, payload.AsSpan(6, 16));
        payload[22] = 9; // MAV_PARAM_TYPE_REAL32
        return Frame(seq, ParamSetId, ParamSetCrcExtra, payload);
    }

    public const uint ParamRequestReadId = 20;
    const byte ParamRequestReadCrcExtra = 214;

    /// <summary>PARAM_REQUEST_READ by name (index -1); SITL answers with PARAM_VALUE.</summary>
    public static byte[] ParamRequestRead(byte seq, byte targetSys, byte targetComp, string name)
    {
        if (name.Length is 0 or > 16) throw new ArgumentException("Parameter name must be 1..16 characters.", nameof(name));
        var payload = new byte[20];
        BinaryPrimitives.WriteInt16LittleEndian(payload, -1);
        payload[2] = targetSys;
        payload[3] = targetComp;
        System.Text.Encoding.ASCII.GetBytes(name, payload.AsSpan(4, 16));
        return Frame(seq, ParamRequestReadId, ParamRequestReadCrcExtra, payload);
    }

    internal static byte[] Frame(byte seq, uint msgId, byte crcExtra, byte[] fullPayload, byte sysId = HostSysId, byte compId = HostCompId)
    {
        // v2 truncates trailing zero bytes (keeping at least one).
        int len = fullPayload.Length;
        while (len > 1 && fullPayload[len - 1] == 0) len--;

        var f = new byte[10 + len + 2];
        f[0] = 0xFD; f[1] = (byte)len; f[2] = 0; f[3] = 0; f[4] = seq;
        f[5] = sysId; f[6] = compId;
        f[7] = (byte)msgId; f[8] = (byte)(msgId >> 8); f[9] = (byte)(msgId >> 16);
        fullPayload.AsSpan(0, len).CopyTo(f.AsSpan(10));
        ushort crc = Crc.Accumulate(f.AsSpan(1, 9 + len), crcExtra);
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(10 + len), crc);
        return f;
    }
}

/// <summary>MAVLink CRC-16/MCRF4XX with the per-message extra byte.</summary>
public static class Crc
{
    public static ushort Accumulate(ReadOnlySpan<byte> data, byte extra)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data) crc = Step(crc, b);
        return Step(crc, extra);
    }

    static ushort Step(ushort crc, byte b)
    {
        byte tmp = (byte)(b ^ (crc & 0xFF));
        tmp ^= (byte)(tmp << 4);
        return (ushort)((crc >> 8) ^ (tmp << 8) ^ (tmp << 3) ^ (tmp >> 4));
    }
}
