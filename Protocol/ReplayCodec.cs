using System.Text.Json;
using System.Text.Json.Serialization;

namespace BreadAndPowder.Protocol;

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        MaxDepth = 16,
    };

    public static string Serialize<T>(T value) =>
        JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options);
}

public static class ReplayCodec
{
    public static void Save(string path, ReplayFile replay)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string json = ProtocolJson.Serialize(replay);
        string temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
    }

    public static ReplayFile Load(string path)
    {
        string json = File.ReadAllText(path);
        ReplayFile replay = ProtocolJson.Deserialize<ReplayFile>(json)
            ?? throw new InvalidDataException("replay is empty");
        if (replay.FormatVersion != ReplayFile.CurrentFormatVersion)
            throw new InvalidDataException(
                $"unsupported replay format {replay.FormatVersion} (expected {ReplayFile.CurrentFormatVersion})");
        return replay;
    }
}
