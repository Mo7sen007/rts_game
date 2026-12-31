using BreadAndPowder.Protocol;
using BreadAndPowder.Sim;
using System.Text;

if (args.Length == 0)
{
    Console.WriteLine("usage: ReplayTool <replay.json> [data-dir]");
    return 2;
}

string replayPath = args[0];
string dataDir = args.Length > 1
    ? args[1]
    : Directory.Exists("Game/data") ? "Game/data"
    : Directory.Exists("data") ? "data"
    : "Game/data";

string balancePath = Path.Combine(dataDir, "balance.json");
ReplayFile replay = ReplayCodec.Load(replayPath);

Console.WriteLine($"replay {replayPath}");
Console.WriteLine($"  game {replay.GameVersion} · map {replay.MapKey} · seed {replay.Seed} · " +
                  $"{replay.Commands.Count} commands · ticks {replay.EndedTick} · result {replay.Result}");

if (!File.Exists(balancePath))
{
    Console.WriteLine($"  ERROR: balance not found at {balancePath}");
    return 1;
}

string mapPath = Path.Combine(dataDir, "maps", replay.MapKey + ".json");
if (!File.Exists(mapPath))
{
    Console.WriteLine($"  ERROR: map not found at {mapPath}");
    return 1;
}

string balanceHash = Hashes.Sha256File(balancePath);
string mapHash = Hashes.Sha256File(mapPath);
if (balanceHash != replay.BalanceHash)
    Console.WriteLine($"  WARNING: balance hash {balanceHash} != replay {replay.BalanceHash}");
if (mapHash != replay.MapHash)
    Console.WriteLine($"  WARNING: map hash {mapHash} != replay {replay.MapHash}");

Balance balance = Balance.LoadFromJson(File.ReadAllText(balancePath));
HexMap map = HexMap.LoadFromJson(File.ReadAllText(mapPath), balance);
ReplayVerifyResult result = ReplayVerifier.Verify(replay, balance, map);

if (result.Success)
{
    Console.WriteLine($"  OK · final hash {result.ActualHash:x16}");
    return 0;
}

Console.WriteLine($"  DESYNC at tick {result.Tick}: {result.Message}");
Console.WriteLine($"    expected {result.ExpectedHash:x16}");
Console.WriteLine($"    actual   {result.ActualHash:x16}");
string diagnostic = replayPath + ".desync.json";
DesyncReport.Save(diagnostic, replay, result.Tick, result.ActualHash,
    result.ExpectedHash, result.Message);
Console.WriteLine($"  diagnostic saved to {diagnostic}");
return 1;
