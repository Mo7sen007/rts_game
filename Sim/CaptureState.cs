namespace BreadAndPowder.Sim;

/// <summary>
/// Occupation-capture progress for one capturable structure. Shared by
/// buildings and extractors so the rules (and hashing inputs) stay identical.
/// </summary>
internal sealed class CaptureState
{
    public int ProgressTicks { get; private set; }
    public Faction Capturer { get; private set; } = Faction.Neutral;

    public void Reset()
    {
        ProgressTicks = 0;
        Capturer = Faction.Neutral;
    }

    /// <summary>Records one tick of uncontested occupation; true when complete.</summary>
    public bool Advance(Faction attacker, int maxTicks)
    {
        if (Capturer != attacker)
            Reset();
        Capturer = attacker;
        ProgressTicks = Math.Min(maxTicks, ProgressTicks + 1);
        return ProgressTicks >= maxTicks;
    }
}
