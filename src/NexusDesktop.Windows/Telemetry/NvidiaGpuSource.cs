using System.Runtime.InteropServices;
using NexusDesktop.Core.Logging;
using NexusDesktop.Core.Telemetry;

namespace NexusDesktop.Windows.Telemetry;

/// <summary>
/// gpu.util (%), gpu.mem.used / gpu.mem.total (MB), gpu.power / gpu.power.limit (W), gpu.temp (°C) from NVIDIA's NVML (nvml.dll ships with the driver,
/// works without admin). On machines without it, every channel reports unavailable.
/// </summary>
public sealed class NvidiaGpuSource : ITelemetrySource, IDisposable
{
    IntPtr _device;
    bool _initTried, _ok;

    public string Name => "nvidia-gpu";
    public IReadOnlyCollection<string> Channels { get; } = new[] { "gpu.util", "gpu.mem.used", "gpu.mem.total", "gpu.temp", "gpu.power", "gpu.power.limit" };
    public TimeSpan Interval => TimeSpan.FromSeconds(1);

    public IEnumerable<Reading> Sample()
    {
        if (!_initTried) Init();
        if (!_ok) return Channels.Select(c => new Reading(c, null));

        var list = new List<Reading>(4);
        list.Add(new("gpu.util", nvmlDeviceGetUtilizationRates(_device, out var u) == 0 ? u.Gpu : null));
        if (nvmlDeviceGetMemoryInfo(_device, out var m) == 0)
        {
            list.Add(new("gpu.mem.used", Math.Round(m.Used / 1048576.0)));
            list.Add(new("gpu.mem.total", Math.Round(m.Total / 1048576.0)));
        }
        else { list.Add(new("gpu.mem.used", null)); list.Add(new("gpu.mem.total", null)); }
        list.Add(new("gpu.temp", nvmlDeviceGetTemperature(_device, 0 /* NVML_TEMPERATURE_GPU */, out uint t) == 0 ? t : null));
        // board power draw and the limit the driver enforces, both reported in milliwatts
        list.Add(new("gpu.power", nvmlDeviceGetPowerUsage(_device, out uint mw) == 0 ? Math.Round(mw / 1000.0) : null));
        list.Add(new("gpu.power.limit", nvmlDeviceGetEnforcedPowerLimit(_device, out uint lim) == 0 ? Math.Round(lim / 1000.0) : null));
        return list;
    }

    void Init()
    {
        _initTried = true;
        try
        {
            int r = nvmlInit_v2();
            if (r != 0) { Log.Info($"NVML not available (code {r}); GPU telemetry disabled"); return; }
            r = nvmlDeviceGetHandleByIndex_v2(0, out _device);
            _ok = r == 0;
            Log.Info(_ok ? "NVML GPU telemetry ready" : $"NVML: no GPU 0 (code {r})");
        }
        catch (DllNotFoundException) { Log.Info("nvml.dll not found (no NVIDIA driver); GPU telemetry disabled"); }
        catch (EntryPointNotFoundException ex) { Log.Warn("NVML entry point missing: " + ex.Message); }
    }

    public void Dispose()
    {
        if (_ok) try { nvmlShutdown(); } catch { }
        _ok = false;
    }

    [StructLayout(LayoutKind.Sequential)] struct NvmlUtilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct NvmlMemory { public ulong Total, Free, Used; }

    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization u);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory m);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
}
