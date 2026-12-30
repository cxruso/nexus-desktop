using System.Diagnostics;
using System.Net;
using NexusDesktop.Colony;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.Viewer;

const string usage = """
    Shows an ant colony in the browser, without the room.

      --file <path>    the colony to open and to save to (made on the first save if it is not there yet)
      --folder <path>  saved colonies to choose from on the page, such as the "kinds" of a training; they are not changed
      --seed <number>  the seed of a new colony (default 1)
      --port <number>  default 5210
      --no-browser     only print the address
    """;

string? file = null, folderPath = null;
ulong seed = 1;
int port = 5210;
bool browser = true;
for (int i = 0; i < args.Length; i++)
{
    string? value = i + 1 < args.Length ? args[i + 1] : null;
    switch (args[i])
    {
        case "--file" when value != null: file = value; i++; break;
        case "--folder" when value != null: folderPath = value; i++; break;
        case "--seed" when ulong.TryParse(value, out seed): i++; break;
        case "--port" when int.TryParse(value, out port) && port is > 0 and < 65536: i++; break;
        case "--no-browser": browser = false; break;
        default: Console.Error.WriteLine(usage); return 1;
    }
}

var store = file == null ? null : new ColonyStore(file);
ColonySim? colony = null;
if (store is { Exists: true })
{
    var loaded = store.Load();
    foreach (var p in loaded.Problems) Console.Error.WriteLine(p);
    if (loaded.Colony == null) { Console.Error.WriteLine("The colony could not be opened. The file was left as it is."); return 1; }
    if (loaded.FromBackup) Console.WriteLine("Opened the previous save instead.");
    colony = loaded.Colony;
}

ColonyFolder? folder = null;
if (folderPath != null)
{
    if (file != null) { Console.Error.WriteLine("Either --file or --folder."); return 1; }
    folder = new ColonyFolder(folderPath);
    if (folder.Names.Length == 0) { Console.Error.WriteLine($"There are no colonies in {folderPath}."); return 1; }
    (colony, var problem) = folder.Open(folder.Names[0]);
    if (colony == null) { Console.Error.WriteLine(problem); return 1; }
}

using var runner = new ColonyRunner(colony ?? DemoTerrarium.New(seed));
using var server = new ViewerServer(runner, store, folder, port);
try { server.Start(); }
catch (HttpListenerException ex) { Console.Error.WriteLine($"Port {port} can't be used ({ex.Message}). Try another with --port."); return 1; }

Console.WriteLine($"The colony is at {server.Address}   (Ctrl+C ends it; unsaved changes are lost)");
if (browser)
    try { Process.Start(new ProcessStartInfo(server.Address) { UseShellExecute = true }); }
    catch (Exception) { Console.WriteLine("The browser did not open; use the address above."); }

using var end = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; end.Set(); };
end.Wait();
return 0;
