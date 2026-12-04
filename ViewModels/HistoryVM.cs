using System.Collections.ObjectModel;
using Pulse.Controls;
using Pulse.Services;

namespace Pulse.ViewModels;

public sealed class HistoryChartVM : ObservableObject
{
    ISeries? _series, _series2;
    double _max = 100;
    string _avg = "", _peak = "", _maxLabel = "";
    Func<int, string>? _hover;
    long _revision;

    public required string Title { get; init; }
    public required System.Windows.Media.Brush Accent { get; init; }
    public string Legend { get; init; } = "";
    public string Metric { get; init; } = "cpu";
    public ISeries? Series { get => _series; set => Set(ref _series, value); }
    public ISeries? Series2 { get => _series2; set => Set(ref _series2, value); }
    public double Max { get => _max; set => Set(ref _max, value); }
    public string MaxLabel { get => _maxLabel; set => Set(ref _maxLabel, value); }
    public string Average { get => _avg; set => Set(ref _avg, value); }
    public string Peak { get => _peak; set => Set(ref _peak, value); }
    public Func<int, string>? Hover { get => _hover; set => Set(ref _hover, value); }
    public long Revision { get => _revision; set => Set(ref _revision, value); }
}

public sealed class HistoryVM : ObservableObject
{
    readonly HistoryStore _store;
    string _range = "1h", _startLabel = "", _midLabel = "", _recorded = "", _avgCpu = "", _avgMem = "", _network = "", _disk = "", _since = "";
    bool _busy, _empty;

    public HistoryChartVM Cpu { get; } = new() { Title = "CPU", Metric = "cpu", Accent = Palette.Get("CpuBrush"), Legend = "Solid: average · Dashed: peak" };
    public HistoryChartVM Memory { get; } = new() { Title = "Memory", Metric = "mem", Accent = Palette.Get("MemBrush") };
    public HistoryChartVM Disk { get; } = new() { Title = "Disk active time", Metric = "disk", Accent = Palette.Get("DiskBrush"), Legend = "Busiest disk" };
    public HistoryChartVM Network { get; } = new() { Title = "Network", Metric = "net", Accent = Palette.Get("NetBrush"), Legend = "Solid: download · Dashed: upload" };
    public HistoryChartVM Gpu { get; } = new() { Title = "GPU", Metric = "gpu", Accent = Palette.Get("GpuBrush"), Legend = "Busiest GPU" };
    public HistoryChartVM Power { get; } = new() { Title = "Power", Metric = "power", Accent = Palette.Get("PowerBrush"), Legend = "Solid: average · Dashed: peak" };
    public ObservableCollection<HistoryChartVM> Charts { get; } = [];

    public string Range { get => _range; set { if (Set(ref _range, value)) Refresh(); } }
    public string StartLabel { get => _startLabel; set => Set(ref _startLabel, value); }
    public string MidLabel { get => _midLabel; set => Set(ref _midLabel, value); }
    public string Recorded { get => _recorded; set => Set(ref _recorded, value); }
    public string AvgCpu { get => _avgCpu; set => Set(ref _avgCpu, value); }
    public string AvgMem { get => _avgMem; set => Set(ref _avgMem, value); }
    public string NetworkTotal { get => _network; set => Set(ref _network, value); }
    public string DiskTotal { get => _disk; set => Set(ref _disk, value); }
    public string Since { get => _since; set => Set(ref _since, value); }
    string _energy = "", _avgPower = "";
    public string Energy { get => _energy; set => Set(ref _energy, value); }
    public string AvgPower { get => _avgPower; set => Set(ref _avgPower, value); }
    public bool Busy { get => _busy; set => Set(ref _busy, value); }
    public bool IsEmpty { get => _empty; set => Set(ref _empty, value); }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand UnpinCommand { get; }
    public MomentVM Moment { get; } = new();
    public int PinnedIndex { get => _pinned; set => Set(ref _pinned, value); }

    HistorySeries? _data;
    TimeSpan _span;
    int _pinned = -1, _version;
    (HistoryChartVM? chart, int index) _shown = (null, -1);

    public HistoryVM(HistoryStore store)
    {
        _store = store;
        foreach (var c in new[] { Cpu, Memory, Disk, Network, Gpu, Power }) Charts.Add(c);
        RefreshCommand = new RelayCommand(Refresh);
        UnpinCommand = new RelayCommand(Unpin);
    }

    DateTime At(int i) => DateTimeOffset.FromUnixTimeSeconds(_data!.Start + (long)i * _data.Bucket).LocalDateTime;

    string When(int i)
    {
        var fmt = _span.TotalHours > 24 ? "ddd d MMM, HH:mm" : "HH:mm";
        return $"{At(i).ToString(fmt)} – {At(i + 1):HH:mm}";
    }

    public void OnHover(HistoryChartVM chart, int index)
    {
        if (PinnedIndex >= 0 || index < 0) return;
        Show(chart, index);
    }

    public void OnClick(HistoryChartVM chart, int index)
    {
        if (index < 0) return;
        if (PinnedIndex == index && _shown.chart == chart) { Unpin(); return; }
        PinnedIndex = index;
        Moment.IsPinned = true;
        Show(chart, index);
    }

    void Unpin()
    {
        PinnedIndex = -1;
        Moment.IsPinned = false;
    }

    async void Show(HistoryChartVM chart, int index)
    {
        if (_data == null || index >= _data.Count || _shown == (chart, index)) return;
        _shown = (chart, index);
        var version = ++_version;
        var from = _data.Start + (long)index * _data.Bucket;
        var to = from + _data.Bucket;
        Moment.Accent = chart.Accent;
        Moment.Title = When(index);
        var hover = chart.Hover?.Invoke(index) ?? "";
        var nl = hover.IndexOf((char)10);
        Moment.Subtitle = nl >= 0 ? hover[(nl + 1)..] : hover;
        Moment.Note = chart.Metric switch
        {
            "net" => "Per-app network use isn't tracked by Windows counters, so apps are ranked by CPU.",
            "power" => "Per-app power isn't measured, so apps are ranked by CPU (the biggest driver of power draw).",
            "mem" => "Ranked by peak memory during this period.",
            "disk" => "Ranked by disk I/O during this period.",
            "gpu" => "Ranked by GPU use during this period.",
            _ => "Ranked by average CPU use during this period.",
        };
        MomentData m;
        try { m = await Task.Run(() => _store.QueryMoment(from, to)); }
        catch (Exception ex) { App.Log(ex); return; }
        if (version != _version) return;

        var secs = Math.Max(1, m.Seconds);
        var cpus = Environment.ProcessorCount;
        var metric = chart.Metric is "net" or "power" ? "cpu" : chart.Metric;
        double Value(MomentApp a) => metric switch
        {
            "mem" => a.PeakMemory,
            "disk" => a.DiskBytes / secs,
            "gpu" => a.GpuSeconds / secs * 100,
            _ => a.CpuSeconds / (secs * cpus) * 100,
        };
        var ranked = m.Apps.Select(a => (a, v: Value(a))).Where(x => x.v > (metric == "mem" ? 0 : 0.005))
            .OrderByDescending(x => x.v).Take(60).ToList();
        var top = ranked.Count == 0 ? 1 : Math.Max(1e-9, ranked[0].v);
        Moment.Apps = ranked.Select(x => new MomentAppRow
        {
            Name = x.a.Display,
            ImageName = x.a.App,
            Icon = IconCache.Get(x.a.Path),
            Accent = chart.Accent,
            Share = x.v / top,
            Primary = metric switch
            {
                "mem" => Fmt.Bytes(x.v),
                "disk" => Fmt.Rate(x.v),
                _ => x.v < 10 ? $"{x.v:0.0}%" : $"{x.v:0}%",
            },
            Details = string.Join("  ·  ", new[]
            {
                $"CPU {x.a.CpuSeconds / (secs * cpus) * 100:0.0}%",
                x.a.GpuSeconds > 0.05 ? $"GPU {x.a.GpuSeconds / secs * 100:0.0}%" : null,
                Fmt.Bytes(x.a.PeakMemory),
                x.a.DiskBytes / secs >= 1024 ? Fmt.Rate(x.a.DiskBytes / secs) + " disk" : null,
            }.Where(t => t != null)),
        }).ToList();
        Moment.Empty = m.Seconds <= 0
            ? "Pulse wasn't recording during this period."
            : ranked.Count == 0 ? "No per-app data for this period (it was recorded before app snapshots were added, or app recording is off)." : "";
    }

    TimeSpan RangeSpan => Range switch
    {
        "6h" => TimeSpan.FromHours(6),
        "24h" => TimeSpan.FromHours(24),
        "7d" => TimeSpan.FromDays(7),
        "30d" => TimeSpan.FromDays(30),
        _ => TimeSpan.FromHours(1),
    };

    public async void Refresh()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var span = RangeSpan;
            var h = await Task.Run(() => _store.Query(span));
            Apply(h, span);
        }
        catch (Exception ex) { App.Log(ex); }
        finally { Busy = false; }
    }

    void Apply(HistorySeries h, TimeSpan span)
    {
        var sameShape = _data != null && _data.Start == h.Start && _data.Bucket == h.Bucket;
        _data = h;
        _span = span;
        if (!sameShape) { Unpin(); _shown = (null, -1); Moment.Reset(); }
        DateTime At(int i) => DateTimeOffset.FromUnixTimeSeconds(h.Start + (long)i * h.Bucket).LocalDateTime;
        var fmt = span.TotalHours > 24 ? "ddd d MMM, HH:mm" : "HH:mm";
        string When(int i) => h.Bucket > 60 ? $"{At(i).ToString(fmt)} – {At(i + 1):HH:mm}" : At(i).ToString(fmt);

        static (double avg, double peak) Stats(double[] avg, double[] peak)
        {
            var a = avg.Where(v => !double.IsNaN(v)).ToList();
            var p = peak.Where(v => !double.IsNaN(v)).ToList();
            return (a.Count == 0 ? double.NaN : a.Average(), p.Count == 0 ? double.NaN : p.Max());
        }
        static string P(double v) => double.IsNaN(v) ? "—" : $"{v:0}%";

        void SetPct(HistoryChartVM c, double[] avg, double[] peak, string label)
        {
            c.Series = new ArraySeries(avg);
            c.Series2 = new ArraySeries(peak);
            c.Max = 100;
            c.MaxLabel = "100%";
            var (a, p) = Stats(avg, peak);
            c.Average = P(a);
            c.Peak = P(p);
            c.Hover = i => double.IsNaN(avg[i]) ? $"{When(i)}\nNot recording" : $"{When(i)}\n{label} avg {avg[i]:0.0}%  ·  peak {peak[i]:0}%";
            c.Revision++;
        }

        SetPct(Cpu, h.Cpu, h.CpuMax, "CPU");
        SetPct(Memory, h.Mem, h.MemMax, "Memory");
        SetPct(Disk, h.Disk, h.DiskMax, "Active");
        SetPct(Gpu, h.Gpu, h.GpuMax, "GPU");

        Network.Series = new ArraySeries(h.NetRecv);
        Network.Series2 = new ArraySeries(h.NetSent);
        var netPeak = h.NetRecv.Concat(h.NetSent).Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Max();
        Network.Max = Math.Max(12500, netPeak * 1.15);
        Network.MaxLabel = Fmt.Bits(Network.Max);
        var recvVals = h.NetRecv.Where(v => !double.IsNaN(v)).ToList();
        Network.Average = recvVals.Count == 0 ? "—" : "↓ " + Fmt.Bits(recvVals.Average());
        Network.Peak = recvVals.Count == 0 ? "—" : "↓ " + Fmt.Bits(recvVals.Max());
        Network.Hover = i => double.IsNaN(h.NetRecv[i]) ? $"{When(i)}\nNot recording" : $"{When(i)}\n↓ {Fmt.Bits(h.NetRecv[i])}  ·  ↑ {Fmt.Bits(h.NetSent[i])}";
        Network.Revision++;

        Power.Series = new ArraySeries(h.Power);
        Power.Series2 = new ArraySeries(h.PowerMax);
        var pw = h.Power.Where(v => !double.IsNaN(v)).ToList();
        var pwPeak = h.PowerMax.Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Max();
        Power.Max = Math.Max(10, Math.Ceiling(pwPeak * 1.15 / 5) * 5);
        Power.MaxLabel = $"{Power.Max:0} W";
        Power.Average = pw.Count == 0 ? "—" : $"{pw.Average():0.0} W";
        Power.Peak = pw.Count == 0 ? "—" : $"{pwPeak:0.0} W";
        Power.Hover = i => double.IsNaN(h.Power[i]) ? $"{When(i)}\nNo power data"
            : $"{When(i)}\nAvg {h.Power[i]:0.0} W  ·  peak {h.PowerMax[i]:0.0} W  ·  CPU {h.CpuW[i]:0.0} W" + (double.IsNaN(h.GpuW[i]) || h.GpuW[i] < 0.05 ? "" : $"  ·  GPU {h.GpuW[i]:0.0} W");
        Power.Revision++;
        Energy = h.EnergyWh >= 1000 ? $"{h.EnergyWh / 1000:0.00} kWh" : $"{h.EnergyWh:0.0} Wh";
        AvgPower = pw.Count == 0 ? "—" : $"{pw.Average():0.0} W";

        var (avgCpu, _) = Stats(h.Cpu, h.CpuMax);
        var (avgMem, _) = Stats(h.Mem, h.MemMax);
        AvgCpu = P(avgCpu);
        AvgMem = P(avgMem);
        Recorded = Fmt.Duration(h.RecordedSeconds);
        NetworkTotal = $"↓ {Fmt.Bytes(h.TotalRecv)}  ↑ {Fmt.Bytes(h.TotalSent)}";
        DiskTotal = $"R {Fmt.Bytes(h.TotalRead)}  W {Fmt.Bytes(h.TotalWrite)}";
        StartLabel = At(0).ToString(span.TotalHours > 24 ? "ddd d MMM HH:mm" : "HH:mm");
        MidLabel = At(h.Count / 2).ToString(span.TotalHours > 24 ? "ddd d MMM HH:mm" : "HH:mm");
        Since = h.FirstRecord is { } fr ? $"Recording since {fr:d MMM yyyy, HH:mm}" : "No history recorded yet";
        IsEmpty = h.RecordedSeconds <= 0;
    }
}

public sealed class AppRowVM
{
    public required AppUsage Usage { get; init; }
    public System.Windows.Media.ImageSource? Icon { get; init; }
    public string Name => Usage.Display;
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public string ImageName => Usage.App;
    public string CpuTime => Fmt.Duration(Usage.CpuSeconds);
    public string GpuTime => Usage.GpuSeconds < 0.5 ? "—" : Fmt.Duration(Usage.GpuSeconds);
    public string DiskIo => Usage.ReadBytes < 1 ? "—" : Fmt.Bytes(Usage.ReadBytes);
    public string PeakMemory => Fmt.Bytes(Usage.PeakMemory);
    public string RunTime => Fmt.Duration(Usage.SeenSeconds);
    public double CpuShare { get; init; }
}

public sealed class AppHistoryVM : ObservableObject
{
    readonly HistoryStore _store;
    List<AppUsage> _data = [];
    string _range = "today", _sort = "cpu", _summary = "";
    bool _desc = true;
    IReadOnlyList<AppRowVM> _rows = [];

    public AppHistoryVM(HistoryStore store)
    {
        _store = store;
        SortCommand = new RelayCommand(p =>
        {
            var col = p as string ?? "cpu";
            if (_sort == col) _desc = !_desc; else { _sort = col; _desc = col != "name"; }
            Project();
        });
        RefreshCommand = new RelayCommand(Refresh);
    }

    public RelayCommand SortCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public string Range { get => _range; set { if (Set(ref _range, value)) Refresh(); } }
    public IReadOnlyList<AppRowVM> Rows { get => _rows; private set => Set(ref _rows, value); }
    public string Summary { get => _summary; set => Set(ref _summary, value); }

    public async void Refresh()
    {
        var from = Range switch
        {
            "24h" => DateTime.Now.AddHours(-24),
            "7d" => DateTime.Now.AddDays(-7),
            "30d" => DateTime.Now.AddDays(-30),
            "all" => DateTime.UnixEpoch.ToLocalTime(),
            _ => DateTime.Today,
        };
        try { _data = await Task.Run(() => _store.QueryApps(from)); }
        catch (Exception ex) { App.Log(ex); _data = []; }
        Project();
    }

    void Project()
    {
        var maxCpu = _data.Count == 0 ? 1 : Math.Max(1e-6, _data.Max(d => d.CpuSeconds));
        Func<AppUsage, IComparable> key = _sort switch
        {
            "name" => a => a.Display.ToLowerInvariant(),
            "gpu" => a => a.GpuSeconds,
            "disk" => a => a.ReadBytes,
            "mem" => a => a.PeakMemory,
            "run" => a => a.SeenSeconds,
            _ => a => a.CpuSeconds,
        };
        var ordered = _desc ? _data.OrderByDescending(key) : _data.OrderBy(key);
        Rows = ordered.Select(a => new AppRowVM { Usage = a, Icon = IconCache.Get(a.Path), CpuShare = a.CpuSeconds / maxCpu }).ToList();
        Summary = _data.Count == 0
            ? "No app usage recorded for this period yet. Pulse records while it's running (including from the tray)."
            : $"{_data.Count} apps · total CPU time {Fmt.Duration(_data.Sum(d => d.CpuSeconds))} · GPU time {Fmt.Duration(_data.Sum(d => d.GpuSeconds))}";
    }
}

public sealed class MomentAppRow
{
    public string Name { get; init; } = "";
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public string ImageName { get; init; } = "";
    public System.Windows.Media.ImageSource? Icon { get; init; }
    public System.Windows.Media.Brush? Accent { get; init; }
    public string Primary { get; init; } = "";
    public string Details { get; init; } = "";
    public double Share { get; init; }
}

public sealed class MomentVM : ObservableObject
{
    const string DefaultTitle = "Apps at a moment";
    const string DefaultSubtitle = "Hover over any graph to see which apps were running then. Click a point to pin it so you can scroll the list.";
    string _title = DefaultTitle, _subtitle = DefaultSubtitle, _note = "", _empty = "";
    bool _pinned;
    System.Windows.Media.Brush? _accent;
    IReadOnlyList<MomentAppRow> _apps = [];

    public string Title { get => _title; set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
    public string Note { get => _note; set => Set(ref _note, value); }
    public string Empty { get => _empty; set => Set(ref _empty, value); }
    public bool IsPinned { get => _pinned; set => Set(ref _pinned, value); }
    public System.Windows.Media.Brush? Accent { get => _accent; set => Set(ref _accent, value); }
    public IReadOnlyList<MomentAppRow> Apps { get => _apps; set => Set(ref _apps, value); }

    public void Reset()
    {
        Title = DefaultTitle;
        Subtitle = DefaultSubtitle;
        Note = "";
        Empty = "";
        Apps = [];
        Accent = null;
    }
}
