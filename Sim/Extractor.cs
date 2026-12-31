namespace BreadAndPowder.Sim;

/// <summary>
/// A static farm or lumber camp. It fills a local buffer; shipments created by
/// its owner haul the buffer away. Production pauses while the buffer is full.
/// </summary>
public sealed class Extractor
{
    public int Id { get; }
    public ExtractorDef Def { get; }
    public Faction Owner { get; }
    public Hex Position { get; }
    public int Buffer { get; private set; }
    public int ConstructionRemainingTicks { get; private set; }
    public bool IsComplete => ConstructionRemainingTicks == 0;

    private int _productionAccumulator;

    internal Extractor(int id, ExtractorDef def, Faction owner, Hex position, bool complete = true)
    {
        Id = id;
        Def = def;
        Owner = owner;
        Position = position;
        Buffer = complete ? Math.Clamp(def.StartingBuffer, 0, def.BufferCapacity) : 0;
        ConstructionRemainingTicks = complete ? 0 : def.BuildTicks;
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

    internal void Produce(Balance balance)
    {
        if (!IsComplete) return;
        if (Buffer >= Def.BufferCapacity)
        {
            _productionAccumulator = 0;
            return;
        }

        _productionAccumulator += Def.ProductionPerMinute;
        int threshold = 60 * balance.TicksPerSecond;

        while (_productionAccumulator >= threshold && Buffer < Def.BufferCapacity)
        {
            _productionAccumulator -= threshold;
            Buffer++;
        }

        if (Buffer >= Def.BufferCapacity)
            _productionAccumulator = 0;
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
        $"{Def.Name} #{Id} ({Owner}) at {Position}, buffer {Buffer}/{Def.BufferCapacity}";
}
