namespace BreadAndPowder.Sim;

public enum BuildTool
{
    Warehouse,
    Depot,
    DropPoint,
    Road,
    Route,
    SiegeWorkshop,
    Farm,
    LumberCamp,
    IronMine,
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
                return CheckBuilding(sim, owner, timber, "warehouse");
            case BuildTool.Depot:
                return CheckBuilding(sim, owner, timber, "depot");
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
            case BuildTool.SiegeWorkshop:
            {
                if (!sim.Balance.Buildings.TryGetValue("siege_workshop", out BuildingDef? def) ||
                    !def.Buildable)
                    return new ToolAvailability(false, string.Empty);
                if (!HasCompletedWarehouse(sim, owner))
                    return new ToolAvailability(false, "Requires a completed Warehouse");
                return timber >= def.TimberCost
                    ? new ToolAvailability(true, string.Empty)
                    : new ToolAvailability(false,
                        $"Need {def.TimberCost} timber (have {timber})");
            }
            case BuildTool.Farm:
                return CheckExtractor(sim, timber, "farm");
            case BuildTool.LumberCamp:
                return CheckExtractor(sim, timber, "lumber");
            case BuildTool.IronMine:
            {
                bool freeVein = false;
                foreach (MapSite site in sim.Map.Sites)
                {
                    if (site.Kind != MapSiteKind.IronDeposit) continue;
                    if (sim.ExtractorAt(site.Position) is not null) continue;
                    freeVein = true;
                    break;
                }
                if (!freeVein) return new ToolAvailability(false, "No free iron vein");
                return CheckExtractor(sim, timber, "iron");
            }
            default:
                return new ToolAvailability(false, string.Empty);
        }
    }

    private static ToolAvailability CheckBuilding(Simulation sim, Faction owner, int timber, string key)
    {
        if (!sim.Balance.Buildings.TryGetValue(key, out BuildingDef? def) || !def.Buildable)
            return new ToolAvailability(false, string.Empty);

        if (def.RequiresWarehouse && !HasCompletedWarehouse(sim, owner))
            return new ToolAvailability(false, "Requires a completed Warehouse");

        return timber >= def.TimberCost
            ? new ToolAvailability(true, string.Empty)
            : new ToolAvailability(false, $"Need {def.TimberCost} timber (have {timber})");
    }

    private static ToolAvailability CheckExtractor(Simulation sim, int timber, string key)
    {
        if (!sim.Balance.Extractors.TryGetValue(key, out ExtractorDef? def))
            return new ToolAvailability(false, string.Empty);
        return timber >= def.TimberCost
            ? new ToolAvailability(true, string.Empty)
            : new ToolAvailability(false, $"Need {def.TimberCost} timber (have {timber})");
    }

    private static bool HasCompletedWarehouse(Simulation sim, Faction owner)
    {
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner == owner &&
                building.IsComplete &&
                building.Def.Key == "warehouse")
                return true;
        }
        return false;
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
            if (building.Def.Key is not ("town" or "settlement" or "warehouse" or "depot")) continue;
            if (building.FoodStock >= foodCost)
                return new ToolAvailability(true, string.Empty);
        }

        return new ToolAvailability(false, $"No {foodCost}-food source");
    }
}
