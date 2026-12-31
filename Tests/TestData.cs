using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BreadAndPowder.Tests;

internal readonly record struct TestSite(
    string Kind,
    string Owner,
    string Name,
    int Col,
    int Row,
    int Reserve = -1);

/// <summary>
/// Shared JSON fixtures. Small generated maps keep pathfinding tests explicit
/// and independent of the main map's layout.
/// </summary>
internal static class TestData
{
    private static readonly Lazy<Balance> BalanceLazy = new(() =>
        Balance.LoadFromJson(ReadFile("balance.json")));

    private static readonly Lazy<HexMap> MainMapLazy = new(() =>
        HexMap.LoadFromJson(ReadFile("maps/two_fords.json"), Balance));

    public static Balance Balance => BalanceLazy.Value;
    public static HexMap MainMap => MainMapLazy.Value;

    public static string ReadFile(string relativePath) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", relativePath));

    public static HexMap MakeMap(
        string[] rows,
        (string Name, int Col, int Row)[]? squads = null,
        List<List<int[]>>? roads = null,
        (string Name, int Col, int Row)[]? enemySquads = null,
        TestSite[]? sites = null,
        (string Name, int Col, int Row, string Type)[]? typedSquads = null,
        (string Name, int Col, int Row, string Type)[]? typedEnemySquads = null)
    {
        int width = rows[0].Length;
        int height = rows.Length;

        var siteDtos = new List<object>
        {
            new
            {
                kind = "town",
                owner = "player",
                name = "Test Town",
                col = width - 1,
                row = height - 1,
            },
        };
        foreach (TestSite site in sites ?? Array.Empty<TestSite>())
            siteDtos.Add(new
            {
                kind = site.Kind,
                owner = site.Owner,
                name = site.Name,
                col = site.Col,
                row = site.Row,
                reserve = site.Reserve,
            });

        var squadDtos = new List<object>();
        foreach ((string name, int col, int row) in squads ?? Array.Empty<(string, int, int)>())
            squadDtos.Add(new { name, owner = "player", col, row });
        foreach ((string name, int col, int row) in enemySquads ?? Array.Empty<(string, int, int)>())
            squadDtos.Add(new { name, owner = "enemy", col, row });
        foreach ((string name, int col, int row, string type) in
                 typedSquads ?? Array.Empty<(string, int, int, string)>())
            squadDtos.Add(new { name, owner = "player", col, row, type });
        foreach ((string name, int col, int row, string type) in
                 typedEnemySquads ?? Array.Empty<(string, int, int, string)>())
            squadDtos.Add(new { name, owner = "enemy", col, row, type });

        var payload = new
        {
            schemaVersion = 1,
            name = "Test Map",
            width,
            height,
            offset = "odd-r",
            terrainRows = rows,
            sites = siteDtos.ToArray(),
            roads = roads ?? new List<List<int[]>>(),
            squads = squadDtos.ToArray(),
        };

        string json = JsonSerializer.Serialize(payload);
        return HexMap.LoadFromJson(json, Balance);
    }

    public static Simulation MakeSimulation(
        string[] rows,
        (string Name, int Col, int Row)[]? squads = null,
        List<List<int[]>>? roads = null,
        (string Name, int Col, int Row)[]? enemySquads = null,
        TestSite[]? sites = null,
        (string Name, int Col, int Row, string Type)[]? typedSquads = null,
        (string Name, int Col, int Row, string Type)[]? typedEnemySquads = null)
    {
        HexMap map = MakeMap(rows, squads, roads, enemySquads, sites, typedSquads, typedEnemySquads);
        return new Simulation(Balance, map, seed: 7);
    }
}
