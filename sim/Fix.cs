namespace Crows.Sim;

/// <summary>
/// Q47.16 fixed-point number. All game state uses this instead of float/double so
/// that every machine computes exactly the same result.
/// </summary>
public readonly struct Fix : IEquatable<Fix>, IComparable<Fix>
{
    public const int FractionBits = 16;
    public const long OneRaw = 1L << FractionBits;

    public readonly long Raw;

    private Fix(long raw) => Raw = raw;

    public static readonly Fix Zero = new(0);
    public static readonly Fix One = new(OneRaw);

    public static Fix FromRaw(long raw) => new(raw);
    public static Fix FromInt(int value) => new((long)value << FractionBits);

    /// <summary>Exact ratio of two integers, e.g. FromRatio(1, 10) for 0.1.</summary>
    public static Fix FromRatio(int numerator, int denominator) =>
        new(((long)numerator << FractionBits) / denominator);

    public static Fix operator +(Fix a, Fix b) => new(a.Raw + b.Raw);
    public static Fix operator -(Fix a, Fix b) => new(a.Raw - b.Raw);
    public static Fix operator -(Fix a) => new(-a.Raw);
    public static Fix operator *(Fix a, Fix b) => new((a.Raw * b.Raw) >> FractionBits);
    public static Fix operator /(Fix a, Fix b) => new((a.Raw << FractionBits) / b.Raw);

    public static bool operator ==(Fix a, Fix b) => a.Raw == b.Raw;
    public static bool operator !=(Fix a, Fix b) => a.Raw != b.Raw;
    public static bool operator <(Fix a, Fix b) => a.Raw < b.Raw;
    public static bool operator >(Fix a, Fix b) => a.Raw > b.Raw;
    public static bool operator <=(Fix a, Fix b) => a.Raw <= b.Raw;
    public static bool operator >=(Fix a, Fix b) => a.Raw >= b.Raw;

    /// <summary>Square root, rounded down. Zero for non-positive input.</summary>
    public static Fix Sqrt(Fix value)
    {
        if (value.Raw <= 0) return Zero;
        // sqrt(raw / 2^16) * 2^16 == sqrt(raw * 2^16)
        ulong n = (ulong)value.Raw << FractionBits;
        ulong result = 0;
        ulong bit = 1UL << 62;
        while (bit > n) bit >>= 2;
        while (bit != 0)
        {
            if (n >= result + bit)
            {
                n -= result + bit;
                result = (result >> 1) + bit;
            }
            else
            {
                result >>= 1;
            }
            bit >>= 2;
        }
        return new((long)result);
    }

    /// <summary>Whole part, rounded toward negative infinity.</summary>
    public int ToInt() => (int)(Raw >> FractionBits);

    /// <summary>For drawing and logs only. Never feed the result back into game state.</summary>
    public double ToDouble() => Raw / (double)OneRaw;

    public bool Equals(Fix other) => Raw == other.Raw;
    public override bool Equals(object? obj) => obj is Fix other && Equals(other);
    public override int GetHashCode() => Raw.GetHashCode();
    public int CompareTo(Fix other) => Raw.CompareTo(other.Raw);
    public override string ToString() => ToDouble().ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}

public readonly struct FixVec2 : IEquatable<FixVec2>
{
    public readonly Fix X;
    public readonly Fix Y;

    public FixVec2(Fix x, Fix y)
    {
        X = x;
        Y = y;
    }

    public static readonly FixVec2 Zero = new(Fix.Zero, Fix.Zero);

    public static FixVec2 FromInts(int x, int y) => new(Fix.FromInt(x), Fix.FromInt(y));

    public static FixVec2 operator +(FixVec2 a, FixVec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static FixVec2 operator -(FixVec2 a, FixVec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static FixVec2 operator *(FixVec2 a, Fix s) => new(a.X * s, a.Y * s);
    public static FixVec2 operator /(FixVec2 a, Fix s) => new(a.X / s, a.Y / s);

    public Fix LengthSquared => X * X + Y * Y;
    public Fix Length => Fix.Sqrt(LengthSquared);

    public bool Equals(FixVec2 other) => X == other.X && Y == other.Y;
    public override bool Equals(object? obj) => obj is FixVec2 other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X.Raw, Y.Raw);
    public override string ToString() => $"({X}, {Y})";
}
