using System.Text.Json;
using Microsoft.Win32;

namespace Pulse.Services;

public sealed class AppSettings
{
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulse");
    static string FilePath => Path.Combine(DataDir, "settings.json");
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public int IntervalMs { get; set; } = 1000;
    public int LiveWindowSeconds { get; set; } = 60;
    public int RetentionDays { get; set; } = 90;
    public bool RecordAppHistory { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool AlwaysOnTop { get; set; }
    public bool GroupByApp { get; set; } = true;
    public string ProcessGpu { get; set; } = "";
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch (Exception ex) { App.Log(ex); }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>
    /// Pulse runs elevated, and Windows won't start elevated apps from the Run key at sign-in,
    /// so startup uses a scheduled task with highest privileges (like Task Manager's own startup).
    /// </summary>
    public static void ApplyStartup(bool enabled)
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                key?.DeleteValue("Pulse", false);
            var args = enabled
                ? $"/Create /F /TN \"Pulse\" /SC ONLOGON /RL HIGHEST /DELAY 0000:15 /TR \"\\\"{Environment.ProcessPath}\\\" --tray\""
                : "/Delete /F /TN \"Pulse\"";
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            });
            p?.WaitForExit(10000);
            if (p is { ExitCode: not 0 } && enabled) App.Log(new Exception("schtasks failed: " + p.StandardError.ReadToEnd()));
        }
        catch (Exception ex) { App.Log(ex); }
    }

    public static bool IsElevated()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}
