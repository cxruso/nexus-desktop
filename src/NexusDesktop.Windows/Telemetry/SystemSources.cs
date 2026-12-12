using System.Net.NetworkInformation;
using NexusDesktop.Core.Telemetry;
using static NexusDesktop.Windows.Native.Win32;

namespace NexusDesktop.Windows.Telemetry;

/// <summary>
/// cpu.total (% of all cores, from GetSystemTimes deltas). cpu.temp is always unavailable: reading Ryzen temperatures
/// needs a kernel driver (admin), which this project avoids.
/// </summary>
public sealed class CpuSource : ITelemetrySource
{
    ulong _idle, _kernel, _user;
    public string Name => "cpu";
    public IReadOnlyCollection<string> Channels { get; } = new[] { "cpu.total", "cpu.temp" };
    public TimeSpan Interval => TimeSpan.FromSeconds(1);

    public IEnumerable<Reading> Sample()
    {
        GetSystemTimes(out var i, out var k, out var u);
        ulong di = i.Value - _idle, dk = k.Value - _kernel, du = u.Value - _user;
        bool first = _idle == 0;
        _idle = i.Value; _kernel = k.Value; _user = u.Value;
        double? pct = first || dk + du == 0 ? null : Math.Round(100.0 * (dk + du - di) / (dk + du), 1); // kernel time includes idle
        yield return new("cpu.total", pct);
        yield return new("cpu.temp", null);
    }
}

/// <summary>mem.used (%), mem.usedGB, mem.totalGB.</summary>
public sealed class MemorySource : ITelemetrySource
{
    public string Name => "memory";
    public IReadOnlyCollection<string> Channels { get; } = new[] { "mem.used", "mem.usedGB", "mem.totalGB" };
    public TimeSpan Interval => TimeSpan.FromSeconds(2);

    public IEnumerable<Reading> Sample()
    {
        var m = new MEMORYSTATUSEX { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) throw new InvalidOperationException("GlobalMemoryStatusEx failed");
        double total = m.TotalPhys / 1073741824.0, used = (m.TotalPhys - m.AvailPhys) / 1073741824.0;
        yield return new("mem.used", Math.Round(100 * used / total, 1));
        yield return new("mem.usedGB", Math.Round(used, 2));
        yield return new("mem.totalGB", Math.Round(total, 1));
    }
}

/// <summary>disk.&lt;letter&gt;.used (%) for fixed drives, e.g. disk.c.used.</summary>
public sealed class DiskSource : ITelemetrySource
{
    readonly string[] _drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
        .Select(d => d.Name.Substring(0, 1).ToLowerInvariant()).ToArray();
    public string Name => "disk";
    public IReadOnlyCollection<string> Channels { get; }
    public DiskSource() => Channels = _drives.Select(d => $"disk.{d}.used").ToArray();
    public TimeSpan Interval => TimeSpan.FromSeconds(30);

    public IEnumerable<Reading> Sample()
    {
        foreach (var d in _drives)
        {
            double? v = null;
            try { var di = new DriveInfo(d); if (di.IsReady) v = Math.Round(100.0 * (di.TotalSize - di.TotalFreeSpace) / di.TotalSize, 1); } catch { }
            yield return new($"disk.{d}.used", v);
        }
    }
}

/// <summary>net.down / net.up in bytes per second, summed over active non-loopback interfaces.</summary>
public sealed class NetworkSource : ITelemetrySource
{
    long _rx, _tx;
    DateTime _at;
    public string Name => "network";
    public IReadOnlyCollection<string> Channels { get; } = new[] { "net.down", "net.up" };
    public TimeSpan Interval => TimeSpan.FromSeconds(1);

    public IEnumerable<Reading> Sample()
    {
        long rx = 0, tx = 0;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var s = n.GetIPStatistics();
            rx += s.BytesReceived; tx += s.BytesSent;
        }
        var now = DateTime.UtcNow;
        double secs = (now - _at).TotalSeconds;
        bool first = _at == default;
        double? down = first || secs <= 0 ? null : Math.Max(0, Math.Round((rx - _rx) / secs));
        double? up = first || secs <= 0 ? null : Math.Max(0, Math.Round((tx - _tx) / secs));
        _rx = rx; _tx = tx; _at = now;
        yield return new("net.down", down);
        yield return new("net.up", up);
    }
}
