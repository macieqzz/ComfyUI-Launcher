using System.Runtime.InteropServices;

namespace ComfyLauncher.Services;

public sealed record StatsSnapshot(double CpuPercent, double RamUsedGb, double RamTotalGb,
    IReadOnlyList<GpuStats> Gpus);

public sealed class StatsService : IDisposable
{
    private readonly Timer _timer;
    private ulong _previousIdle;
    private ulong _previousKernel;
    private ulong _previousUser;
    private bool _sampled;

    public event Action<StatsSnapshot>? Updated;

    public StatsService()
    {
        Nvml.Initialize();
        _timer = new Timer(_ => Sample(), null, 1000, 1500);
    }

    private void Sample()
    {
        Updated?.Invoke(ReadSnapshot());
    }

    private StatsSnapshot ReadSnapshot()
    {
        var cpu = ReadCpu();
        var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref memory))
            return new StatsSnapshot(cpu, 0, 0, Nvml.Read());

        var total = memory.TotalPhys / 1024d / 1024d / 1024d;
        var used = (memory.TotalPhys - memory.AvailPhys) / 1024d / 1024d / 1024d;
        return new StatsSnapshot(cpu, used, total, Nvml.Read());
    }

    private double ReadCpu()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        var idleTime = ToUInt64(idle);
        var kernelTime = ToUInt64(kernel);
        var userTime = ToUInt64(user);

        if (!_sampled)
        {
            _previousIdle = idleTime;
            _previousKernel = kernelTime;
            _previousUser = userTime;
            _sampled = true;
            return 0;
        }

        var idleDelta = idleTime - _previousIdle;
        var kernelDelta = kernelTime - _previousKernel;
        var userDelta = userTime - _previousUser;
        _previousIdle = idleTime;
        _previousKernel = kernelTime;
        _previousUser = userTime;

        var total = kernelDelta + userDelta;
        return total == 0 ? 0 : Math.Round((total - idleDelta) * 100d / total, 1);
    }

    private static ulong ToUInt64(FileTime time) => ((ulong)time.High << 32) | time.Low;

    public void Dispose()
    {
        _timer.Dispose();
        Nvml.Shutdown();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
