namespace BreadAndPowder.Sim;

/// <summary>
/// Provisional single-pool faction economy for milestone 3. Farms, lumber camps
/// and wagons will replace this with physical stock and hauling in milestone 4.
/// </summary>
public sealed class FactionEconomy
{
    public Faction Owner { get; }
    public int Timber { get; private set; }

    internal FactionEconomy(Faction owner, int startingTimber)
    {
        Owner = owner;
        Timber = Math.Max(0, startingTimber);
    }

    public bool CanAfford(int amount) => amount >= 0 && Timber >= amount;

    internal bool TrySpendTimber(int amount)
    {
        if (!CanAfford(amount)) return false;
        Timber -= amount;
        return true;
    }

    internal void AddTimber(int amount)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
        Timber += amount;
    }
}
