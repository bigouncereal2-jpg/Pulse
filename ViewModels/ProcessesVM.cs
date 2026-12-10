using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Pulse.Services;

namespace Pulse.ViewModels;

public sealed class ProcRowVM : ObservableObject
{
    readonly Action _onExpand;
    string _name = "", _pidText = "", _countText = "", _cpuText = "", _memText = "", _diskText = "", _gpuText = "", _engine = "";
    double _cpuHeat, _memHeat, _diskHeat, _gpuHeat;
    bool _expanded, _hasChildren;
    ImageSource? _icon;
    Thickness _indent;

    public ProcRowVM(string key, Action onExpand) { Key = key; _onExpand = onExpand; }

    public string Key { get; }
    public List<int> Pids { get; set; } = [];
    public string? Path { get; set; }
    public string ImageName { get; set; } = "";
    public double Cpu { get; private set; }
    public ulong Memory { get; private set; }
    public double Disk { get; private set; }
    public double Gpu { get; private set; }
    public int Pid => Pids.Count > 0 ? Pids[0] : 0;

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public string PidText { get => _pidText; set => Set(ref _pidText, value); }
    public string CountText { get => _countText; set => Set(ref _countText, value); }
    public string CpuText { get => _cpuText; set => Set(ref _cpuText, value); }
    public string MemText { get => _memText; set => Set(ref _memText, value); }
    public string DiskText { get => _diskText; set => Set(ref _diskText, value); }
    public string GpuText { get => _gpuText; set => Set(ref _gpuText, value); }
    public string GpuEngine { get => _engine; set => Set(ref _engine, value); }
    public double CpuHeat { get => _cpuHeat; set => Set(ref _cpuHeat, value); }
    public double MemHeat { get => _memHeat; set => Set(ref _memHeat, value); }
    public double DiskHeat { get => _diskHeat; set => Set(ref _diskHeat, value); }
    public double GpuHeat { get => _gpuHeat; set => Set(ref _gpuHeat, value); }
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
    public Thickness Indent { get => _indent; set => Set(ref _indent, value); }
    public bool HasChildren { get => _hasChildren; set => Set(ref _hasChildren, value); }
    public bool IsExpanded { get => _expanded; set { if (Set(ref _expanded, value)) _onExpand(); } }

    public void Apply(IReadOnlyList<ProcSample> procs, string name, bool child, int gpuIndex = -1)
    {
        Name = name;
        Raise(nameof(Initial));
        Pids = procs.Select(p => p.Pid).ToList();
        Path = procs.Select(p => p.Path).FirstOrDefault(p => p != null);
        ImageName = procs[0].Name;
        Icon = procs.Select(p => p.Icon).FirstOrDefault(i => i != null);
        Cpu = procs.Sum(p => p.Cpu);
        Memory = (ulong)procs.Sum(p => (double)p.Memory);
        Disk = procs.Sum(p => p.DiskBps);
        (double util, string engine) G(ProcSample p) => gpuIndex < 0
            ? (p.Gpu, p.GpuEngine)
            : p.GpuPerAdapter != null && p.GpuPerAdapter.TryGetValue(gpuIndex, out var v) ? (v.util, v.engine) : (0, "");
        Gpu = Math.Min(100, procs.Sum(p => G(p).util));
        var engine = procs.Select(G).Where(g => g.util > 0).OrderByDescending(g => g.util).Select(g => g.engine).FirstOrDefault() ?? "";
        PidText = procs.Count == 1 ? procs[0].Pid.ToString() : "";
        CountText = procs.Count > 1 ? $"({procs.Count})" : "";
        HasChildren = procs.Count > 1 && !child;
        Indent = new Thickness(child ? 24 : 0, 0, 0, 0);
        CpuText = Cpu < 0.05 ? "0%" : Cpu < 10 ? $"{Cpu:0.0}%" : $"{Cpu:0}%";
        MemText = Memory >= 1073741824 ? $"{Memory / 1073741824.0:0.00} GB" : $"{Memory / 1048576.0:0.0} MB";
        DiskText = Disk < 0.05 * 1048576 ? "0 MB/s" : $"{Disk / 1048576.0:0.0} MB/s";
        GpuText = Gpu < 0.05 ? "0%" : $"{Gpu:0.0}%";
        GpuEngine = engine;
        // One tint, only once a value is worth noticing: 1% CPU/GPU, 256 MB memory, 1 MB/s disk.
        CpuHeat = Cpu < 1 ? 0 : Heat(Cpu / 40);
        MemHeat = Memory < 256UL * 1048576 ? 0 : Heat(Memory / (2.0 * 1073741824.0));
        DiskHeat = Disk < 1048576 ? 0 : Heat(Disk / (20 * 1048576.0));
        GpuHeat = Gpu < 1 ? 0 : Heat(Gpu / 40);
    }

    static double Heat(double x) => 0.10 + Math.Min(1, x) * 0.30;
}

public sealed class GpuOptionVM(ProcessesVM owner, int index, string luid, string label, string tip) : ObservableObject
{
    bool _selected;
    public int Index { get; } = index;
    public string Luid { get; } = luid;
    public string Label { get; } = label;
    public string Tip { get; } = tip;
    public bool IsSelected { get => _selected; set { if (Set(ref _selected, value) && value) owner.SelectGpu(this); } }
}

public sealed class ProcessesVM : ObservableObject
{
    GpuOptionVM? _gpu;
    string _gpuHeader = "GPU";
    public ObservableCollection<GpuOptionVM> GpuOptions { get; } = [];
    public string GpuHeader { get => _gpuHeader; set => Set(ref _gpuHeader, value); }
    public bool HasGpuChoice => GpuOptions.Count > 0;
    public string PreferredGpu { get; set; } = "";
    public event Action<string>? GpuChanged;
    int GpuIndex => _gpu?.Index ?? -1;

    internal void SelectGpu(GpuOptionVM option)
    {
        _gpu = option;
        foreach (var o in GpuOptions) if (o != option) o.IsSelected = false;
        GpuHeader = option.Index < 0 ? "GPU" : option.Label;
        PreferredGpu = option.Luid;
        GpuChanged?.Invoke(option.Luid);
        if (_last != null) UpdateGpuTotal(_last);
        Rebuild();
    }

    void SyncGpuOptions(Snapshot s)
    {
        if (GpuOptions.Count == s.Gpus.Count + 1) return;
        GpuOptions.Clear();
        Raise(nameof(HasGpuChoice));
        if (s.Gpus.Count < 2) { _gpu = null; GpuHeader = "GPU"; return; }
        GpuOptions.Add(new GpuOptionVM(this, -1, "", "All GPUs", "Highest usage across all GPUs"));
        foreach (var g in s.Gpus) GpuOptions.Add(new GpuOptionVM(this, g.Index, g.Luid, $"GPU {g.Index}", g.Name));
        (GpuOptions.FirstOrDefault(o => o.Luid == PreferredGpu) ?? GpuOptions[0]).IsSelected = true;
        Raise(nameof(HasGpuChoice));
    }

    void UpdateGpuTotal(Snapshot s) =>
        GpuTotal = $"{(GpuIndex >= 0 ? s.Gpus.FirstOrDefault(g => g.Index == GpuIndex)?.Util ?? 0 : s.Gpus.Count == 0 ? 0 : s.Gpus.Max(g => g.Util)):0}%";

    readonly Dictionary<string, ProcRowVM> _rows = [];
    Snapshot? _last;
    string _filter = "", _sortColumn = "cpu", _cpuTotal = "", _memTotal = "", _diskTotal = "", _gpuTotal = "", _status = "";
    bool _sortDesc = true, _groupByApp = true;
    ProcRowVM? _selected;

    public ObservableCollection<ProcRowVM> Rows { get; } = [];
    public bool Active { get; set; }
    public ProcRowVM? SelectedRow { get => _selected; set => Set(ref _selected, value); }
    public string Filter { get => _filter; set { if (Set(ref _filter, value)) Rebuild(); } }
    public bool GroupByApp { get => _groupByApp; set { if (Set(ref _groupByApp, value)) { GroupChanged?.Invoke(value); Rebuild(); } } }
    public string SortColumn { get => _sortColumn; private set { if (Set(ref _sortColumn, value)) RaiseArrows(); } }
    public bool SortDescending { get => _sortDesc; private set { if (Set(ref _sortDesc, value)) RaiseArrows(); } }
    string Arrow(string col) => SortColumn == col ? (SortDescending ? " ▾" : " ▴") : "";
    public string NameArrow => Arrow("name");
    public string PidArrow => Arrow("pid");
    public string CpuArrow => Arrow("cpu");
    public string MemArrow => Arrow("mem");
    public string DiskArrow => Arrow("disk");
    public string GpuArrow => Arrow("gpu");
    void RaiseArrows() { foreach (var n in new[] { nameof(NameArrow), nameof(PidArrow), nameof(CpuArrow), nameof(MemArrow), nameof(DiskArrow), nameof(GpuArrow) }) Raise(n); }
    public string CpuTotal { get => _cpuTotal; set => Set(ref _cpuTotal, value); }
    public string MemTotal { get => _memTotal; set => Set(ref _memTotal, value); }
    public string DiskTotal { get => _diskTotal; set => Set(ref _diskTotal, value); }
    public string GpuTotal { get => _gpuTotal; set => Set(ref _gpuTotal, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public event Action<bool>? GroupChanged;

    public RelayCommand SortCommand { get; }
    public RelayCommand EndTaskCommand { get; }
    public RelayCommand OpenLocationCommand { get; }

    public ProcessesVM()
    {
        SortCommand = new RelayCommand(p =>
        {
            var col = p as string ?? "cpu";
            if (SortColumn == col) SortDescending = !SortDescending;
            else { SortColumn = col; SortDescending = col != "name"; }
            Rebuild();
        });
        EndTaskCommand = new RelayCommand(_ => EndTask(), _ => SelectedRow != null);
        OpenLocationCommand = new RelayCommand(_ => OpenLocation(), _ => SelectedRow?.Path != null);
    }

    public void Update(Snapshot s)
    {
        _last = s;
        CpuTotal = $"{s.Cpu.Total:0}%";
        MemTotal = $"{s.Mem.Percent:0}%";
        DiskTotal = $"{(s.Disks.Count == 0 ? 0 : s.Disks.Max(d => d.Active)):0}%";
        SyncGpuOptions(s);
        UpdateGpuTotal(s);
        if (Active) Rebuild();
    }

    public void Rebuild()
    {
        if (_last == null) return;
        var f = Filter.Trim();
        var procs = _last.Procs.Where(p => f.Length == 0
            || p.Display.Contains(f, StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)
            || p.Pid.ToString() == f).ToList();

        var used = new HashSet<string>();
        var desired = new List<ProcRowVM>();
        ProcRowVM Row(string key)
        {
            used.Add(key);
            if (!_rows.TryGetValue(key, out var r)) _rows[key] = r = new ProcRowVM(key, Rebuild);
            return r;
        }

        if (GroupByApp)
        {
            var groups = procs.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var list = g.ToList();
                    var row = Row("g:" + g.Key.ToLowerInvariant());
                    row.Apply(list, list[0].Display, false, GpuIndex);
                    return (row, list);
                }).ToList();
            foreach (var (row, list) in Sort(groups.Select(x => x.row)).Select(r => groups.First(g => g.row == r)))
            {
                desired.Add(row);
                if (!row.IsExpanded || list.Count < 2) continue;
                var children = list.Select(p =>
                {
                    var c = Row($"p:{p.Pid}");
                    c.Apply([p], p.Display, true, GpuIndex);
                    return c;
                });
                desired.AddRange(Sort(children));
            }
        }
        else
        {
            desired.AddRange(Sort(procs.Select(p =>
            {
                var r = Row($"p:{p.Pid}");
                r.Apply([p], p.Display, false, GpuIndex);
                return r;
            })));
        }

        foreach (var k in _rows.Keys.Where(k => !used.Contains(k)).ToList()) _rows.Remove(k);
        Sync(desired);
        Status = $"{_last.Procs.Count} processes" + (f.Length > 0 ? $" · {procs.Count} match \"{f}\"" : "");
    }

    IEnumerable<ProcRowVM> Sort(IEnumerable<ProcRowVM> rows)
    {
        Func<ProcRowVM, IComparable> key = SortColumn switch
        {
            "name" => r => r.Name.ToLowerInvariant(),
            "pid" => r => r.Pid,
            "mem" => r => r.Memory,
            "disk" => r => r.Disk,
            "gpu" => r => r.Gpu,
            _ => r => r.Cpu,
        };
        var sorted = SortDescending ? rows.OrderByDescending(key) : rows.OrderBy(key);
        return sorted.ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Pid);
    }

    void Sync(List<ProcRowVM> desired)
    {
        var set = desired.ToHashSet();
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (!set.Contains(Rows[i])) Rows.RemoveAt(i);
        for (var i = 0; i < desired.Count; i++)
        {
            if (i < Rows.Count && ReferenceEquals(Rows[i], desired[i])) continue;
            var j = -1;
            for (var k = i + 1; k < Rows.Count; k++) if (ReferenceEquals(Rows[k], desired[i])) { j = k; break; }
            if (j >= 0) Rows.Move(j, i); else Rows.Insert(i, desired[i]);
        }
    }

    void EndTask()
    {
        if (SelectedRow is not { } row) return;
        var what = row.Pids.Count > 1 ? $"all {row.Pids.Count} \"{row.Name}\" processes" : $"\"{row.Name}\" (PID {row.Pid})";
        if (MessageBox.Show($"End {what}?\n\nUnsaved data in that app will be lost.", "End task", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var failed = 0;
        foreach (var pid in row.Pids)
        {
            try { using var p = Process.GetProcessById(pid); p.Kill(); }
            catch { failed++; }
        }
        if (failed > 0)
            MessageBox.Show(failed == row.Pids.Count
                    ? "Windows denied access. Protected system processes (like csrss or the System process) can't be ended, even by Task Manager."
                    : $"{failed} of {row.Pids.Count} processes could not be ended (access denied).",
                "End task", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void OpenLocation()
    {
        if (SelectedRow?.Path is { } path && File.Exists(path))
            Process.Start("explorer.exe", $"/select,\"{path}\"");
    }
}
