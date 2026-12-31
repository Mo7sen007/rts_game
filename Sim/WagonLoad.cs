namespace BreadAndPowder.Sim;

/// <summary>
/// Decides how much a wagon should take from a source. A wagon never loads more
/// than the destination can accept after delivery waste, so a nearly full
/// building still receives partial loads instead of stalling the route.
/// </summary>
public static class WagonLoad
{
    /// <summary>
    /// Largest useful load for one trip. Returns 0 when the destination cannot
    /// accept even one unit (or there is nothing at the source).
    /// </summary>
    /// <param name="capacity">Wagon capacity.</param>
    /// <param name="available">Stock waiting at the source.</param>
    /// <param name="freeCapacity">Free space at the destination, or int.MaxValue when unlimited.</param>
    /// <param name="wastePermille">Delivery waste applied to the load.</param>
    public static int Plan(int capacity, int available, int freeCapacity, int wastePermille)
    {
        if (capacity <= 0 || available <= 0 || freeCapacity <= 0) return 0;

        int load = Math.Min(capacity, available);
        while (load > 0 &&
               (DeliveryRules.ApplyWaste(load, wastePermille) is var delivered &&
                (delivered <= 0 || delivered > freeCapacity)))
            load--;

        return load;
    }
}
