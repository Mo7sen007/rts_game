namespace BreadAndPowder.Protocol;

/// <summary>Diagnostic written when two clients disagree about simulation state.</summary>
public sealed class DesyncFile
{
    public int FormatVersion { get; set; } = 1;
    public string CreatedUtc { get; set; } = string.Empty;
    public long Tick { get; set; }
    public ulong LocalHash { get; set; }
    public ulong RemoteHash { get; set; }
    public string Reason { get; set; } = string.Empty;
    public ReplayFile Replay { get; set; } = new();
}

public static class DesyncReport
{
    public static string Save(
        string path,
        ReplayFile replay,
        long tick,
        ulong localHash,
        ulong remoteHash,
        string reason)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var file = new DesyncFile
        {
            CreatedUtc = DateTime.UtcNow.ToString("O"),
            Tick = tick,
            LocalHash = localHash,
            RemoteHash = remoteHash,
            Reason = reason,
            Replay = replay,
        };
        File.WriteAllText(path, ProtocolJson.Serialize(file));
        return path;
    }
}
