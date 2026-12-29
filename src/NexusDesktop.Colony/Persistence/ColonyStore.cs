namespace NexusDesktop.Colony.Persistence;

/// <param name="Colony">Null when neither the file nor its backup could be read.</param>
public sealed record ColonyLoadResult(ColonySim? Colony, bool FromBackup, IReadOnlyList<string> Problems);

/// <summary>
/// The colony's file. Saves are atomic and keep the previous file as .bak. A file that can't be read is left where it
/// is: a colony that grew for weeks must never be replaced by an empty one without the user knowing.
/// </summary>
public sealed class ColonyStore
{
    public string FilePath { get; }
    public string BackupPath => FilePath + ".bak";
    bool _fileIsGood;

    public ColonyStore(string filePath) => FilePath = filePath;

    public bool Exists => File.Exists(FilePath) || File.Exists(BackupPath);

    public ColonyLoadResult Load()
    {
        var problems = new List<string>();
        _fileIsGood = false;
        if (TryRead(FilePath, problems) is { } colony) { _fileIsGood = true; return new(colony, false, problems); }
        return TryRead(BackupPath, problems) is { } backup ? new(backup, true, problems) : new(null, false, problems);
    }

    public void Save(ColonySim colony)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        var tmp = FilePath + ".tmp";
        using (var f = File.Create(tmp))
        {
            ColonyFormat.Write(colony, f);
            f.Flush(flushToDisk: true);
        }
        if (File.Exists(FilePath) && (_fileIsGood || TryRead(FilePath, new()) != null)) File.Replace(tmp, FilePath, BackupPath, ignoreMetadataErrors: true);
        else
        {
            // a damaged file must not push the good backup out; it is kept aside
            if (File.Exists(FilePath)) File.Move(FilePath, $"{FilePath}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
            File.Move(tmp, FilePath);
        }
        _fileIsGood = true;
    }

    static ColonySim? TryRead(string path, List<string> problems)
    {
        if (!File.Exists(path)) return null;
        try { using var f = File.OpenRead(path); return ColonyFormat.Read(f); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            problems.Add($"{Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }
}
