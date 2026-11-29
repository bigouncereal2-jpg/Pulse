namespace Pulse.Services;

public static class Fmt
{
    static readonly string[] ByteUnits = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(double v, int decimals = 1)
    {
        var i = 0;
        while (Math.Abs(v) >= 1024 && i < ByteUnits.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:0} B" : v.ToString(v >= 100 ? "0" : "0." + new string('0', decimals)) + " " + ByteUnits[i];
    }

    public static string Rate(double bytesPerSec) => Bytes(bytesPerSec) + "/s";

    public static string Bits(double bytesPerSec)
    {
        var v = bytesPerSec * 8;
        string[] u = ["bps", "Kbps", "Mbps", "Gbps"];
        var i = 0;
        while (v >= 1000 && i < u.Length - 1) { v /= 1000; i++; }
        return i == 0 ? $"{v:0} {u[i]}" : $"{v:0.0} {u[i]}";
    }

    public static string Gb(double bytes) => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";

    public static string Pct(double v) => $"{v:0}%";

    public static string Uptime(TimeSpan t) => $"{(int)t.TotalDays}:{t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
        if (t.TotalMinutes >= 1) return $"{t.Minutes}m {t.Seconds:00}s";
        return seconds < 1 && seconds > 0 ? "<1s" : $"{t.Seconds}s";
    }

    public static string Cache(long kb) => kb >= 1024 ? $"{kb / 1024.0:0.#} MB" : $"{kb} KB";
}
