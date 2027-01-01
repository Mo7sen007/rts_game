using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace BreadAndPowder.Tests;

/// <summary>
/// Runs equal-cost fights for every unit pairing with and without charge and
/// brace and writes a markdown report next to the test binary. This is a
/// balance-audit report, not a pass/fail balance gate.
/// </summary>
public sealed class CombatBalanceReportTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static Balance Variant(bool charge, bool brace)
    {
        JsonObject node = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        JsonObject combat = node["combat"]!.AsObject();
        if (!charge) combat["chargeMinHexes"] = 1000; // effectively never charges
        if (!brace) combat["braceStillSeconds"] = 600; // effectively never braced
        // Keep starvation out of the combat balance comparison.
        node["squads"]!["carriedFood"] = 100;
        return Balance.LoadFromJson(node.ToJsonString());
    }

    private static int UnitCost(Balance balance, SquadType type)
    {
        SquadTypeDef def = balance.SquadTypes[type];
        return def.FoodCost + def.TimberCost + def.IronCost;
    }

    private static (int A, int B) EqualCounts(Balance balance, SquadType a, SquadType b)
    {
        if (a == b) return (1, 1);
        int costA = UnitCost(balance, a);
        int costB = UnitCost(balance, b);
        double bestDiff = double.MaxValue;
        int bestA = 1, bestB = 1, bestTotal = int.MaxValue;
        for (int na = 1; na <= 12; na++)
        {
            for (int nb = 1; nb <= 12; nb++)
            {
                int totalA = costA * na;
                int totalB = costB * nb;
                double diff = Math.Abs(totalA - totalB) /
                              (double)Math.Max(totalA, totalB);
                bool better = diff < bestDiff - 1e-9 ||
                              (Math.Abs(diff - bestDiff) < 1e-9 && na + nb < bestTotal);
                if (!better) continue;
                bestDiff = diff;
                bestA = na;
                bestB = nb;
                bestTotal = na + nb;
            }
        }
        return (bestA, bestB);
    }

    private static Simulation MakeArena(
        Balance balance, SquadType typeA, int countA, SquadType typeB, int countB)
    {
        // One-hex-wide lane: the two lines cannot slip past each other, so the
        // forces always make contact head-on.
        int width = countA + countB + 6;
        const int height = 1;
        string[] rows = { new string('G', width) };

        var sites = new object[]
        {
            new { kind = "town", owner = "player", name = "A Town", col = 0, row = 0 },
            new { kind = "town", owner = "enemy", name = "B Town", col = width - 1, row = 0 },
        };

        var squads = new List<object>();
        for (int i = 0; i < countA; i++)
        {
            squads.Add(new
            {
                name = $"A{i + 1}",
                owner = "player",
                col = 1 + i,
                row = 0,
                type = balance.SquadTypes[typeA].Key,
            });
        }
        for (int i = 0; i < countB; i++)
        {
            squads.Add(new
            {
                name = $"B{i + 1}",
                owner = "enemy",
                col = width - 2 - i,
                row = 0,
                type = balance.SquadTypes[typeB].Key,
            });
        }

        var payload = new
        {
            schemaVersion = 1,
            name = "Arena",
            width,
            height,
            offset = "odd-r",
            terrainRows = rows,
            sites,
            roads = Array.Empty<object>(),
            squads = squads.ToArray(),
        };

        HexMap map = HexMap.LoadFromJson(JsonSerializer.Serialize(payload), balance);
        var sim = new Simulation(balance, map);
        int[] playerIds = sim.Squads.Where(s => s.Owner == Faction.Player).Select(s => s.Id).ToArray();
        int[] enemyIds = sim.Squads.Where(s => s.Owner == Faction.Enemy).Select(s => s.Id).ToArray();
        // March each squad into the other side. Individual orders avoid the
        // group-slot planner skipping slots occupied by the enemy line.
        foreach (int id in playerIds)
            sim.IssueGroupMove(new[] { id }, H(width - 2, 0),
                Faction.Player, SquadMoveMode.AttackMove);
        foreach (int id in enemyIds)
            sim.IssueGroupMove(new[] { id }, H(1, 0),
                Faction.Enemy, SquadMoveMode.AttackMove);
        return sim;
    }

    private sealed record FightResult(
        string Winner,
        int FirstRoutTick,
        int DecisionTick,
        double WinnerHealthHp,
        double WinnerMaxHp,
        bool Capped);

    private static FightResult RunFight(Simulation sim)
    {
        int[] playerIds = sim.Squads.Where(s => s.Owner == Faction.Player).Select(s => s.Id).ToArray();
        int[] enemyIds = sim.Squads.Where(s => s.Owner == Faction.Enemy).Select(s => s.Id).ToArray();
        int playerMax = playerIds.Sum(id => sim.GetSquad(id)?.MaxHealthPermille ?? 0);
        int enemyMax = enemyIds.Sum(id => sim.GetSquad(id)?.MaxHealthPermille ?? 0);

        // A squad that dies or routs once is out of the fight for good, even if
        // a routed squad later reaches a town and stops routing.
        var playersOut = new HashSet<int>();
        var enemiesOut = new HashSet<int>();

        void UpdateOut(int[] ids, HashSet<int> outSet)
        {
            foreach (int id in ids)
            {
                if (outSet.Contains(id)) continue;
                Squad? squad = sim.GetSquad(id);
                if (squad is null || !squad.IsAlive || squad.IsRouting)
                    outSet.Add(id);
            }
        }

        bool PlayerFights() => playerIds.Any(id => !playersOut.Contains(id));
        bool EnemyFights() => enemyIds.Any(id => !enemiesOut.Contains(id));

        const int cap = 6000;
        bool capped = true;
        for (int i = 0; i < cap; i++)
        {
            sim.Step();
            UpdateOut(playerIds, playersOut);
            UpdateOut(enemyIds, enemiesOut);
            if (!PlayerFights() || !EnemyFights())
            {
                capped = false;
                break;
            }
        }

        bool pFight = PlayerFights();
        bool eFight = EnemyFights();
        string winner;
        if (pFight && !eFight) winner = "A";
        else if (eFight && !pFight) winner = "B";
        else if (pFight && eFight) winner = "capped";
        else winner = "draw";

        int firstRout = sim.Events
            .Where(e => e.Kind == SimEventKind.SquadRouted)
            .Select(e => (int)e.Tick)
            .DefaultIfEmpty(-1)
            .Min();

        int[] winnerIds = winner switch
        {
            "A" => playerIds,
            "B" => enemyIds,
            _ => Array.Empty<int>(),
        };
        HashSet<int> winnerOut = winner == "A" ? playersOut : enemiesOut;
        double healthHp = winnerIds
            .Where(id => !winnerOut.Contains(id) && sim.GetSquad(id) is { IsAlive: true })
            .Sum(id => sim.GetSquad(id)!.HealthPermille) / 10.0;
        double maxHp = (winner switch
        {
            "A" => playerMax,
            "B" => enemyMax,
            _ => 0,
        }) / 10.0;

        return new FightResult(winner, firstRout, (int)sim.TickCount, healthHp, maxHp, capped);
    }

    [Fact]
    public void EqualCostMatchupsReport()
    {
        SquadType[] types =
        {
            SquadType.Pikeman,
            SquadType.Archer,
            SquadType.Cavalry,
            SquadType.Catapult,
        };
        string Name(SquadType t) => t.ToString();

        var sb = new StringBuilder();
        sb.AppendLine("# Equal-cost combat matchups");
        sb.AppendLine();
        sb.AppendLine("Cost = food + timber + iron. Counts are chosen to minimise the cost gap " +
                      "(max 12 squads each). First rout = tick of the first SquadRouted event; " +
                      "Decided = tick when one side had no non-routing squads left. " +
                      "Cap = 6000 ticks (10 min).");
        sb.AppendLine();

        foreach ((bool charge, bool brace, string label) in new[]
                 {
                     (true, true, "charge+brace"),
                     (false, true, "no charge"),
                     (true, false, "no brace"),
                     (false, false, "neither"),
                 })
        {
            Balance balance = Variant(charge, brace);
            sb.AppendLine($"## {label}");
            sb.AppendLine();
            sb.AppendLine("| Matchup | Winner | First rout (s) | Decided (s) | Winner HP left |");
            sb.AppendLine("|---|---|---|---|---|");
            for (int i = 0; i < types.Length; i++)
            {
                for (int j = i; j < types.Length; j++)
                {
                    SquadType a = types[i];
                    SquadType b = types[j];
                    (int countA, int countB) = EqualCounts(balance, a, b);
                    Simulation sim = MakeArena(balance, a, countA, b, countB);
                    FightResult result = RunFight(sim);
                    string matchup = $"{countA} {Name(a)} vs {countB} {Name(b)}";
                    string firstRout = result.FirstRoutTick < 0
                        ? "none"
                        : $"{result.FirstRoutTick / 10.0:0.0}";
                    string hp = result.Winner == "A" || result.Winner == "B"
                        ? $"{result.WinnerHealthHp:0.0}/{result.WinnerMaxHp:0.0} HP " +
                          $"({result.WinnerHealthHp / Math.Max(1, result.WinnerMaxHp) * 100:0}%)"
                        : "-";
                    sb.AppendLine(
                        $"| {matchup} | {result.Winner} | {firstRout} | " +
                        $"{result.DecisionTick / 10.0:0.0} | {hp} |");
                }
            }
            sb.AppendLine();
        }

        string reportPath = Path.Combine(AppContext.BaseDirectory, "combat-balance-report.md");
        File.WriteAllText(reportPath, sb.ToString());
        Assert.True(File.Exists(reportPath));
        Assert.Contains("## charge+brace", sb.ToString());
    }
}
