namespace BreadAndPowder.Sim;

/// <summary>One named multiplier applied during a damage calculation.</summary>
internal readonly record struct DamageFactor(string Key, int Permille, string? Detail = null);

/// <summary>
/// Result of a damage computation: final damage plus the named factors that
/// produced it. The hot combat path passes no factor list (zero allocation);
/// previews pass one to explain the number without re-deriving modifiers.
/// </summary>
internal sealed record DamageBreakdown(
    int FinalMilliPermille,
    CombatAttackKind Kind,
    IReadOnlyList<DamageFactor> Factors);
