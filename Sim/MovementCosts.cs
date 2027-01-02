namespace BreadAndPowder.Sim;

/// <summary>
/// Single source of truth for squad/wagon speed and travel-time estimates.
/// Used by actual movement, previews, and AI planning so estimates cannot
/// drift from the movement rules.
/// </summary>
internal static class MovementCosts
{
    /// <summary>
    /// Squad progress gained per tick. <paramref name="applyTransientEffects"/>
    /// controls retreat/slow factors (movement always applies them; AI travel
    /// estimates historically use base/supported/hungry speed only).
    /// </summary>
    public static int SquadSpeedPerTick(
        Squad squad, Balance balance, bool applyPaceLimit, bool applyTransientEffects)
    {
        int speed = Math.Max(1, balance.Squads.SpeedPermillePerSecond / balance.TicksPerSecond);
        speed = Math.Max(1, speed * squad.Def.SpeedPermille / 1000);

        if (squad.IsSupported)
            speed = Math.Max(1, speed * (1000 + balance.Squads.SuppliedSpeedBonusPermille) / 1000);
        else if (squad.IsOutOfFood && !squad.IsHeadingToSupply)
            speed = Math.Max(1, speed * (1000 - balance.Squads.HungrySpeedPenaltyPermille) / 1000);

        if (applyTransientEffects)
        {
            if (squad.IsRetreating)
                speed = Math.Max(1, speed * balance.Combat.RetreatSpeedPermille / 1000);
            if (squad.SlowTicksRemaining > 0)
                speed = Math.Max(1, speed * (1000 - balance.Combat.VolleySlowPermille) / 1000);
        }

        if (applyPaceLimit && squad.PaceLimit > 0)
            speed = Math.Min(speed, squad.PaceLimit);
        return Math.Max(1, speed);
    }

    public static int TravelTicks(int pathCost, int speedPerTick)
    {
        if (speedPerTick <= 0) return int.MaxValue;
        long ticks = ((long)pathCost + speedPerTick - 1) / speedPerTick;
        return (int)Math.Min(int.MaxValue, ticks);
    }

    public static int WagonRoadStepTicks(Balance balance)
    {
        int roadSpeed = balance.Logistics.WagonRoadSpeedPermillePerSecond;
        return (1000 * balance.TicksPerSecond + roadSpeed - 1) / roadSpeed;
    }

    public static int WagonOffroadStepTicks(Balance balance, int terrainCost)
    {
        int offroadSpeed = balance.Logistics.WagonOffroadSpeedPermillePerSecond;
        return (terrainCost * balance.TicksPerSecond + offroadSpeed - 1) / offroadSpeed;
    }
}
