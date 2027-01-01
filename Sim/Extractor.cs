namespace BreadAndPowder.Sim;

/// <summary>
/// A static farm, lumber camp or iron mine. It fills a local buffer; shipments
/// created by its owner haul the buffer away. Production pauses while the buffer
/// is full or the map deposit is exhausted.
/// </summary>
public sealed class Extractor
{
    public int Id { get; }
    public ExtractorDef Def { get; }
    public Faction Owner { get; private set; }
    public Hex Position { get; }
    public int Buffer { get; private set; }
    public int ConstructionRemainingTicks { get; private set; }
    public bool IsComplete => ConstructionRemainingTicks == 0;
    /// <summary>Ticks an enemy squad has occupied this extractor without defenders.</summary>
    public int CaptureProgressTicks { get; private set; }
    /// <summary>Faction currently occupying this extractor for a capture.</summary>
    public Faction CapturingFaction { get; private set; } = Faction.Neutral;
    /// <summary>Total yield of this site, or -1 for an unlimited extractor.</summary>
    public int Reserve { get; }
    /// <summary>Units still in the ground, or -1 when unlimited.</summary>
    public int RemainingReserve { get; private set; }
    public bool IsDepleted => RemainingReserve == 0;
    public bool HasFiniteReserve => Reserve >= 0;

    internal void SetCapturing(Faction faction) => CapturingFaction = faction;

    internal void AdvanceCapture(int maxTicks) =>
        CaptureProgressTicks = Math.Min(maxTicks, CaptureProgressTicks + 1);

    internal void ResetCaptureProgress()
    {
        CaptureProgressTicks = 0;
        CapturingFaction = Faction.Neutral;
    }

    /// <summary>Hands the extractor (and any buffered output/reserve) to a capturing faction.</summary>
    internal void CaptureBy(Faction newOwner)
    {
        Owner = newOwner;
        ResetCaptureProgress();
    }

    private int _productionAccumulator;
    internal int ProductionAccumulator => _productionAccumulator;

    internal Extractor(
        int id,
        ExtractorDef def,
        Faction owner,
        Hex position,
        bool complete = true,
        int reserve = -1)
    {
        Id = id;
        Def = def;
        Owner = owner;
        Position = position;
        Buffer = complete ? Math.Clamp(def.StartingBuffer, 0, def.BufferCapacity) : 0;
        ConstructionRemainingTicks = complete ? 0 : def.BuildTicks;
        Reserve = reserve >= 0 ? reserve : def.Reserve;
        RemainingReserve = Reserve;
    }

    /// <returns>True on the tick construction finishes.</returns>
    internal bool TickConstruction()
    {
        if (IsComplete) return false;
        ConstructionRemainingTicks--;
        return IsComplete;
    }

    public float ConstructionProgress => Def.BuildTicks <= 0
        ? 1f
        : 1f - (float)ConstructionRemainingTicks / Def.BuildTicks;

    /// <summary>
    /// Produces into the local buffer. Returns true on the tick the finite
    /// reserve reaches zero, so the simulation can raise a depletion event.
    /// </summary>
    internal bool Produce(Balance balance)
    {
        if (!IsComplete || IsDepleted) return false;
        if (Buffer >= Def.BufferCapacity)
        {
            _productionAccumulator = 0;
            return false;
        }

        _productionAccumulator += Def.ProductionPerMinute;
        int threshold = 60 * balance.TicksPerSecond;

        while (_productionAccumulator >= threshold && Buffer < Def.BufferCapacity)
        {
            _productionAccumulator -= threshold;
            Buffer++;
            if (RemainingReserve > 0)
            {
                RemainingReserve--;
                if (RemainingReserve == 0)
                {
                    _productionAccumulator = 0;
                    return true;
                }
            }
        }

        if (Buffer >= Def.BufferCapacity)
            _productionAccumulator = 0;
        return false;
    }

    internal int TakeBuffer(int requested)
    {
        int taken = Math.Min(requested, Buffer);
        Buffer -= taken;
        return taken;
    }

    internal int AddBuffer(int amount)
    {
        if (amount <= 0) return 0;
        int added = Math.Min(amount, Def.BufferCapacity - Buffer);
        Buffer += added;
        return added;
    }

    public override string ToString() =>
        $"{Def.Name} #{Id} ({Owner}) at {Position}, buffer {Buffer}/{Def.BufferCapacity}" +
        (HasFiniteReserve ? $", reserve {RemainingReserve}" : string.Empty);
}
