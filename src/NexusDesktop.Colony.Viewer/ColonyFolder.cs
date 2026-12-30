using NexusDesktop.Colony.Persistence;

namespace NexusDesktop.Colony.Viewer;

/// <summary>A folder of saved colonies to look at one after the other, such as a training leaves behind. They are only read.</summary>
sealed class ColonyFolder(string path)
{
    public string[] Names => Directory.Exists(path)
        ? Directory.GetFiles(path, "*.nxcl").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal).ToArray() : [];

    /// <summary>Only what is in the folder can be opened, whatever the page asks for.</summary>
    public (ColonySim? Colony, string Problem) Open(string name)
    {
        if (!Names.Contains(name)) return (null, $"there is no colony {name}");
        var loaded = new ColonyStore(Path.Combine(path, name + ".nxcl")).Load();
        return (loaded.Colony, string.Join(" ", loaded.Problems));
    }
}
