using System.Diagnostics;
using System.Windows;
using Pulse.Services;

namespace Pulse.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    readonly Sampler _sampler;
    readonly HistoryStore _store;
    string _page = "performance", _navCpu = "", _navMem = "", _navGpu = "", _dbSize = "";
    bool _paused;
    DateTime _lastHistoryRefresh;

    public AppSettings Settings { get; }
    public PerformanceVM Performance { get; } = new();
    public ProcessesVM Processes { get; } = new();
    public HistoryVM History { get; }
    public AppHistoryVM AppHistory { get; }
    public event Action<Snapshot>? Updated;
    public bool WindowVisible { get; set; } = true;
    public string? PendingDevice { get; set; }

    public MainViewModel(AppSettings settings, Sampler sampler, HistoryStore store)
    {
        Settings = settings;
        _sampler = sampler;
        _store = store;
        History = new HistoryVM(store);
        AppHistory = new AppHistoryVM(store);
        Processes.GroupByApp = settings.GroupByApp;
        Processes.GroupChanged += v => { Settings.GroupByApp = v; Settings.Save(); };
        Processes.PreferredGpu = settings.ProcessGpu;
        Processes.GpuChanged += luid => { if (Settings.ProcessGpu != luid) { Settings.ProcessGpu = luid; Settings.Save(); } };
        Performance.SetWindow(settings.LiveWindowSeconds, settings.IntervalMs / 1000.0);
        _sampler.IntervalMs = settings.IntervalMs;
        _store.RetentionDays = settings.RetentionDays;
        _store.RecordApps = settings.RecordAppHistory;
        _sampler.Sampled += OnSampled;

        OpenDataFolderCommand = new RelayCommand(() => Process.Start("explorer.exe", $"\"{AppSettings.DataDir}\""));
        ClearHistoryCommand = new RelayCommand(ClearHistory);
        NavigateCommand = new RelayCommand(p => Page = p as string ?? "performance");
        PauseCommand = new RelayCommand(() => Paused = !Paused);
        UpdateDbSize();
    }

    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand ClearHistoryCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand PauseCommand { get; }

    public string Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            Processes.Active = value == "processes";
            if (value == "processes") Processes.Rebuild();
            if (value == "history") { History.Refresh(); _lastHistoryRefresh = DateTime.Now; }
            if (value == "apphistory") { AppHistory.Refresh(); _lastHistoryRefresh = DateTime.Now; }
            if (value == "settings") UpdateDbSize();
        }
    }

    public bool Paused { get => _paused; set => Set(ref _paused, value); }
    public string NavCpu { get => _navCpu; set => Set(ref _navCpu, value); }
    public string NavMem { get => _navMem; set => Set(ref _navMem, value); }
    public string NavGpu { get => _navGpu; set => Set(ref _navGpu, value); }
    public string DataFolder => AppSettings.DataDir;
    public string DbSize { get => _dbSize; set => Set(ref _dbSize, value); }

    void OnSampled(Snapshot s)
    {
        _store.Add(s);
        Application.Current?.Dispatcher.BeginInvoke(() => Apply(s));
    }

    void Apply(Snapshot s)
    {
        Updated?.Invoke(s);
        NavCpu = $"{s.Cpu.Total:0}%";
        NavMem = $"{s.Mem.Percent:0}%";
        NavGpu = s.Gpus.Count == 0 ? "—" : $"{s.Gpus.Max(g => g.Util):0}%";
        if (Paused) return;
        Performance.Update(s);
        if (PendingDevice != null && Performance.Devices.FirstOrDefault(d => d.Id.StartsWith(PendingDevice, StringComparison.OrdinalIgnoreCase)) is { } dev)
        {
            Performance.SelectedDevice = dev;
            PendingDevice = null;
        }
        Processes.Active = Page == "processes" && WindowVisible;
        Processes.Update(s);
        if (Page == "history" && WindowVisible && (DateTime.Now - _lastHistoryRefresh).TotalSeconds >= 30)
        {
            _lastHistoryRefresh = DateTime.Now;
            History.Refresh();
        }
        if (Page == "apphistory" && WindowVisible && (DateTime.Now - _lastHistoryRefresh).TotalSeconds >= 60)
        {
            _lastHistoryRefresh = DateTime.Now;
            AppHistory.Refresh();
        }
    }

    void UpdateDbSize() => DbSize = Fmt.Bytes(_store.SizeBytes());

    void ClearHistory()
    {
        if (MessageBox.Show("Delete all recorded usage history? This can't be undone.", "Clear history",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _store.Clear();
        UpdateDbSize();
        History.Refresh();
        AppHistory.Refresh();
    }

    // ---------- Settings (bound from the Settings page) ----------
    public int IntervalMs
    {
        get => Settings.IntervalMs;
        set
        {
            Settings.IntervalMs = value;
            _sampler.IntervalMs = value;
            Performance.SetWindow(Settings.LiveWindowSeconds, value / 1000.0);
            Save();
        }
    }

    public int LiveWindowSeconds
    {
        get => Settings.LiveWindowSeconds;
        set
        {
            Settings.LiveWindowSeconds = value;
            Performance.SetWindow(value, Settings.IntervalMs / 1000.0);
            Save();
        }
    }

    public int RetentionDays { get => Settings.RetentionDays; set { Settings.RetentionDays = value; _store.RetentionDays = value; Save(); } }
    public bool RecordAppHistory { get => Settings.RecordAppHistory; set { Settings.RecordAppHistory = value; _store.RecordApps = value; Save(); } }
    public bool CloseToTray { get => Settings.CloseToTray; set { Settings.CloseToTray = value; Save(); } }
    public bool StartWithWindows { get => Settings.StartWithWindows; set { Settings.StartWithWindows = value; AppSettings.ApplyStartup(value); Save(); } }

    public bool AlwaysOnTop
    {
        get => Settings.AlwaysOnTop;
        set
        {
            Settings.AlwaysOnTop = value;
            if (Application.Current.MainWindow != null) Application.Current.MainWindow.Topmost = value;
            Save();
        }
    }

    void Save([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        Raise(name);
        Settings.Save();
    }
}
