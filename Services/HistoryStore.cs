using Microsoft.Data.Sqlite;

namespace Pulse.Services;

public sealed class HistorySeries
{
    public long Start;
    public int Bucket;
    public int Count;
    public double[] Cpu = [], CpuMax = [], Mem = [], MemMax = [], Disk = [], DiskMax = [], DiskRead = [], DiskWrite = [],
        NetRecv = [], NetSent = [], Gpu = [], GpuMax = [], Power = [], PowerMax = [], CpuW = [], GpuW = [];
    public double EnergyWh;
    public double RecordedSeconds, TotalRecv, TotalSent, TotalRead, TotalWrite;
    public DateTime? FirstRecord;
}

public sealed record MomentApp(string App, string Display, string? Path, double CpuSeconds, double GpuSeconds, double DiskBytes, double PeakMemory);

public sealed class MomentData
{
    public double Seconds;
    public List<MomentApp> Apps = [];
}

public sealed record AppUsage(string App, string Display, string? Path, double CpuSeconds, double GpuSeconds,
    double ReadBytes, double WriteBytes, double PeakMemory, double SeenSeconds);

/// <summary>Persists per-minute system aggregates and hourly per-app usage in SQLite.</summary>
public sealed class HistoryStore : IDisposable
{
    sealed class MinuteAgg
    {
        public int N;
        public int PowerN;
        public double Power, PowerMax, CpuW, GpuW;
        public double Secs, Cpu, CpuMax, Mem, MemMax, MemUsed, Disk, DiskMax, DiskRead, DiskWrite, NetRecv, NetSent, Gpu, GpuMax, GpuMem;
    }

    sealed class AppAgg
    {
        public string Display = "";
        public string? Path;
        public double Cpu, Gpu, Read, PeakMem, Seen;
    }

    readonly string _connString;
    readonly SqliteConnection _writer;
    readonly object _lock = new();
    MinuteAgg _cur = new();
    long _curMinute;
    Dictionary<string, AppAgg> _apps = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, AppAgg> _minuteApps = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _knownApps = new(StringComparer.OrdinalIgnoreCase);
    DateTime _lastCleanup = DateTime.MinValue;

    public bool RecordApps { get; set; } = true;
    public int RetentionDays { get; set; } = 90;
    public string DbPath { get; }

    public HistoryStore()
    {
        Directory.CreateDirectory(AppSettings.DataDir);
        DbPath = Path.Combine(AppSettings.DataDir, "history.db");
        _connString = new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString();
        _writer = new SqliteConnection(_connString);
        _writer.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS samples(
                ts INTEGER PRIMARY KEY, secs REAL, cpu REAL, cpu_max REAL, mem REAL, mem_max REAL, mem_used REAL,
                disk REAL, disk_max REAL, disk_read REAL, disk_write REAL, net_recv REAL, net_sent REAL,
                gpu REAL, gpu_max REAL, gpu_mem REAL);
            CREATE TABLE IF NOT EXISTS app_usage(
                hour INTEGER, app TEXT, cpu_s REAL, gpu_s REAL, read_b REAL, write_b REAL, peak_mem REAL, seen_s REAL,
                PRIMARY KEY(hour, app));
            CREATE TABLE IF NOT EXISTS apps(app TEXT PRIMARY KEY, display TEXT, path TEXT);
            CREATE TABLE IF NOT EXISTS app_minute(
                ts INTEGER, app TEXT, cpu_s REAL, gpu_s REAL, disk_b REAL, mem REAL,
                PRIMARY KEY(ts, app)) WITHOUT ROWID;
            """);
        foreach (var col in new[] { "power", "power_max", "cpu_w", "gpu_w" })
        {
            try { Exec($"ALTER TABLE samples ADD COLUMN {col} REAL"); } catch (SqliteException) { }
        }
    }

    void Exec(string sql)
    {
        using var cmd = _writer.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Called from the sampler thread on every tick.</summary>
    public void Add(Snapshot s)
    {
        var minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60 * 60;
        lock (_lock)
        {
            if (_curMinute != 0 && minute != _curMinute) FlushLocked();
            _curMinute = minute;
            var a = _cur;
            a.N++;
            a.Secs += s.Interval;
            a.Cpu += s.Cpu.Total;
            a.CpuMax = Math.Max(a.CpuMax, s.Cpu.Total);
            a.Mem += s.Mem.Percent;
            a.MemMax = Math.Max(a.MemMax, s.Mem.Percent);
            a.MemUsed += s.Mem.Used;
            var disk = s.Disks.Count == 0 ? 0 : s.Disks.Max(d => d.Active);
            a.Disk += disk;
            a.DiskMax = Math.Max(a.DiskMax, disk);
            a.DiskRead += s.Disks.Sum(d => d.ReadBps);
            a.DiskWrite += s.Disks.Sum(d => d.WriteBps);
            a.NetRecv += s.Nets.Sum(n => n.RecvBps);
            a.NetSent += s.Nets.Sum(n => n.SendBps);
            var gpu = s.Gpus.Count == 0 ? 0 : s.Gpus.Max(g => g.Util);
            a.Gpu += gpu;
            a.GpuMax = Math.Max(a.GpuMax, gpu);
            a.GpuMem += s.Gpus.Sum(g => (double)g.DedicatedUsed);
            if (s.Power.Available)
            {
                a.PowerN++;
                a.Power += s.Power.TotalW;
                a.PowerMax = Math.Max(a.PowerMax, s.Power.TotalW);
                a.CpuW += s.Power.CpuPackageW ?? 0;
                a.GpuW += s.Power.GpuW ?? 0;
            }

            if (!RecordApps) return;
            foreach (var grp in s.Procs.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (!_apps.TryGetValue(grp.Key, out var ag))
                {
                    var first = grp.First();
                    _apps[grp.Key] = ag = new AppAgg { Display = first.Display, Path = first.Path };
                }
                foreach (var p in grp)
                {
                    ag.Cpu += p.CpuSeconds;
                    ag.Gpu += p.Gpu / 100 * s.Interval;
                    ag.Read += p.DiskBytes;
                    if (ag.Path == null && p.Path != null) ag.Path = p.Path;
                }
                var mem = grp.Sum(p => (double)p.Memory);
                ag.PeakMem = Math.Max(ag.PeakMem, mem);
                ag.Seen += s.Interval;

                if (!_minuteApps.TryGetValue(grp.Key, out var ma))
                    _minuteApps[grp.Key] = ma = new AppAgg { Display = ag.Display, Path = ag.Path };
                ma.Cpu += grp.Sum(p => p.CpuSeconds);
                ma.Gpu += grp.Sum(p => p.Gpu) / 100 * s.Interval;
                ma.Read += grp.Sum(p => p.DiskBytes);
                ma.PeakMem = Math.Max(ma.PeakMem, mem);
            }
        }
    }

    public void Flush()
    {
        lock (_lock) FlushLocked();
    }

    void FlushLocked()
    {
        if (_cur.N == 0 && _apps.Count == 0) return;
        try
        {
            using var tx = _writer.BeginTransaction();
            if (_cur.N > 0)
            {
                var a = _cur;
                double n = a.N;
                using var cmd = _writer.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO samples(ts,secs,cpu,cpu_max,mem,mem_max,mem_used,disk,disk_max,disk_read,disk_write,net_recv,net_sent,gpu,gpu_max,gpu_mem,power,power_max,cpu_w,gpu_w)
                    VALUES($ts,$secs,$cpu,$cpuMax,$mem,$memMax,$memUsed,$disk,$diskMax,$dr,$dw,$nr,$ns,$gpu,$gpuMax,$gpuMem,$pw,$pwMax,$cpuW,$gpuW)
                    ON CONFLICT(ts) DO UPDATE SET secs=secs+excluded.secs, cpu=(cpu+excluded.cpu)/2, cpu_max=MAX(cpu_max,excluded.cpu_max),
                      mem=(mem+excluded.mem)/2, mem_max=MAX(mem_max,excluded.mem_max), mem_used=excluded.mem_used,
                      disk=(disk+excluded.disk)/2, disk_max=MAX(disk_max,excluded.disk_max), disk_read=(disk_read+excluded.disk_read)/2,
                      disk_write=(disk_write+excluded.disk_write)/2, net_recv=(net_recv+excluded.net_recv)/2, net_sent=(net_sent+excluded.net_sent)/2,
                      gpu=(gpu+excluded.gpu)/2, gpu_max=MAX(gpu_max,excluded.gpu_max), gpu_mem=excluded.gpu_mem,
                      power=COALESCE((power+excluded.power)/2, excluded.power, power), power_max=MAX(COALESCE(power_max,0),COALESCE(excluded.power_max,0)),
                      cpu_w=COALESCE((cpu_w+excluded.cpu_w)/2, excluded.cpu_w, cpu_w), gpu_w=COALESCE((gpu_w+excluded.gpu_w)/2, excluded.gpu_w, gpu_w)
                    """;
                cmd.Parameters.AddWithValue("$ts", _curMinute);
                cmd.Parameters.AddWithValue("$secs", a.Secs);
                cmd.Parameters.AddWithValue("$cpu", a.Cpu / n);
                cmd.Parameters.AddWithValue("$cpuMax", a.CpuMax);
                cmd.Parameters.AddWithValue("$mem", a.Mem / n);
                cmd.Parameters.AddWithValue("$memMax", a.MemMax);
                cmd.Parameters.AddWithValue("$memUsed", a.MemUsed / n);
                cmd.Parameters.AddWithValue("$disk", a.Disk / n);
                cmd.Parameters.AddWithValue("$diskMax", a.DiskMax);
                cmd.Parameters.AddWithValue("$dr", a.DiskRead / n);
                cmd.Parameters.AddWithValue("$dw", a.DiskWrite / n);
                cmd.Parameters.AddWithValue("$nr", a.NetRecv / n);
                cmd.Parameters.AddWithValue("$ns", a.NetSent / n);
                cmd.Parameters.AddWithValue("$gpu", a.Gpu / n);
                cmd.Parameters.AddWithValue("$gpuMax", a.GpuMax);
                cmd.Parameters.AddWithValue("$gpuMem", a.GpuMem / n);
                object PN(double v) => a.PowerN > 0 ? v / a.PowerN : DBNull.Value;
                cmd.Parameters.AddWithValue("$pw", PN(a.Power));
                cmd.Parameters.AddWithValue("$pwMax", a.PowerN > 0 ? a.PowerMax : DBNull.Value);
                cmd.Parameters.AddWithValue("$cpuW", PN(a.CpuW));
                cmd.Parameters.AddWithValue("$gpuW", PN(a.GpuW));
                cmd.ExecuteNonQuery();
            }

            var hour = _curMinute / 3600 * 3600;
            foreach (var (app, ag) in _apps)
            {
                using var cmd = _writer.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO app_usage VALUES($h,$app,$cpu,$gpu,$r,$w,$mem,$seen)
                    ON CONFLICT(hour, app) DO UPDATE SET cpu_s=cpu_s+excluded.cpu_s, gpu_s=gpu_s+excluded.gpu_s,
                      read_b=read_b+excluded.read_b, write_b=write_b+excluded.write_b,
                      peak_mem=MAX(peak_mem,excluded.peak_mem), seen_s=seen_s+excluded.seen_s
                    """;
                cmd.Parameters.AddWithValue("$h", hour);
                cmd.Parameters.AddWithValue("$app", app);
                cmd.Parameters.AddWithValue("$cpu", ag.Cpu);
                cmd.Parameters.AddWithValue("$gpu", ag.Gpu);
                cmd.Parameters.AddWithValue("$r", ag.Read);
                cmd.Parameters.AddWithValue("$w", 0.0);
                cmd.Parameters.AddWithValue("$mem", ag.PeakMem);
                cmd.Parameters.AddWithValue("$seen", ag.Seen);
                cmd.ExecuteNonQuery();

                if (_knownApps.Add(app))
                {
                    using var c2 = _writer.CreateCommand();
                    c2.Transaction = tx;
                    c2.CommandText = "INSERT INTO apps VALUES($app,$d,$p) ON CONFLICT(app) DO UPDATE SET display=excluded.display, path=COALESCE(excluded.path, path)";
                    c2.Parameters.AddWithValue("$app", app);
                    c2.Parameters.AddWithValue("$d", ag.Display);
                    c2.Parameters.AddWithValue("$p", (object?)ag.Path ?? DBNull.Value);
                    c2.ExecuteNonQuery();
                }
            }
            // Per-minute snapshot of the apps that mattered (powers "apps at this moment" on the history page).
            if (_minuteApps.Count > 0)
            {
                var keep = _minuteApps.OrderByDescending(a => a.Value.Cpu).Take(25)
                    .Concat(_minuteApps.OrderByDescending(a => a.Value.Gpu).Take(10))
                    .Concat(_minuteApps.OrderByDescending(a => a.Value.PeakMem).Take(15))
                    .Concat(_minuteApps.OrderByDescending(a => a.Value.Read).Take(10))
                    .DistinctBy(a => a.Key);
                foreach (var (app, ma) in keep)
                {
                    using var cmd = _writer.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO app_minute VALUES($ts,$app,$cpu,$gpu,$disk,$mem)
                        ON CONFLICT(ts, app) DO UPDATE SET cpu_s=cpu_s+excluded.cpu_s, gpu_s=gpu_s+excluded.gpu_s,
                          disk_b=disk_b+excluded.disk_b, mem=MAX(mem,excluded.mem)
                        """;
                    cmd.Parameters.AddWithValue("$ts", _curMinute);
                    cmd.Parameters.AddWithValue("$app", app);
                    cmd.Parameters.AddWithValue("$cpu", ma.Cpu);
                    cmd.Parameters.AddWithValue("$gpu", ma.Gpu);
                    cmd.Parameters.AddWithValue("$disk", ma.Read);
                    cmd.Parameters.AddWithValue("$mem", ma.PeakMem);
                    cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
        catch (Exception ex) { App.Log(ex); }
        _cur = new MinuteAgg();
        _apps = new(StringComparer.OrdinalIgnoreCase);
        _minuteApps = new(StringComparer.OrdinalIgnoreCase);

        if ((DateTime.Now - _lastCleanup).TotalHours >= 6) Cleanup();
    }

    void Cleanup()
    {
        _lastCleanup = DateTime.Now;
        try
        {
            var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays).ToUnixTimeSeconds();
            using var cmd = _writer.CreateCommand();
            cmd.CommandText = "DELETE FROM samples WHERE ts < $c; DELETE FROM app_usage WHERE hour < $c; DELETE FROM app_minute WHERE ts < $c;";
            cmd.Parameters.AddWithValue("$c", cutoff);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    public HistorySeries Query(TimeSpan range)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var bucket = (int)Math.Max(60, Math.Ceiling(range.TotalSeconds / 360 / 60) * 60);
        var start = (now - (long)range.TotalSeconds) / bucket * bucket;
        var count = (int)((now - start) / bucket) + 1;
        var s = new HistorySeries { Start = start, Bucket = bucket, Count = count };
        double[] New() { var a = new double[count]; Array.Fill(a, double.NaN); return a; }
        s.Cpu = New(); s.CpuMax = New(); s.Mem = New(); s.MemMax = New(); s.Disk = New(); s.DiskMax = New();
        s.DiskRead = New(); s.DiskWrite = New(); s.NetRecv = New(); s.NetSent = New(); s.Gpu = New(); s.GpuMax = New();
        s.Power = New(); s.PowerMax = New(); s.CpuW = New(); s.GpuW = New();

        var rows = new List<double[]>();
        using (var conn = new SqliteConnection(_connString))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT (ts/$b)*$b, AVG(cpu), MAX(cpu_max), AVG(mem), MAX(mem_max), AVG(disk), MAX(disk_max), AVG(disk_read), AVG(disk_write),
                       AVG(net_recv), AVG(net_sent), AVG(gpu), MAX(gpu_max), SUM(secs), SUM(net_recv*secs), SUM(net_sent*secs),
                       SUM(disk_read*secs), SUM(disk_write*secs),
                       AVG(power), MAX(power_max), AVG(cpu_w), AVG(gpu_w), SUM(power*secs)
                FROM samples WHERE ts >= $from GROUP BY 1 ORDER BY 1
                """;
            cmd.Parameters.AddWithValue("$b", bucket);
            cmd.Parameters.AddWithValue("$from", start);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var row = new double[23];
                for (var i = 0; i < 23; i++) row[i] = r.IsDBNull(i) ? (i >= 18 && i <= 21 ? double.NaN : 0) : r.GetDouble(i);
                rows.Add(row);
            }
            using var first = conn.CreateCommand();
            first.CommandText = "SELECT MIN(ts) FROM samples";
            if (first.ExecuteScalar() is long ts) s.FirstRecord = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime;
        }

        lock (_lock)
        {
            if (_cur.N > 0)
            {
                var a = _cur; double n = a.N;
                rows.Add([_curMinute / bucket * bucket, a.Cpu / n, a.CpuMax, a.Mem / n, a.MemMax, a.Disk / n, a.DiskMax, a.DiskRead / n, a.DiskWrite / n,
                    a.NetRecv / n, a.NetSent / n, a.Gpu / n, a.GpuMax, a.Secs, a.NetRecv / n * a.Secs, a.NetSent / n * a.Secs, a.DiskRead / n * a.Secs, a.DiskWrite / n * a.Secs,
                    a.PowerN > 0 ? a.Power / a.PowerN : double.NaN, a.PowerN > 0 ? a.PowerMax : double.NaN,
                    a.PowerN > 0 ? a.CpuW / a.PowerN : double.NaN, a.PowerN > 0 ? a.GpuW / a.PowerN : double.NaN,
                    a.PowerN > 0 ? a.Power / a.PowerN * a.Secs : 0]);
                s.FirstRecord ??= DateTimeOffset.FromUnixTimeSeconds(_curMinute).LocalDateTime;
            }
        }

        foreach (var row in rows)
        {
            var i = (int)(((long)row[0] - start) / bucket);
            if (i < 0 || i >= count) continue;
            var merge = !double.IsNaN(s.Cpu[i]);
            static double Avg(double old, double v, bool m) => m ? (old + v) / 2 : v;
            static double Max(double old, double v, bool m) => m ? Math.Max(old, v) : v;
            s.Cpu[i] = Avg(s.Cpu[i], row[1], merge); s.CpuMax[i] = Max(s.CpuMax[i], row[2], merge);
            s.Mem[i] = Avg(s.Mem[i], row[3], merge); s.MemMax[i] = Max(s.MemMax[i], row[4], merge);
            s.Disk[i] = Avg(s.Disk[i], row[5], merge); s.DiskMax[i] = Max(s.DiskMax[i], row[6], merge);
            s.DiskRead[i] = Avg(s.DiskRead[i], row[7], merge); s.DiskWrite[i] = Avg(s.DiskWrite[i], row[8], merge);
            s.NetRecv[i] = Avg(s.NetRecv[i], row[9], merge); s.NetSent[i] = Avg(s.NetSent[i], row[10], merge);
            s.Gpu[i] = Avg(s.Gpu[i], row[11], merge); s.GpuMax[i] = Max(s.GpuMax[i], row[12], merge);
            static double AvgN(double old, double v, bool m) => double.IsNaN(v) ? old : m && !double.IsNaN(old) ? (old + v) / 2 : v;
            static double MaxN(double old, double v) => double.IsNaN(v) ? old : double.IsNaN(old) ? v : Math.Max(old, v);
            s.Power[i] = AvgN(s.Power[i], row[18], merge); s.PowerMax[i] = MaxN(s.PowerMax[i], row[19]);
            s.CpuW[i] = AvgN(s.CpuW[i], row[20], merge); s.GpuW[i] = AvgN(s.GpuW[i], row[21], merge);
            s.EnergyWh += row[22] / 3600;
            s.RecordedSeconds += row[13]; s.TotalRecv += row[14]; s.TotalSent += row[15]; s.TotalRead += row[16]; s.TotalWrite += row[17];
        }
        return s;
    }

    public List<AppUsage> QueryApps(DateTime fromLocal)
    {
        Flush();
        var from = new DateTimeOffset(fromLocal).ToUnixTimeSeconds() / 3600 * 3600;
        var list = new List<AppUsage>();
        using var conn = new SqliteConnection(_connString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT u.app, COALESCE(a.display, u.app), a.path, SUM(cpu_s), SUM(gpu_s), SUM(read_b), SUM(write_b), MAX(peak_mem), SUM(seen_s)
            FROM app_usage u LEFT JOIN apps a ON a.app = u.app
            WHERE hour >= $from GROUP BY u.app ORDER BY 4 DESC LIMIT 300
            """;
        cmd.Parameters.AddWithValue("$from", from);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new AppUsage(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8)));
        return list;
    }

    /// <summary>Apps that were running in [from, to) (unix seconds), including the minute still being recorded.</summary>
    public MomentData QueryMoment(long from, long to)
    {
        var d = new MomentData();
        var map = new Dictionary<string, MomentApp>(StringComparer.OrdinalIgnoreCase);
        using (var conn = new SqliteConnection(_connString))
        {
            conn.Open();
            using var secs = conn.CreateCommand();
            secs.CommandText = "SELECT COALESCE(SUM(secs), 0) FROM samples WHERE ts >= $f AND ts < $t";
            secs.Parameters.AddWithValue("$f", from);
            secs.Parameters.AddWithValue("$t", to);
            d.Seconds = Convert.ToDouble(secs.ExecuteScalar());

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT m.app, COALESCE(a.display, m.app), a.path, SUM(cpu_s), SUM(gpu_s), SUM(disk_b), MAX(mem)
                FROM app_minute m LEFT JOIN apps a ON a.app = m.app
                WHERE ts >= $f AND ts < $t GROUP BY m.app
                """;
            cmd.Parameters.AddWithValue("$f", from);
            cmd.Parameters.AddWithValue("$t", to);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                map[r.GetString(0)] = new MomentApp(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                    r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6));
        }
        lock (_lock)
        {
            if (_curMinute >= from && _curMinute < to && _cur.N > 0)
            {
                d.Seconds += _cur.Secs;
                foreach (var (app, ma) in _minuteApps)
                {
                    var prev = map.GetValueOrDefault(app);
                    map[app] = new MomentApp(app, prev?.Display ?? ma.Display, prev?.Path ?? ma.Path,
                        (prev?.CpuSeconds ?? 0) + ma.Cpu, (prev?.GpuSeconds ?? 0) + ma.Gpu,
                        (prev?.DiskBytes ?? 0) + ma.Read, Math.Max(prev?.PeakMemory ?? 0, ma.PeakMem));
                }
            }
        }
        d.Apps = map.Values.ToList();
        return d;
    }

    public void Clear()
    {
        lock (_lock)
        {
            _cur = new MinuteAgg();
            _apps = new(StringComparer.OrdinalIgnoreCase);
            _minuteApps = new(StringComparer.OrdinalIgnoreCase);
            _knownApps.Clear();
            Exec("DELETE FROM samples; DELETE FROM app_usage; DELETE FROM app_minute; DELETE FROM apps; VACUUM;");
        }
    }

    public long SizeBytes()
    {
        long total = 0;
        foreach (var f in new[] { DbPath, DbPath + "-wal" })
            if (File.Exists(f)) total += new FileInfo(f).Length;
        return total;
    }

    public void Dispose()
    {
        Flush();
        _writer.Dispose();
    }
}
