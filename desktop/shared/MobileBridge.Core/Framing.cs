using System.Buffers.Binary;

namespace MobileBridge.Core;

public static class Framing
{
    public static async Task WriteAsync(Stream s, Message m, CancellationToken ct = default)
    {
        var payload = m.Encode();
        if (payload.Length == 0 || payload.Length > Protocol.MaxFrameBytes) throw new ProtocolException(ErrorCode.BadFrame, "frame size out of range");
        var buf = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)payload.Length);
        payload.CopyTo(buf, 4);
        await s.WriteAsync(buf, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<Message?> ReadAsync(Stream s, CancellationToken ct = default)
    {
        var hdr = new byte[4];
        int got = await ReadFull(s, hdr, ct).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 4) throw new EndOfStreamException("truncated frame header");
        uint len = BinaryPrimitives.ReadUInt32BigEndian(hdr);
        if (len == 0 || len > Protocol.MaxFrameBytes) throw new ProtocolException(ErrorCode.BadFrame, $"invalid frame length {len}");
        var payload = new byte[len];
        if (await ReadFull(s, payload, ct).ConfigureAwait(false) < len) throw new EndOfStreamException("truncated frame");
        return Message.Decode(payload);
    }

    public static async Task<int> ReadFull(Stream s, byte[] buf, CancellationToken ct)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}
