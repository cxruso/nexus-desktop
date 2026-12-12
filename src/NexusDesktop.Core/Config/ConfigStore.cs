using System.Text.Json;
using System.Text.Json.Serialization;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Core.Config;

public enum ConfigSource { File, Backup, Defaults }

public sealed record ConfigLoadResult(RoomConfig Config, ConfigSource Source, IReadOnlyList<string> Problems);

/// <summary>
/// Reads and writes room.json. Never leaves the app without a usable config:
/// file -> last good backup -> built-in defaults. Saves are atomic and keep the previous good file as .bak.
/// </summary>
public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    public string FilePath { get; }
    public string BackupPath => FilePath + ".bak";

    public ConfigStore(string filePath) => FilePath = filePath;

    public ConfigLoadResult Load()
    {
        var problems = new List<string>();
        if (!File.Exists(FilePath))
        {
            var d = DefaultRoom.Create();
            try { Save(d); Log.Info($"config: created default room at {FilePath}"); }
            catch (Exception ex) { problems.Add($"could not write default config: {ex.Message}"); }
            return new(d, ConfigSource.Defaults, problems);
        }

        var (cfg, errs) = TryRead(FilePath);
        if (cfg != null) return new(cfg, ConfigSource.File, problems);
        problems.AddRange(errs.Select(x => $"room.json: {x}"));

        var (bak, bakErrs) = File.Exists(BackupPath) ? TryRead(BackupPath) : (null, new List<string> { "no backup" });
        if (bak != null)
        {
            problems.Add("using the last good copy (room.json.bak); room.json was left untouched so you can fix it");
            return new(bak, ConfigSource.Backup, problems);
        }
        problems.AddRange(bakErrs.Select(x => $"room.json.bak: {x}"));
        problems.Add("using built-in defaults; room.json was left untouched so you can fix it");
        return new(DefaultRoom.Create(), ConfigSource.Defaults, problems);
    }

    public static (RoomConfig? Config, List<string> Errors) TryRead(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            if (text.Length > 4 * 1024 * 1024) return (null, new() { "file is larger than 4 MB" });
            var cfg = JsonSerializer.Deserialize<RoomConfig>(text, Json);
            var errors = ConfigValidator.Validate(cfg);
            return errors.Count == 0 ? (cfg, errors) : (null, errors);
        }
        catch (JsonException ex) { return (null, new() { $"not valid JSON (line {ex.LineNumber + 1}, position {ex.BytePositionInLine}): {ex.Message}" }); }
        catch (Exception ex) { return (null, new() { ex.Message }); }
    }

    /// <summary>Validates, then writes atomically. The file being replaced becomes room.json.bak (it was valid when written).</summary>
    public void Save(RoomConfig config)
    {
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0) throw new InvalidOperationException("refusing to save an invalid config: " + string.Join("; ", errors));
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, Json));
        if (File.Exists(FilePath) && TryRead(FilePath).Config != null) File.Replace(tmp, FilePath, BackupPath, ignoreMetadataErrors: true);
        else File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>Writes the defaults. The current file is kept as room.json.before-reset-yyyyMMdd-HHmmss.</summary>
    public RoomConfig ResetToDefaults()
    {
        if (File.Exists(FilePath)) File.Copy(FilePath, $"{FilePath}.before-reset-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
        if (File.Exists(FilePath)) File.Delete(FilePath);
        var d = DefaultRoom.Create();
        Save(d);
        return d;
    }
}
