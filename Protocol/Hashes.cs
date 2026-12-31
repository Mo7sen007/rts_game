using System.Security.Cryptography;
using System.Text;

namespace BreadAndPowder.Protocol;

/// <summary>
/// Stable 64-bit hash. System.HashCode is randomized per process and must never
/// be used for lockstep state or replays.
/// </summary>
public sealed class StateHasher
{
    private ulong _hash;

    public static StateHasher Create() => new() { _hash = 14695981039346656037UL };

    public ulong Value => _hash;

    public void AddByte(byte value)
    {
        _hash ^= value;
        _hash *= 1099511628211UL;
    }

    public void AddBool(bool value) => AddByte(value ? (byte)1 : (byte)0);

    public void AddInt(int value)
    {
        AddByte((byte)value);
        AddByte((byte)(value >> 8));
        AddByte((byte)(value >> 16));
        AddByte((byte)(value >> 24));
    }

    public void AddLong(long value)
    {
        AddInt((int)value);
        AddInt((int)(value >> 32));
    }

    public void AddULong(ulong value)
    {
        AddLong((long)value);
    }

    public void AddString(string? value)
    {
        if (value is null)
        {
            AddInt(-1);
            return;
        }

        AddInt(value.Length);
        foreach (char ch in value)
        {
            AddInt(ch);
        }
    }
}

public static class Hashes
{
    public static string Sha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string Sha256Hex(string text) =>
        Sha256Hex(Encoding.UTF8.GetBytes(text));

    public static string Sha256File(string path) =>
        Sha256Hex(File.ReadAllBytes(path));
}
