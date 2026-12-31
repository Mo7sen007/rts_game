namespace BreadAndPowder.Sim;

public enum BuildTool
{
    Warehouse,
    Depot,
    DropPoint,
    Road,
    Route,
}

/// <summary>Whether a toolbar tool can be chosen right now, with a short reason if not.</summary>
public readonly record struct ToolAvailability(bool Available, string Reason);

/// <summary>Plain-C# rules behind the bottom toolbar.</summary>
public static class BuildToolRules
{
    public static ToolAvailability Check(Simulation sim, Faction owner, BuildTool tool)
    {
        int timber = sim.GetEconomy(owner).Timber;
        switch (tool)
        {
            case BuildTool.Warehouse:
                return CheckBuilding(sim, timber, "warehouse");
            case BuildTool.Depot:
                return CheckBuilding(sim, timber, "depot");
            case BuildTool.DropPoint:
                return CheckDrop(sim, owner, timber);
            case BuildTool.Road:
                return timber >= sim.Balance.Road.MinTimberCost
                    ? new ToolAvailability(true, string.Empty)
                    : new ToolAvailability(false,
                        $"Need {sim.Balance.Road.MinTimberCost} timber (have {timber})");
            case BuildTool.Route:
            {
                int free = sim.FreeWagons(owner);
                if (free >= 1) return new ToolAvailability(true, string.Empty);
                return new ToolAvailability(false,
                    $"No free wagons ({sim.WagonsInUse(owner)}/{sim.WagonPoolCapacity(owner)})");
            }
            default:
                return new ToolAvailability(false, string.Empty);
        }
    }

    private static ToolAvailability CheckBuilding(Simulation sim, int timber, string key)
    {
        if (!sim.Balance.Buildings.TryGetValue(key, out BuildingDef? def) || !def.Buildable)
            return new ToolAvailability(false, string.Empty);

        return timber >= def.TimberCost
            ? new ToolAvailability(true, string.Empty)
            : new ToolAvailability(false, $"Need {def.TimberCost} timber (have {timber})");
    }

    private static ToolAvailability CheckDrop(Simulation sim, Faction owner, int timber)
    {
        int timberCost = sim.Balance.Logistics.DropOffTimber;
        if (timber < timberCost)
            return new ToolAvailability(false, $"Need {timberCost} timber (have {timber})");

        int foodCost = sim.Balance.Logistics.DropOffFood;
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner != owner || !building.IsComplete) continue;
            if (building.Def.Key != "town" && building.Def.Key != "warehouse") continue;
            if (building.FoodStock >= foodCost)
                return new ToolAvailability(true, string.Empty);
        }

        return new ToolAvailability(false, $"No {foodCost}-food source");
    }
}
