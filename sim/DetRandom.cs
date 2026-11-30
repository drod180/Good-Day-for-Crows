namespace Crows.Sim;

/// <summary>
/// Seeded PCG32 generator. The only source of randomness the simulation may use:
/// no System.Random, no clock, no engine randomness.
/// </summary>
public sealed class DetRandom
{
    private const ulong Multiplier = 6364136223846793005UL;
    private const ulong Increment = 1442695040888963407UL;

    public ulong State { get; private set; }

    public DetRandom(ulong seed)
    {
        State = 0;
        NextUInt();
        State += seed;
        NextUInt();
    }

    public uint NextUInt()
    {
        ulong old = State;
        State = unchecked(old * Multiplier + Increment);
        uint xorShifted = (uint)(((old >> 18) ^ old) >> 27);
        int rot = (int)(old >> 59);
        return (xorShifted >> rot) | (xorShifted << ((-rot) & 31));
    }

    /// <summary>Integer in [0, maxExclusive).</summary>
    public int NextInt(int maxExclusive)
    {
        if (maxExclusive <= 0) throw new ArgumentOutOfRangeException(nameof(maxExclusive));
        return (int)(((ulong)NextUInt() * (ulong)maxExclusive) >> 32);
    }

    /// <summary>Fixed-point value in [0, 1).</summary>
    public Fix NextFix01() => Fix.FromRaw(NextUInt() >> (32 - Fix.FractionBits));

    /// <summary>Fixed-point value in [-half, +half).</summary>
    public Fix NextFixCentered(Fix half) => (NextFix01() * half * Fix.FromInt(2)) - half;
}
