using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace WillowTools.Core.Widgets;

/// <summary>
/// Lightweight system metrics provider (no external counters required).
/// </summary>
internal static class SystemMetrics
{
    private static ulong _lastIdle;
    private static ulong _lastKernel;
    private static ulong _lastUser;
    private static int _hasLast; // 0 or 1, used with Interlocked

    // Cached DriveInfo for the system drive to avoid recreation every tick
    private static readonly DriveInfo s_systemDrive;

    static SystemMetrics()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            s_systemDrive = new DriveInfo(root);
        }
        catch
        {
            s_systemDrive = null!;
        }
    }

    public static SystemMetricsSnapshot Capture()
    {
        var (cpu, ramUsed, ramTotal) = GetCpuAndMemory();
        var ramPercent = ramTotal == 0 ? 0 : ramUsed / ramTotal * 100.0;

        double diskFree = 0;
        double diskTotal = 0;
        try
        {
            if (s_systemDrive != null)
            {
                diskFree = s_systemDrive.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0;
                diskTotal = s_systemDrive.TotalSize / 1024.0 / 1024.0 / 1024.0;
            }
        }
        catch
        {
            // Disk metrics are best-effort.
        }

        var diskPercent = diskTotal == 0 ? 0 : (diskTotal - diskFree) / diskTotal * 100.0;

        return new SystemMetricsSnapshot(
            Math.Clamp(cpu, 0, 100),
            ramUsed,
            ramTotal,
            Math.Clamp(ramPercent, 0, 100),
            diskFree,
            diskTotal,
            Math.Clamp(diskPercent, 0, 100));
    }

    public static double GetCpuPercent()
    {
        var (cpu, _, _) = GetCpuAndMemory();
        return Math.Clamp(cpu, 0, 100);
    }

    public static double GetMemoryUsedGb()
    {
        var (_, used, _) = GetCpuAndMemory();
        return used;
    }

    private static (double CpuPercent, double UsedGb, double TotalGb) GetCpuAndMemory()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return (0, 0, 0);
        }

        var idleValue = ToUInt64(idle);
        var kernelValue = ToUInt64(kernel);
        var userValue = ToUInt64(user);

        var cpu = 0.0;
        if (Interlocked.CompareExchange(ref _hasLast, 1, 0) == 1)
        {
            // Use local copies to avoid race conditions between reads
            var lastIdle = Volatile.Read(ref _lastIdle);
            var lastKernel = Volatile.Read(ref _lastKernel);
            var lastUser = Volatile.Read(ref _lastUser);

            var idleDelta = idleValue - lastIdle;
            var kernelDelta = kernelValue - lastKernel;
            var userDelta = userValue - lastUser;
            var total = kernelDelta + userDelta;
            if (total > 0)
            {
                cpu = (total - idleDelta) * 100.0 / total;
            }
        }

        Volatile.Write(ref _lastIdle, idleValue);
        Volatile.Write(ref _lastKernel, kernelValue);
        Volatile.Write(ref _lastUser, userValue);

        var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        var usedGb = 0.0;
        var totalGb = 0.0;
        if (GlobalMemoryStatusEx(ref memory))
        {
            totalGb = memory.ullTotalPhys / 1024.0 / 1024.0 / 1024.0;
            usedGb = (memory.ullTotalPhys - memory.ullAvailPhys) / 1024.0 / 1024.0 / 1024.0;
        }

        return (cpu, usedGb, totalGb);
    }

    private static ulong ToUInt64(FILETIME time)
    {
        return ((ulong)(uint)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public int dwLowDateTime;
        public int dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }
}

public record SystemMetricsSnapshot(
    double CpuPercent,
    double RamUsedGb,
    double RamTotalGb,
    double RamPercent,
    double DiskFreeGb,
    double DiskTotalGb,
    double DiskPercent);
