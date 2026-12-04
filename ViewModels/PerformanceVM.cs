using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using Pulse.Controls;
using Pulse.Services;

namespace Pulse.ViewModels;

public abstract class DeviceVM : ObservableObject
{
    public const int Capacity = 1200;
    public required string Id { get; init; }
    public RingBuffer Series { get; } = new(Capacity);
    public virtual RingBuffer? Series2 => null;
    public required Brush Accent { get; init; }

    string _title = "", _subtitle = "", _summary = "";
    double _max = 100;
    int _points = 60;
    long _revision;

    public string Title { get => _title; set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    public double Max { get => _max; set => Set(ref _max, value); }
    public int Points { get => _points; set { if (Set(ref _points, value)) OnPointsChanged(); } }
    public long Revision { get => _revision; set => Set(ref _revision, value); }
    public Func<int, string>? Hover { get; set; }
    public string WindowText => Points * Interval >= 120 ? $"{Points * Interval / 60:0} minutes" : $"{Points * Interval:0} seconds";
    public double Interval { get; set; } = 1;

    protected virtual void OnPointsChanged() => Raise(nameof(WindowText));

    /// <summary>Picks a "nice" chart ceiling (1/2/5 × 10^n) above the peak.</summary>
    protected static double NiceMax(double peak, double floor)
    {
        peak = Math.Max(peak, floor);
        var mag = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        foreach (var m in new[] { 1, 2, 5, 10 })
            if (m * mag >= peak) return m * mag;
        return 10 * mag;
    }
}

public sealed class MiniChartVM : ObservableObject
{
    string _label = "", _value = "";
    long _revision;
    double _max = 100;
    public RingBuffer Series { get; } = new(DeviceVM.Capacity);
    public string Label { get => _label; set => Set(ref _label, value); }
    public string Value { get => _value; set => Set(ref _value, value); }
    public double Max { get => _max; set => Set(ref _max, value); }
    public long Revision { get => _revision; set => Set(ref _revision, value); }
}

public sealed class CpuVM : DeviceVM
{
    bool _showLogical;
    int _columns = 4;
    string _util = "", _speed = "", _processes = "", _threads = "", _handles = "", _uptime = "", _baseSpeed = "";

    public string Name => HardwareInfo.CpuName;
    public ObservableCollection<MiniChartVM> Cores { get; } = [];
    public bool ShowLogical { get => _showLogical; set => Set(ref _showLogical, value); }
    public int CoreColumns { get => _columns; set => Set(ref _columns, value); }
    public string Utilization { get => _util; set => Set(ref _util, value); }
    public string Speed { get => _speed; set => Set(ref _speed, value); }
    public string Processes { get => _processes; set => Set(ref _processes, value); }
    public string Threads { get => _threads; set => Set(ref _threads, value); }
    public string Handles { get => _handles; set => Set(ref _handles, value); }
    public string Uptime { get => _uptime; set => Set(ref _uptime, value); }
    public string BaseSpeed { get => _baseSpeed; set => Set(ref _baseSpeed, value); }
    public string Sockets => HardwareInfo.Sockets.ToString();
    public string CoreCount => HardwareInfo.Cores.ToString();
    public string Logical => HardwareInfo.LogicalProcessors.ToString();
    public string Virtualization => HardwareInfo.Virtualization ? "Enabled" : "Disabled";
    public string L1 => Fmt.Cache(HardwareInfo.L1Kb);
    public string L2 => Fmt.Cache(HardwareInfo.L2Kb);
    public string L3 => Fmt.Cache(HardwareInfo.L3Kb);

    public void Update(CpuSample c)
    {
        Series.Add(c.Total);
        Title = "CPU";
        Subtitle = $"{c.Total:0}%  {c.SpeedGHz:0.00} GHz";
        Utilization = $"{c.Total:0}%";
        Speed = $"{c.SpeedGHz:0.00} GHz";
        BaseSpeed = $"{c.BaseGHz:0.00} GHz";
        Processes = c.Processes.ToString("N0");
        Threads = c.Threads.ToString("N0");
        Handles = c.Handles.ToString("N0");
        Uptime = Fmt.Uptime(c.Uptime);
        while (Cores.Count < c.Cores.Length) Cores.Add(new MiniChartVM { Label = $"CPU {Cores.Count}" });
        CoreColumns = (int)Math.Ceiling(Math.Sqrt(c.Cores.Length * 1.6));
        for (var i = 0; i < c.Cores.Length; i++)
        {
            Cores[i].Series.Add(c.Cores[i]);
            Cores[i].Value = $"{c.Cores[i]:0}%";
            Cores[i].Revision++;
        }
        Revision++;
    }
}

public sealed class MemoryVM : DeviceVM
{
    string _inUse = "", _available = "", _committed = "", _cached = "", _paged = "", _nonPaged = "", _total = "", _composition = "";
    GridLength _cInUse = new(1, GridUnitType.Star), _cModified, _cStandby, _cFree;

    public string Total { get => _total; set => Set(ref _total, value); }
    public string InUse { get => _inUse; set => Set(ref _inUse, value); }
    public string Available { get => _available; set => Set(ref _available, value); }
    public string Committed { get => _committed; set => Set(ref _committed, value); }
    public string Cached { get => _cached; set => Set(ref _cached, value); }
    public string PagedPool { get => _paged; set => Set(ref _paged, value); }
    public string NonPagedPool { get => _nonPaged; set => Set(ref _nonPaged, value); }
    public string CompositionText { get => _composition; set => Set(ref _composition, value); }
    public GridLength InUseWidth { get => _cInUse; set => Set(ref _cInUse, value); }
    public GridLength ModifiedWidth { get => _cModified; set => Set(ref _cModified, value); }
    public GridLength StandbyWidth { get => _cStandby; set => Set(ref _cStandby, value); }
    public GridLength FreeWidth { get => _cFree; set => Set(ref _cFree, value); }

    public void Update(MemSample m)
    {
        Max = m.Total / 1073741824.0;
        Series.Add(m.Used / 1073741824.0);
        Title = "Memory";
        Subtitle = $"{m.Used / 1073741824.0:0.0}/{m.Total / 1073741824.0:0.0} GB ({m.Percent:0}%)";
        Total = $"{m.Total / 1073741824.0:0.0} GB";
        InUse = Fmt.Gb(m.Used);
        Available = Fmt.Gb(m.Available);
        Committed = $"{m.CommitTotal / 1073741824.0:0.0}/{m.CommitLimit / 1073741824.0:0.0} GB";
        Cached = Fmt.Gb(m.Cached);
        PagedPool = Fmt.Bytes(m.PagedPool);
        NonPagedPool = Fmt.Bytes(m.NonPagedPool);
        double inUse = m.Total - m.Modified - m.Standby - m.Free;
        InUseWidth = new GridLength(Math.Max(0, inUse), GridUnitType.Star);
        ModifiedWidth = new GridLength(m.Modified, GridUnitType.Star);
        StandbyWidth = new GridLength(m.Standby, GridUnitType.Star);
        FreeWidth = new GridLength(m.Free, GridUnitType.Star);
        CompositionText = $"In use {Fmt.Gb(inUse)}  ·  Modified {Fmt.Bytes(m.Modified)}  ·  Standby {Fmt.Gb(m.Standby)}  ·  Free {Fmt.Gb(m.Free)}";
        Revision++;
    }
}

public sealed class DiskVM : DeviceVM
{
    readonly RingBuffer _write = new(Capacity);
    string _active = "", _response = "", _read = "", _writeText = "", _capacity = "", _freeText = "", _maxLabel = "";
    double _rateMax = 1024 * 1024;

    public RingBuffer ReadSeries { get; } = new(Capacity);
    public RingBuffer WriteSeries => _write;
    public double RateMax { get => _rateMax; set => Set(ref _rateMax, value); }
    public string RateMaxLabel { get => _maxLabel; set => Set(ref _maxLabel, value); }
    public string ActiveTime { get => _active; set => Set(ref _active, value); }
    public string ResponseTime { get => _response; set => Set(ref _response, value); }
    public string ReadSpeed { get => _read; set => Set(ref _read, value); }
    public string WriteSpeed { get => _writeText; set => Set(ref _writeText, value); }
    public string CapacityText { get => _capacity; set => Set(ref _capacity, value); }
    public string FreeText { get => _freeText; set => Set(ref _freeText, value); }
    public string Volumes { get; set; } = "";
    public bool IsSystemDisk { get; set; }
    public string SystemDisk => IsSystemDisk ? "Yes" : "No";

    public void Update(DiskSample d)
    {
        Series.Add(d.Active);
        ReadSeries.Add(d.ReadBps);
        _write.Add(d.WriteBps);
        Title = d.Letters.Length > 0 ? $"Disk {d.Index} ({d.Letters})" : $"Disk {d.Index}";
        Subtitle = d.Capacity > 0 ? $"{Fmt.Bytes(d.Capacity)} volume" : "Physical disk";
        Summary = $"{d.Active:0}%";
        Volumes = d.Letters;
        IsSystemDisk = d.Letters.Contains(Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:", StringComparison.OrdinalIgnoreCase);
        Raise(nameof(SystemDisk));
        ActiveTime = $"{d.Active:0}%";
        ResponseTime = $"{d.ResponseMs:0.0} ms";
        ReadSpeed = Fmt.Rate(d.ReadBps);
        WriteSpeed = Fmt.Rate(d.WriteBps);
        CapacityText = d.Capacity > 0 ? Fmt.Bytes(d.Capacity) : "—";
        FreeText = d.Capacity > 0 ? $"{Fmt.Bytes(d.Free)} ({d.Free * 100.0 / d.Capacity:0}%)" : "—";
        RateMax = NiceMax(Math.Max(ReadSeries.MaxOfLast(Points), _write.MaxOfLast(Points)), 1024 * 1024);
        RateMaxLabel = Fmt.Rate(RateMax);
        Revision++;
    }
}

public sealed class NetVM : DeviceVM
{
    readonly RingBuffer _send = new(Capacity);
    string _sendText = "", _recvText = "", _maxLabel = "", _adapter = "", _kind = "", _ipv4 = "", _ipv6 = "", _link = "", _totals = "";

    public override RingBuffer? Series2 => _send;
    public string Send { get => _sendText; set => Set(ref _sendText, value); }
    public string Receive { get => _recvText; set => Set(ref _recvText, value); }
    public string MaxLabel { get => _maxLabel; set => Set(ref _maxLabel, value); }
    public string Adapter { get => _adapter; set => Set(ref _adapter, value); }
    public string Kind { get => _kind; set => Set(ref _kind, value); }
    public string IPv4 { get => _ipv4; set => Set(ref _ipv4, value); }
    public string IPv6 { get => _ipv6; set => Set(ref _ipv6, value); }
    public string LinkSpeed { get => _link; set => Set(ref _link, value); }
    public string Totals { get => _totals; set => Set(ref _totals, value); }

    public void Update(NetSample n)
    {
        Series.Add(n.RecvBps);
        _send.Add(n.SendBps);
        Title = n.Name;
        Subtitle = n.Kind;
        Summary = $"S: {Fmt.Bits(n.SendBps)}  R: {Fmt.Bits(n.RecvBps)}";
        Send = Fmt.Bits(n.SendBps);
        Receive = Fmt.Bits(n.RecvBps);
        Adapter = n.Description;
        Kind = n.Kind;
        IPv4 = n.IPv4 == "" ? "—" : n.IPv4;
        IPv6 = n.IPv6 == "" ? "—" : n.IPv6;
        LinkSpeed = n.LinkSpeed > 0 ? Fmt.Bits(n.LinkSpeed / 8.0) : "—";
        Totals = $"↑ {Fmt.Bytes(n.TotalSent)}   ↓ {Fmt.Bytes(n.TotalRecv)}";
        Max = NiceMax(Math.Max(Series.MaxOfLast(Points), _send.MaxOfLast(Points)), 12500);
        MaxLabel = Fmt.Bits(Max);
        Revision++;
    }
}

public sealed class GpuVM : DeviceVM
{
    string _util = "", _dedicated = "", _shared = "", _total = "", _temp = "", _name = "", _dedMaxLabel = "", _sharedMaxLabel = "";
    double _dedMax = 1, _sharedMax = 1;

    public ObservableCollection<MiniChartVM> Engines { get; } = [];
    public RingBuffer DedicatedSeries { get; } = new(Capacity);
    public RingBuffer SharedSeries { get; } = new(Capacity);
    public double DedicatedMax { get => _dedMax; set => Set(ref _dedMax, value); }
    public double SharedMax { get => _sharedMax; set => Set(ref _sharedMax, value); }
    public string DedicatedMaxLabel { get => _dedMaxLabel; set => Set(ref _dedMaxLabel, value); }
    public string SharedMaxLabel { get => _sharedMaxLabel; set => Set(ref _sharedMaxLabel, value); }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Utilization { get => _util; set => Set(ref _util, value); }
    public string Dedicated { get => _dedicated; set => Set(ref _dedicated, value); }
    public string Shared { get => _shared; set => Set(ref _shared, value); }
    public string TotalMemory { get => _total; set => Set(ref _total, value); }
    public string Temperature { get => _temp; set => Set(ref _temp, value); }
    public string Luid { get; set; } = "";
    public int AdapterIndex { get; set; }

    static readonly string[] Preferred = ["3D", "Copy", "Video Encode", "Video Decode", "Compute 0", "Video Processing"];

    public void Update(GpuSample g)
    {
        Series.Add(g.Util);
        Name = g.Name;
        Luid = g.Luid;
        AdapterIndex = g.Index;
        Title = $"GPU {g.Index}";
        Subtitle = g.Name;
        Summary = g.TemperatureC is { } t ? $"{g.Util:0}%  ({t:0} °C)" : $"{g.Util:0}%";
        Utilization = $"{g.Util:0}%";
        Temperature = g.TemperatureC is { } tc ? $"{tc:0} °C" : "—";
        Dedicated = $"{g.DedicatedUsed / 1073741824.0:0.0}/{g.DedicatedTotal / 1073741824.0:0.0} GB";
        Shared = $"{g.SharedUsed / 1073741824.0:0.0}/{g.SharedTotal / 1073741824.0:0.0} GB";
        TotalMemory = $"{(g.DedicatedUsed + g.SharedUsed) / 1073741824.0:0.0}/{(g.DedicatedTotal + g.SharedTotal) / 1073741824.0:0.0} GB";
        DedicatedMax = Math.Max(1, g.DedicatedTotal / 1073741824.0);
        SharedMax = Math.Max(1, g.SharedTotal / 1073741824.0);
        DedicatedMaxLabel = $"{DedicatedMax:0.0} GB";
        SharedMaxLabel = $"{SharedMax:0.0} GB";
        DedicatedSeries.Add(g.DedicatedUsed / 1073741824.0);
        SharedSeries.Add(g.SharedUsed / 1073741824.0);

        // Show four engines: preferred ones first, then the busiest of the rest.
        if (Engines.Count == 0 && g.Engines.Count > 0)
        {
            var names = Preferred.Where(p => g.Engines.Any(e => e.Key == p))
                .Concat(g.Engines.Select(e => e.Key).Where(k => !Preferred.Contains(k)).Order())
                .Take(4);
            foreach (var n in names) Engines.Add(new MiniChartVM { Label = n });
        }
        foreach (var e in Engines)
        {
            var v = g.Engines.FirstOrDefault(x => x.Key == e.Label).Value;
            e.Series.Add(v);
            e.Value = $"{v:0}%";
            e.Revision++;
        }
        Revision++;
    }
}

/// <summary>Top apps captured for one live sample, used for chart hover tooltips.</summary>
public sealed class LiveMoment
{
    public sealed record App(string Name, double Cpu, ulong Mem, double Disk, double Gpu, Dictionary<int, double> GpuPer);
    public DateTime Time;
    public List<App> Apps = [];

    public static LiveMoment From(Snapshot s)
    {
        var apps = s.Procs.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var per = new Dictionary<int, double>();
            foreach (var p in g)
                if (p.GpuPerAdapter != null)
                    foreach (var (i, v) in p.GpuPerAdapter) per[i] = per.GetValueOrDefault(i) + v.util;
            return new App(g.First().Display, g.Sum(p => p.Cpu), (ulong)g.Sum(p => (double)p.Memory), g.Sum(p => p.DiskBps), g.Sum(p => p.Gpu), per);
        }).ToList();
        var keep = apps.OrderByDescending(a => a.Cpu).Take(8)
            .Concat(apps.OrderByDescending(a => a.Mem).Take(8))
            .Concat(apps.OrderByDescending(a => a.Disk).Take(8))
            .Concat(apps.Where(a => a.Gpu > 0).OrderByDescending(a => a.Gpu).Take(8))
            .Distinct().ToList();
        return new LiveMoment { Time = s.Time, Apps = keep };
    }
}

public sealed class PowerVM : DeviceVM
{
    readonly RingBuffer _cpu = new(Capacity);
    string _now = "", _cpuText = "—", _coresText = "—", _gpuText = "—", _battery = "—", _source = "", _energy = "", _avg = "", _peak = "", _maxLabel = "";
    double _energyWh, _sum, _peakW;
    long _n;

    public override RingBuffer? Series2 => _cpu;
    public ObservableCollection<MiniChartVM> Parts { get; } = [];
    public string Now { get => _now; set => Set(ref _now, value); }
    public string CpuPackage { get => _cpuText; set => Set(ref _cpuText, value); }
    public string CpuCores { get => _coresText; set => Set(ref _coresText, value); }
    public string Gpu { get => _gpuText; set => Set(ref _gpuText, value); }
    public string Battery { get => _battery; set => Set(ref _battery, value); }
    public string Source { get => _source; set => Set(ref _source, value); }
    public string Energy { get => _energy; set => Set(ref _energy, value); }
    public string Average { get => _avg; set => Set(ref _avg, value); }
    public string PeakText { get => _peak; set => Set(ref _peak, value); }
    public string MaxLabel { get => _maxLabel; set => Set(ref _maxLabel, value); }

    static string W(double? w) => w is { } v ? $"{v:0.0} W" : "—";

    public void Update(PowerSample p, double interval)
    {
        Series.Add(p.TotalW);
        _cpu.Add(p.CpuPackageW ?? double.NaN);
        Title = "Power";
        Subtitle = p.HasBattery ? (p.OnAc ? "Plugged in" : "On battery") + (p.BatteryPercent is { } bp ? $"  ·  {bp:0}%" : "") : "Desktop";
        Summary = $"{p.TotalW:0.0} W";
        Now = $"{p.TotalW:0.0} W";
        CpuPackage = W(p.CpuPackageW);
        CpuCores = W(p.CpuCoresW);
        Gpu = p.GpuW is { } g ? $"{g:0.0} W" : "Idle / asleep";
        Battery = !p.HasBattery ? "No battery"
            : p.BatteryRateW is { } r && Math.Abs(r) > 0.1 ? (r > 0 ? $"Charging at {r:0.0} W" : $"Discharging at {-r:0.0} W")
            : p.OnAc ? "Plugged in, not charging" : "—";
        if (p.BatteryPercent is { } pct) Battery += $"  ({pct:0}%)";
        Source = p.Source;
        _energyWh += p.TotalW * interval / 3600;
        _sum += p.TotalW; _n++;
        _peakW = Math.Max(_peakW, p.TotalW);
        Energy = _energyWh >= 1000 ? $"{_energyWh / 1000:0.00} kWh" : $"{_energyWh:0.00} Wh";
        Average = $"{_sum / _n:0.0} W";
        PeakText = $"{_peakW:0.0} W";
        Max = NiceMax(Math.Max(Series.MaxOfLast(Points), 1), 10);
        MaxLabel = $"{Max:0} W";

        void Part(string label, double? v)
        {
            var part = Parts.FirstOrDefault(x => x.Label == label);
            if (part == null) Parts.Add(part = new MiniChartVM { Label = label });
            part.Series.Add(v ?? double.NaN);
            part.Value = v is { } x ? $"{x:0.0} W" : "—";
            part.Max = NiceMax(Math.Max(part.Series.MaxOfLast(Points), 1), 5);
            part.Revision++;
        }
        Part("CPU package", p.CpuPackageW);
        Part("CPU cores", p.CpuCoresW);
        Part(p.GpuName.Length > 0 ? p.GpuName : "NVIDIA GPU", p.GpuW);
        if (p.HasBattery) Part("Battery discharge", p.BatteryRateW is < 0 ? -p.BatteryRateW : 0);
        Revision++;
    }
}

public sealed class PerformanceVM : ObservableObject
{
    readonly LiveMoment?[] _moments = new LiveMoment?[DeviceVM.Capacity];
    int _momentCount, _momentStart;

    void AddMoment(LiveMoment m)
    {
        if (_momentCount < _moments.Length) _moments[(_momentStart + _momentCount++) % _moments.Length] = m;
        else { _moments[_momentStart] = m; _momentStart = (_momentStart + 1) % _moments.Length; }
    }

    /// <summary>Samples are appended to every series on the same tick, so "n-th from the end" lines them up.</summary>
    LiveMoment? MomentFromEnd(int offset) =>
        offset < 0 || offset >= _momentCount ? null : _moments[(_momentStart + _momentCount - 1 - offset) % _moments.Length];

    string Describe(DeviceVM d, Controls.ISeries series, int index, string valueLine)
    {
        var m = MomentFromEnd(series.Count - 1 - index);
        if (m == null) return valueLine;
        string metric = d switch { MemoryVM => "mem", DiskVM => "disk", GpuVM => "gpu", _ => "cpu" };
        var gpuIndex = (d as GpuVM)?.AdapterIndex ?? -1;
        double V(LiveMoment.App a) => metric switch
        {
            "mem" => a.Mem,
            "disk" => a.Disk,
            "gpu" => a.GpuPer.GetValueOrDefault(gpuIndex),
            _ => a.Cpu,
        };
        string F(double v) => metric switch
        {
            "mem" => Fmt.Bytes(v),
            "disk" => Fmt.Rate(v),
            _ => v < 10 ? $"{v:0.0}%" : $"{v:0}%",
        };
        var top = m.Apps.Select(a => (a.Name, v: V(a))).Where(x => x.v > (metric == "mem" ? 0 : 0.05))
            .OrderByDescending(x => x.v).Take(6).ToList();
        var sb = new System.Text.StringBuilder();
        sb.Append(m.Time.ToString("HH:mm:ss")).Append("  ·  ").Append(valueLine);
        sb.Append(d switch
        {
            NetVM => "\nTop apps by CPU (per-app network isn't tracked):",
            PowerVM => "\nTop apps by CPU (per-app power isn't measured):",
            _ => top.Count == 0 ? "\nNo app activity" : "\nTop apps:",
        });
        foreach (var (name, v) in top)
            sb.Append("\n  ").Append(F(v).PadRight(9)).Append(name.Length > 34 ? name[..33] + "…" : name);
        return sb.ToString();
    }

    void AttachHover(DeviceVM d)
    {
        d.Hover = d switch
        {
            CpuVM c => i => Describe(c, c.Series, i, $"CPU {c.Series[i]:0}%"),
            MemoryVM m => i => Describe(m, m.Series, i, $"{m.Series[i]:0.0} GB in use"),
            DiskVM k => i => Describe(k, k.Series, i, $"Active {k.Series[i]:0}%  ·  R {Fmt.Rate(k.ReadSeries[i])}  W {Fmt.Rate(k.WriteSeries[i])}"),
            NetVM n => i => Describe(n, n.Series, i, $"↓ {Fmt.Bits(n.Series[i])}  ↑ {Fmt.Bits(n.Series2![i])}"),
            GpuVM g => i => Describe(g, g.Series, i, $"GPU {g.Series[i]:0}%"),
            PowerVM w => i => Describe(w, w.Series, i, $"{w.Series[i]:0.0} W total  ·  CPU {w.Series2![i]:0.0} W"),
            _ => null,
        };
    }

    DeviceVM? _selected;
    int _points = 60;
    double _interval = 1;
    public CpuVM Cpu { get; } = new() { Id = "cpu", Accent = Palette.Get("CpuBrush"), Title = "CPU" };
    public MemoryVM Memory { get; } = new() { Id = "mem", Accent = Palette.Get("MemBrush"), Title = "Memory" };
    public ObservableCollection<DeviceVM> Devices { get; } = [];
    public DeviceVM? SelectedDevice { get => _selected; set => Set(ref _selected, value); }

    public PerformanceVM()
    {
        Devices.Add(Cpu);
        Devices.Add(Memory);
        AttachHover(Cpu);
        AttachHover(Memory);
        SelectedDevice = Cpu;
    }

    public void SetWindow(int seconds, double interval)
    {
        _interval = interval;
        _points = Math.Max(10, (int)Math.Round(seconds / interval));
        _points = Math.Min(_points, DeviceVM.Capacity);
        foreach (var d in Devices) { d.Interval = interval; d.Points = _points; }
    }

    public int Points => _points;

    PowerVM? _power;

    public void Update(Snapshot s)
    {
        AddMoment(LiveMoment.From(s));
        if (_power == null && s.Power.Available)
        {
            _power = new PowerVM { Id = "power", Accent = Palette.Get("PowerBrush") };
            _power.Interval = _interval;
            _power.Points = _points;
            AttachHover(_power);
            Devices.Add(_power);
        }
        _power?.Update(s.Power, s.Interval);
        Cpu.Update(s.Cpu);
        Memory.Update(s.Mem);
        Sync("disk", s.Disks, d => d.Id, d => new DiskVM { Id = "disk:" + d.Id, Accent = Palette.Get("DiskBrush") }, (vm, d) => ((DiskVM)vm).Update(d));
        Sync("net", s.Nets, n => n.Id, n => new NetVM { Id = "net:" + n.Id, Accent = Palette.Get("NetBrush") }, (vm, n) => ((NetVM)vm).Update(n));
        Sync("gpu", s.Gpus, g => g.Luid, g => new GpuVM { Id = "gpu:" + g.Luid, Accent = Palette.Get("GpuBrush") }, (vm, g) => ((GpuVM)vm).Update(g));
    }

    void Sync<T>(string kind, List<T> items, Func<T, string> id, Func<T, DeviceVM> create, Action<DeviceVM, T> update)
    {
        var ids = items.Select(i => kind + ":" + id(i)).ToHashSet();
        foreach (var stale in Devices.Where(d => d.Id.StartsWith(kind + ":") && !ids.Contains(d.Id)).ToList())
        {
            if (SelectedDevice == stale) SelectedDevice = Cpu;
            Devices.Remove(stale);
        }
        string[] order = ["cpu", "mem", "disk", "net", "gpu", "power"];
        foreach (var item in items)
        {
            var key = kind + ":" + id(item);
            var vm = Devices.FirstOrDefault(d => d.Id == key);
            if (vm == null)
            {
                vm = create(item);
                AttachHover(vm);
                vm.Interval = _interval;
                vm.Points = _points;
                var insertAt = Devices.Count;
                for (var i = 0; i < Devices.Count; i++)
                    if (Array.IndexOf(order, Devices[i].Id.Split(':')[0]) > Array.IndexOf(order, kind)) { insertAt = i; break; }
                Devices.Insert(insertAt, vm);
            }
            update(vm, item);
        }
    }
}
