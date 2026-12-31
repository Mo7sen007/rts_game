using System.Globalization;

namespace BreadAndPowder.Sim;

/// <summary>
/// Q16.16 fixed-point number. All simulation positions, speeds and timers use
/// integer or fixed-point arithmetic so a future lockstep session does not
/// diverge between machines.
/// </summary>
public readonly struct Fix : IEquatable<Fix>, IComparable<Fix>
{
    public const int FractionBits = 16;
    public const int OneRaw = 1 << FractionBits;

    public int Raw { get; }

    public static readonly Fix Zero = default;
    public static readonly Fix One = new(OneRaw);

    private Fix(int raw) => Raw = raw;

    public static Fix FromRaw(int raw) => new(raw);
    public static Fix FromInt(int value) => new(checked(value * OneRaw));

    /// <summary>Converts a config value such as 1500 (1.5) into fixed point.</summary>
    public static Fix FromPermille(int permille) =>
        new((int)((long)permille * OneRaw / 1000));

    public Fix Multiply(Fix other) => FromRaw((int)(((long)Raw * other.Raw) >> FractionBits));

    public Fix Divide(Fix other)
    {
        if (other.Raw == 0) throw new DivideByZeroException();
        return FromRaw((int)(((long)Raw << FractionBits) / other.Raw));
    }

    public static Fix operator +(Fix a, Fix b) => new(checked(a.Raw + b.Raw));
    public static Fix operator -(Fix a, Fix b) => new(checked(a.Raw - b.Raw));
    public static Fix operator -(Fix value) => new(-value.Raw);
    public static bool operator <(Fix a, Fix b) => a.Raw < b.Raw;
    public static bool operator >(Fix a, Fix b) => a.Raw > b.Raw;
    public static bool operator <=(Fix a, Fix b) => a.Raw <= b.Raw;
    public static bool operator >=(Fix a, Fix b) => a.Raw >= b.Raw;

    public int FloorToInt() => Raw >> FractionBits;

    public float ToFloat() => Raw / (float)OneRaw;

    public double ToDouble() => Raw / (double)OneRaw;

    public bool Equals(Fix other) => Raw == other.Raw;
    public override bool Equals(object? obj) => obj is Fix other && Equals(other);
    public override int GetHashCode() => Raw;
    public int CompareTo(Fix other) => Raw.CompareTo(other.Raw);

    public override string ToString() =>
        ToDouble().ToString("0.###", CultureInfo.InvariantCulture);
}
