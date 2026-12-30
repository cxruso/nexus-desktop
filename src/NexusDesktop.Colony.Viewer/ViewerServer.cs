using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Viewer;

/// <summary>
/// The page and its questions. Only this computer can reach it, and only its own page may change anything: a website
/// open in the same browser could otherwise send commands here too.
/// </summary>
sealed class ViewerServer : IDisposable
{
    const int MaxBody = 4096;

    readonly ColonyRunner _runner;
    readonly ColonyStore? _store;
    readonly ColonyFolder? _folder;
    readonly HttpListener _listener = new();
    readonly byte[] _page;

    public string Address { get; }

    public ViewerServer(ColonyRunner runner, ColonyStore? store, ColonyFolder? folder, int port)
    {
        _runner = runner; _store = store; _folder = folder;
        Address = $"http://localhost:{port}/";
        _listener.Prefixes.Add(Address);
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("viewer.html")!;
        var m = new MemoryStream();
        s.CopyTo(m);
        _page = m.ToArray();
    }

    public void Start()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                _ = Task.Run(() => Answer(c));
            }
        });
    }

    async Task Answer(HttpListenerContext c)
    {
        try
        {
            var (status, type, body) = await Handle(c.Request);
            c.Response.StatusCode = status;
            c.Response.ContentType = type;
            c.Response.Headers["Cache-Control"] = "no-store";
            c.Response.ContentLength64 = body.Length;
            await c.Response.OutputStream.WriteAsync(body);
            c.Response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { }   // the page was closed
    }

    static (int, string, byte[]) Text(int status, string text) => (status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));

    async Task<(int Status, string Type, byte[] Body)> Handle(HttpListenerRequest r)
    {
        var origin = Address.TrimEnd('/');
        if (r.Url is not { } url || $"http://{r.UserHostName}" != origin) return Text(403, "not from here");
        try
        {
            if (r.HttpMethod == "GET")
            {
                if (url.AbsolutePath == "/") return (200, "text/html; charset=utf-8", _page);
                if (url.AbsolutePath == "/colonies") return (200, "application/json", JsonSerializer.SerializeToUtf8Bytes(_folder?.Names ?? []));
                if (url.AbsolutePath != "/frame") return Text(404, "nothing here");
                int.TryParse(r.QueryString["enclosure"], out var enclosure);
                long.TryParse(r.QueryString["ant"], out var ant);
                var frame = await _runner.Ask(s => Frame.Take(s, _runner, enclosure, r.QueryString["field"], ant));
                return frame == null ? Text(204, "") : (200, "application/octet-stream", frame);
            }
            if (r.HttpMethod != "POST") return Text(405, "GET or POST");
            if (r.Headers["Origin"] != origin) return Text(403, "not from here");
            if (r.ContentLength64 is < 0 or > MaxBody) return Text(413, "too long");
            using var json = await JsonDocument.ParseAsync(r.InputStream);
            return await Change(url.AbsolutePath, json.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentException) { return Text(400, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Text(500, ex.Message); }
    }

    async Task<(int, string, byte[])> Change(string path, JsonElement j)
    {
        switch (path)
        {
            case "/run":
                double speed = j.GetProperty("speed").GetDouble();
                if (speed is not (>= 0 and <= 10_000)) return Text(400, "speed is 0 to 10000");
                await _runner.SetSpeed(speed, j.GetProperty("paused").GetBoolean());
                return Text(200, "");
            case "/step":
                await _runner.StepOnce();
                return Text(200, "");
            case "/command":
                var command = Command(j);
                await _runner.Ask(s => { s.Enqueue(command); return 0; });
                return Text(200, "");
            case "/open":
                if (_folder == null) return Text(400, "start the viewer with --folder <path> to choose a colony");
                var (other, problem) = _folder.Open(j.GetProperty("name").GetString() ?? "");
                if (other == null) return Text(400, problem);
                await _runner.Show(other);
                return Text(200, "");
            case "/save":
                if (_store == null) return Text(400, "start the viewer with --file <path> to save");
                await _runner.Ask(s => { _store.Save(s); return 0; });
                return Text(200, $"saved to {_store.FilePath}");
            default: return Text(404, "nothing here");
        }
    }

    /// <summary>What a click with one of the page's tools means. The colony itself refuses what is impossible.</summary>
    static ColonyCommand Command(JsonElement j)
    {
        int enclosure = j.GetProperty("enclosure").GetInt32();
        if (j.GetProperty("tool").GetString() == "climate")
            return new SetClimate(enclosure, new Climate(j.GetProperty("temperature").GetSingle(), j.GetProperty("humidity").GetSingle(), j.GetProperty("light").GetSingle()));

        if (j.GetProperty("tool").GetString() == "pace") return new SetPace(j.GetProperty("pace").GetSingle());
        if (j.GetProperty("tool").GetString() == "nature") return new SetNature(enclosure, j.GetProperty("on").GetBoolean() ? Nature.Default : default);

        if (j.GetProperty("tool").GetString() == "fill") return new FillDish(j.GetProperty("dish").GetInt64());
        if (j.GetProperty("tool").GetString() == "undish") return new RemoveDish(j.GetProperty("dish").GetInt64());

        float x = j.GetProperty("x").GetSingle(), y = j.GetProperty("y").GetSingle();
        int size = Math.Clamp(j.GetProperty("size").GetInt32(), 1, 40);
        SetMaterial Brush(Material m) => new(enclosure, (int)MathF.Floor(x) - size / 2, (int)MathF.Floor(y) - size / 2, size, size, m);
        return j.GetProperty("tool").GetString() switch
        {
            "dig" => Brush(Material.Open),
            "soil" => Brush(Material.Soil),
            "stone" => Brush(Material.Stone),
            "sugar" => new AddFood(enclosure, x, y, FoodKind.Sugar, 40),
            "protein" => new AddFood(enclosure, x, y, FoodKind.Protein, 40),
            "water" => new AddDish(enclosure, x, y),
            "ants" => new AddAnts(enclosure, x, y, Caste.Worker, 10),
            var other => throw new ArgumentException($"unknown tool {other}"),
        };
    }

    public void Dispose() => _listener.Close();
}
