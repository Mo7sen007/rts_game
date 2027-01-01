using BreadAndPowder.Protocol;
using System.Text;

namespace BreadAndPowder.Net;

/// <summary>Hard limits shared by the relay and the lockstep client.</summary>
public static class NetLimits
{
    /// <summary>Maximum bytes in one framed message.</summary>
    public const int MaxFrameBytes = 16 * 1024;
    /// <summary>Maximum commands carried by one tick/command message burst.</summary>
    public const int MaxCommandsPerMessage = 256;
    public const int MaxIdsPerCommand = 256;
    public const int MaxValuesPerCommand = 64;
    public const int MaxHexesPerCommand = 2048;
    public const int MaxKeyLength = 64;
    public const int MaxNameLength = 32;
}

/// <summary>4-byte little-endian length-prefixed JSON framing over any stream.</summary>
public static class Framing
{
    public static byte[] Encode(NetMessage message)
    {
        byte[] payload = Encoding.UTF8.GetBytes(ProtocolJson.Serialize(message));
        if (payload.Length > NetLimits.MaxFrameBytes)
            throw new InvalidDataException($"frame too large: {payload.Length} bytes");
        return payload;
    }

    public static NetMessage Decode(byte[] payload)
    {
        NetMessage? message = ProtocolJson.Deserialize<NetMessage>(
            Encoding.UTF8.GetString(payload));
        return message ?? throw new InvalidDataException("empty frame");
    }

    public static void WriteFrame(Stream stream, byte[] payload)
    {
        if (payload.Length > NetLimits.MaxFrameBytes)
            throw new InvalidDataException($"frame too large: {payload.Length} bytes");
        Span<byte> header = stackalloc byte[4];
        header[0] = (byte)payload.Length;
        header[1] = (byte)(payload.Length >> 8);
        header[2] = (byte)(payload.Length >> 16);
        header[3] = (byte)(payload.Length >> 24);
        stream.Write(header);
        stream.Write(payload);
    }

    /// <summary>Reads one frame; returns null only on a clean end of stream.</summary>
    public static byte[]? ReadFrame(Stream stream)
    {
        byte[] header = new byte[4];
        if (!ReadExact(stream, header, allowCleanEof: true))
            return null;

        int length = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
        if (length < 0 || length > NetLimits.MaxFrameBytes)
            throw new InvalidDataException($"invalid frame length {length}");

        byte[] payload = new byte[length];
        if (length > 0 && !ReadExact(stream, payload, allowCleanEof: false))
            throw new EndOfStreamException("stream ended inside a frame");
        return payload;
    }

    private static bool ReadExact(Stream stream, byte[] buffer, bool allowCleanEof)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0)
            {
                if (offset == 0 && allowCleanEof) return false;
                throw new EndOfStreamException("stream ended inside a frame");
            }
            offset += read;
        }
        return true;
    }
}
