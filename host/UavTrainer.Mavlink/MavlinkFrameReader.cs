namespace UavTrainer.Mavlink;

/// <summary>
/// Incremental MAVLink frame splitter. Bytes that are not part of a frame are skipped, which covers the text banner
/// SITL prints on SERIAL0 before streaming. The CRC is not checked: frames are forwarded as received and the link is
/// a trusted local one. Garbage that happens to look like a header is the only risk, and only at the start of a stream.
/// </summary>
public sealed class MavlinkFrameReader
{
    const byte StxV1 = 0xFE, StxV2 = 0xFD;
    const int SignatureLength = 13;
    readonly List<byte> _buffer = new();

    public IEnumerable<MavlinkFrame> Feed(ReadOnlySpan<byte> data)
    {
        foreach (var b in data) _buffer.Add(b);
        var frames = new List<MavlinkFrame>();

        while (true)
        {
            int start = _buffer.FindIndex(b => b == StxV1 || b == StxV2);
            if (start < 0) { _buffer.Clear(); break; }
            if (start > 0) _buffer.RemoveRange(0, start);

            bool v2 = _buffer[0] == StxV2;
            int headerLen = v2 ? 10 : 6;
            if (_buffer.Count < headerLen) break;

            int payloadLen = _buffer[1];
            int signature = v2 && (_buffer[2] & 0x01) != 0 ? SignatureLength : 0;
            int total = headerLen + payloadLen + 2 + signature;
            if (_buffer.Count < total) break;

            var raw = _buffer.GetRange(0, total).ToArray();
            _buffer.RemoveRange(0, total);
            var payload = raw.AsSpan(headerLen, payloadLen).ToArray();
            frames.Add(v2
                ? new MavlinkFrame(2, raw[4], raw[5], raw[6], (uint)(raw[7] | raw[8] << 8 | raw[9] << 16), payload, raw)
                : new MavlinkFrame(1, raw[2], raw[3], raw[4], raw[5], payload, raw));
        }
        return frames;
    }
}
