using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace SPrimePC.Core.Tools;

public sealed record SystemSnapshot(double Cpu, double Ram, long RamUsed, long RamTotal, double DownloadPerSecond, double UploadPerSecond, int? Battery, TimeSpan Uptime);
public sealed record ProcessUse(string Name, long Memory, int Count) { public string MemoryText => Sizes.Format(Memory); }

public sealed class SystemMonitor
{
    long _idle, _total, _received, _sent, _stamp;

    public SystemSnapshot Read()
    {
        GetSystemTimes(out var idle, out var kernel, out var user);
        var total = kernel + user; // kernel time already includes idle time
        var cpu = _total == 0 || total == _total ? 0 : 1 - (double)(idle - _idle) / (total - _total);
        (_idle, _total) = (idle, total);

        var memory = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref memory);

        long received = 0, sent = 0;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var s = n.GetIPStatistics();
            received += s.BytesReceived;
            sent += s.BytesSent;
        }
        var now = Stopwatch.GetTimestamp();
        var seconds = _stamp == 0 ? 0 : Stopwatch.GetElapsedTime(_stamp, now).TotalSeconds;
        var down = seconds > 0 ? Math.Max(0, received - _received) / seconds : 0;
        var up = seconds > 0 ? Math.Max(0, sent - _sent) / seconds : 0;
        (_received, _sent, _stamp) = (received, sent, now);

        GetSystemPowerStatus(out var power);
        int? battery = power.BatteryFlag is 128 or 255 || power.BatteryLifePercent > 100 ? null : power.BatteryLifePercent;
        var used = (long)(memory.TotalPhys - memory.AvailPhys);
        return new(Math.Clamp(cpu, 0, 1), memory.TotalPhys == 0 ? 0 : (double)used / memory.TotalPhys, used, (long)memory.TotalPhys,
            down, up, battery, TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    public static List<ProcessUse> TopProcesses(int count)
    {
        var processes = Process.GetProcesses();
        try
        {
            return [.. processes.GroupBy(p => p.ProcessName).Select(g => new ProcessUse(g.Key, g.Sum(p => p.WorkingSet64), g.Count()))
                .OrderByDescending(p => p.Memory).Take(count)];
        }
        finally { foreach (var p in processes) p.Dispose(); }
    }

    public static bool PluggedIn => GetSystemPowerStatus(out var power) && power.AcLine == 1;

    public static TimeSpan IdleTime()
    {
        var info = new LASTINPUTINFO { Size = 8 };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }
    [StructLayout(LayoutKind.Sequential)]
    struct POWER { public byte AcLine, BatteryFlag, BatteryLifePercent, SystemFlag; public int LifeTime, FullLifeTime; }
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint Size, Time; }

    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
    [DllImport("kernel32")] static extern bool GetSystemPowerStatus(out POWER status);
    [DllImport("user32")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
