namespace BreadAndPowder.Sim;

public static class DeliveryRules
{
    /// <summary>Integer amount that survives delivery waste (floor rounding).</summary>
    public static int ApplyWaste(int amount, int wastePermille)
    {
        if (amount <= 0) return 0;
        int waste = Math.Clamp(wastePermille, 0, 1000);
        return (int)((long)amount * (1000 - waste) / 1000);
    }
}
