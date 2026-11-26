using System.Runtime.InteropServices;
using System.Text;

namespace ComfyLauncher.Services;

public sealed record GpuStats(int Index, string Name, double Utilization, double MemoryUsedGb, double MemoryTotalGb,
    int Temperature);

internal static class Nvml
{
    private const int Success = 0;
    private const uint TemperatureGpu = 0;

    private static bool _initialized;

    public static bool Initialize()
    {
        if (_initialized)
            return true;
        try
        {
            _initialized = NvmlInit() == Success;
        }
        catch (DllNotFoundException)
        {
            _initialized = false;
        }
        catch (EntryPointNotFoundException)
        {
            _initialized = false;
        }

        return _initialized;
    }

    public static IReadOnlyList<GpuStats> Read()
    {
        if (!_initialized || NvmlDeviceGetCount(out var count) != Success)
            return [];

        var result = new List<GpuStats>((int)count);
        for (uint index = 0; index < count; index++)
        {
            if (NvmlDeviceGetHandleByIndex(index, out var handle) != Success)
                continue;
            if (NvmlDeviceGetUtilizationRates(handle, out var utilization) != Success)
                continue;
            if (NvmlDeviceGetMemoryInfo(handle, out var memory) != Success)
                continue;

            var name = new StringBuilder(128);
            NvmlDeviceGetName(handle, name, name.Capacity);
            var temperature = 0u;
            NvmlDeviceGetTemperature(handle, TemperatureGpu, out temperature);

            result.Add(new GpuStats(
                (int)index,
                name.ToString(),
                utilization.Gpu,
                memory.Used / 1024d / 1024d / 1024d,
                memory.Total / 1024d / 1024d / 1024d,
                (int)temperature));
        }

        return result;
    }

    public static void Shutdown()
    {
        if (!_initialized)
            return;
        NvmlShutdown();
        _initialized = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    private static extern int NvmlInit();

    [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")]
    private static extern int NvmlShutdown();

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")]
    private static extern int NvmlDeviceGetCount(out uint count);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static extern int NvmlDeviceGetHandleByIndex(uint index, out IntPtr device);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")]
    private static extern int NvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo")]
    private static extern int NvmlDeviceGetMemoryInfo(IntPtr device, out MemoryInfo memory);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
    private static extern int NvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint temperature);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName", CharSet = CharSet.Ansi)]
    private static extern int NvmlDeviceGetName(IntPtr device, StringBuilder name, int length);
}
