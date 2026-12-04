using System.Windows.Media;

namespace Pulse.Services;

public sealed class Snapshot
{
    public DateTime Time { get; init; }
    public double Interval { get; init; }
    public required CpuSample Cpu { get; init; }
    public required MemSample Mem { get; init; }
    public required List<DiskSample> Disks { get; init; }
    public required List<NetSample> Nets { get; init; }
    public required List<GpuSample> Gpus { get; init; }
    public required List<ProcSample> Procs { get; init; }
    public required PowerSample Power { get; init; }
}

public sealed class PowerSample
{
    public double? CpuPackageW, CpuCoresW, GpuW, BatteryRateW, BatteryPercent;
    public string GpuName = "";
    public bool HasBattery, OnAc = true;
    public double TotalW;
    public string Source = "";
    public bool Available => CpuPackageW != null || GpuW != null || (HasBattery && BatteryRateW is < 0);
}

public sealed class CpuSample
{
    public double Total;
    public double[] Cores = [];
    public double SpeedGHz, BaseGHz;
    public int Processes, Threads, Handles;
    public TimeSpan Uptime;
}

public sealed class MemSample
{
    public ulong Total, Available, CommitTotal, CommitLimit, Cached, PagedPool, NonPagedPool, Modified, Standby, Free;
    public ulong Used => Total - Available;
    public double Percent => Total == 0 ? 0 : Used * 100.0 / Total;
}

public sealed class DiskSample
{
    public required string Id;
    public int Index;
    public string Letters = "";
    public double Active, ReadBps, WriteBps, ResponseMs;
    public ulong Capacity, Free;
}

public sealed class NetSample
{
    public required string Id;
    public string Name = "", Description = "", Kind = "", IPv4 = "", IPv6 = "";
    public double SendBps, RecvBps;
    public long LinkSpeed;
    public long TotalSent, TotalRecv;
}

public sealed class GpuSample
{
    public required string Luid;
    public int Index;
    public string Name = "";
    public double Util;
    public List<KeyValuePair<string, double>> Engines = [];
    public ulong DedicatedUsed, DedicatedTotal, SharedUsed, SharedTotal;
    public double? TemperatureC;
    public double? PowerW;
}

public sealed class ProcSample
{
    public int Pid;
    public string Name = "", Display = "";
    public string? Path;
    public ImageSource? Icon;
    public double Cpu, CpuSeconds, DiskBps, DiskBytes, Gpu;
    public ulong Memory;
    public string GpuEngine = "";
    public Dictionary<int, (double util, string engine)>? GpuPerAdapter;
    public int Threads, Handles;
}

public sealed class ProcGpu
{
    public double Util;
    public string Engine = "";
    public Dictionary<int, (double util, string engine)> PerAdapter = [];
}
