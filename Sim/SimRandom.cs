namespace BreadAndPowder.Sim;

/// <summary>
/// SplitMix64. A tiny seeded generator implemented here rather than using
/// System.Random so sequences are stable across .NET versions and platforms.
/// </summary>
public sealed class SimRandom
{
    private ulong _state;

    public SimRandom(ulong seed) => _state = seed;

    public ulong State => _state;

    public ulong NextULong()
    {
        _state += 0x9E3779B97F4A7C15UL;
        ulong z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public uint NextUInt() => (uint)(NextULong() >> 32);

    /// <summary>Uniform integer in [minInclusive, maxExclusive).</summary>
    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "Range must be positive.");

        ulong range = (ulong)((long)maxExclusive - minInclusive);
        return (int)(minInclusive + (long)(NextULong() % range));
    }

    /// <summary>Uniform value in [0, 999].</summary>
    public int NextPermille() => NextInt(0, 1000);

    public bool ChancePermille(int permille)
    {
        if (permille <= 0) return false;
        if (permille >= 1000) return true;
        return NextPermille() < permille;
    }
}
