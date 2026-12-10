using System.Windows;
using System.Windows.Threading;
using Pulse.Services;
using Pulse.ViewModels;

namespace Pulse;

public partial class App : Application
{
    const string InstanceName = "Pulse.TaskManager.SingleInstance";
    Mutex? _mutex;
    EventWaitHandle? _showSignal;
    Sampler? _sampler;
    HistoryStore? _store;
    TrayIcon? _tray;
    MainWindow? _window;
    MainViewModel? _vm;
    AppSettings? _settings;
    bool _exiting;

    static readonly object LogLock = new();

    public static void Log(Exception ex)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(AppSettings.DataDir);
                File.AppendAllText(Path.Combine(AppSettings.DataDir, "error.log"), $"[{DateTime.Now:u}] {ex}\n\n");
            }
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, InstanceName, out var first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
        if (!first)
        {
            _showSignal.Set();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) => { Log(args.Exception); args.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => { if (args.ExceptionObject is Exception ex) Log(ex); };

        base.OnStartup(e);
        // Like Task Manager: with an admin token, enable SeDebugPrivilege so system and service processes can be ended.
        if (AppSettings.IsElevated())
        {
            try { System.Diagnostics.Process.EnterDebugMode(); } catch (Exception ex) { Log(ex); }
        }
        _settings = AppSettings.Load();
        if (_settings.StartWithWindows) AppSettings.ApplyStartup(true);
        HardwareInfo.Load();
        _store = new HistoryStore();
        _sampler = new Sampler();
        _vm = new MainViewModel(_settings, _sampler, _store);
        _window = new MainWindow(_vm);
        MainWindow = _window;
        _window.Closing += (_, args) =>
        {
            if (_exiting || !_settings.CloseToTray) { ExitApp(); return; }
            args.Cancel = true;
            HideWindow();
        };

        _tray = new TrayIcon(ShowWindow, ExitApp);
        _vm.Updated += s => _tray.Update(s);

        new Thread(() =>
        {
            while (_showSignal.WaitOne())
                Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true, Name = "Pulse single-instance" }.Start();

        var pageArg = e.Args.FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));
        if (pageArg != null) _vm.Page = pageArg["--page=".Length..];
        _vm.PendingDevice = e.Args.FirstOrDefault(a => a.StartsWith("--device=", StringComparison.OrdinalIgnoreCase))?["--device=".Length..];
        _sampler.Start();
        var startHidden = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        if (!startHidden) ShowWindow();
        else _vm.WindowVisible = false;
    }

    void ShowWindow()
    {
        if (_window == null || _vm == null) return;
        _vm.WindowVisible = true;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;
        _window.Topmost = _settings?.AlwaysOnTop ?? false;
    }

    void HideWindow()
    {
        if (_window == null || _vm == null) return;
        _window.SaveBounds();
        _vm.WindowVisible = false;
        _window.Hide();
    }

    void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _window?.SaveBounds();
        _settings?.Save();
        _sampler?.Dispose();
        _store?.Dispose();
        _tray?.Dispose();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Shutdown));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exiting && _sampler != null)
        {
            _sampler.Dispose();
            _store?.Dispose();
            _tray?.Dispose();
        }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
