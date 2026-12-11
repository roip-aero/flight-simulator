namespace UavTrainer.Mavlink;

/// <summary>One MAVLink v1 or v2 frame. <see cref="Raw"/> is the exact bytes as received, forwarded untouched.</summary>
public sealed record MavlinkFrame(int Version, byte Seq, byte SysId, byte CompId, uint MsgId, byte[] Payload, byte[] Raw)
{
    /// <summary>v2 drops trailing zero bytes from the payload; read fields through this so they come back as zeros.</summary>
    public ReadOnlySpan<byte> PayloadPadded(int length)
    {
        if (Payload.Length >= length) return Payload;
        var padded = new byte[length];
        Payload.CopyTo(padded, 0);
        return padded;
    }
}
