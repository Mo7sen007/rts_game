namespace BreadAndPowder.Sim;

/// <summary>
/// Cargo dropped by a destroyed wagon. Food can be consumed by adjacent squads;
/// timber is inert until the camp/drop-point milestone.
/// </summary>
public sealed class LootCrate
{
    public int Id { get; }
    public Hex Position { get; }
    public int Food { get; private set; }
    public int Timber { get; private set; }

    internal LootCrate(int id, Hex position, int food, int timber)
    {
        Id = id;
        Position = position;
        Food = Math.Max(0, food);
        Timber = Math.Max(0, timber);
    }

    internal int TakeFood(int requested)
    {
        int taken = Math.Min(requested, Food);
        Food -= taken;
        return taken;
    }

    internal void AddCargo(int food, int timber)
    {
        Food += Math.Max(0, food);
        Timber += Math.Max(0, timber);
    }

    public bool IsEmpty => Food <= 0 && Timber <= 0;
}
