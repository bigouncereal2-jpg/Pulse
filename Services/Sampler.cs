using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Pulse.Interop;

namespace Pulse.Services;

/// <summary>Background sampler: collects CPU, memory, disk, network, GPU and per-process metrics on a fixed interval.</summary>
public sealed unsafe partial class Sampler : IDisposable
{
    readonly Thread _thread;
    readonly AutoResetEvent _wake = new(false);
    volatile bool _stop;

    readonly PdhQuery _q = new();
    readonly PdhQuery.Counter? _cpuTotal, _cpuCores, _cpuPerf, _cpuFreq;
    readonly PdhQuery.Counter? _diskIdle, _diskRead, _diskWrite, _diskLatency;
    readonly PdhQuery.Counter? _gpuEngine, _gpuDedicated, _gpuShared;
    readonly PdhQuery.Counter? _energy;
    readonly BatteryReader _battery = new();
    readonly PdhQuery.Counter? _memModified, _memStandbyNormal, _memStandbyReserve, _memStandbyCore, _memFree;

    long _lastTimestamp;
    public int IntervalMs { get; set; } = 1000;
    public event Action<Snapshot>? Sampled;
    public Snapshot? Latest { get; private set; }

    public Sampler()
    {
        _cpuTotal = _q.Add(@"\Processor Information(_Total)\% Processor Utility") ?? _q.Add(@"\Processor Information(_Total)\% Processor Time");
        _cpuCores = _q.Add(@"\Processor Information(*)\% Processor Utility") ?? _q.Add(@"\Processor Information(*)\% Processor Time");
        _cpuPerf = _q.Add(@"\Processor Information(_Total)\% Processor Performance");
        _cpuFreq = _q.Add(@"\Processor Information(_Total)\Processor Frequency");
        _diskIdle = _q.Add(@"\PhysicalDisk(*)\% Idle Time");
        _diskRead = _q.Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
        _diskWrite = _q.Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
        _diskLatency = _q.Add(@"\PhysicalDisk(*)\Avg. Disk sec/Transfer");
        _gpuEngine = _q.Add(@"\GPU Engine(*)\Utilization Percentage");
        _gpuDedicated = _q.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _gpuShared = _q.Add(@"\GPU Adapter Memory(*)\Shared Usage");
        _energy = _q.Add(@"\Energy Meter(*)\Power");
        _memModified = _q.Add(@"\Memory\Modified Page List Bytes");
        _memStandbyNormal = _q.Add(@"\Memory\Standby Cache Normal Priority Bytes");
        _memStandbyReserve = _q.Add(@"\Memory\Standby Cache Reserve Bytes");
        _memStandbyCore = _q.Add(@"\Memory\Standby Cache Core Bytes");
        _memFree = _q.Add(@"\Memory\Free & Zero Page List Bytes");

        _thread = new Thread(Run) { IsBackground = true, Name = "Pulse sampler" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    public void Start() => _thread.Start();

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(2000);
        _q.Dispose();
        _battery.Dispose();
        if (_procBuf != null) System.Runtime.InteropServices.NativeMemory.Free(_procBuf);
    }

    void Run()
    {
        _q.Collect();
        _lastTimestamp = Stopwatch.GetTimestamp();
        ReadProcesses(0, []);
        ReadNetworks(0);
        while (!_stop)
        {
            var started = Stopwatch.GetTimestamp();
            var wait = Math.Max(50, IntervalMs - (int)Stopwatch.GetElapsedTime(_lastTimestamp, started).TotalMilliseconds);
            _wake.WaitOne(wait);
            if (_stop) break;
            try
            {
                var snap = Collect();
                Latest = snap;
                Sampled?.Invoke(snap);
            }
            catch (Exception ex) { App.Log(ex); }
        }
    }

    Snapshot Collect()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Math.Max(0.05, Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalSeconds);
        _lastTimestamp = now;
        _q.Collect();

        var (gpus, gpuByPid) = ReadGpus();
        var procs = ReadProcesses(elapsed, gpuByPid);
        var cpu = ReadCpu(procs);
        return new Snapshot
        {
            Time = DateTime.Now,
            Interval = elapsed,
            Cpu = cpu,
            Mem = ReadMemory(),
            Disks = ReadDisks(),
            Nets = ReadNetworks(elapsed),
            Gpus = gpus,
            Procs = procs,
            Power = ReadPower(gpus),
        };
    }

    // ---------------- CPU ----------------
    CpuSample ReadCpu(List<ProcSample> procs)
    {
        var cores = (_cpuCores?.Values() ?? [])
            .Where(kv => !kv.Key.Contains("_Total", StringComparison.OrdinalIgnoreCase))
            .Select(kv => (Key: ParseCore(kv.Key), Value: Math.Clamp(kv.Value, 0, 100)))
            .OrderBy(c => c.Key.group).ThenBy(c => c.Key.index)
            .Select(c => c.Value).ToArray();
        var total = _cpuTotal?.Value() is { } t ? Math.Clamp(t, 0, 100) : cores.DefaultIfEmpty(0).Average();
        var baseMhz = _cpuFreq?.Value() ?? 0;
        var perf = _cpuPerf?.Value() ?? 100;
        return new CpuSample
        {
            Total = total,
            Cores = cores,
            BaseGHz = baseMhz / 1000,
            SpeedGHz = baseMhz * perf / 100 / 1000,
            Processes = procs.Count,
            Threads = procs.Sum(p => p.Threads),
            Handles = procs.Sum(p => p.Handles),
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
        };
    }

    static (int group, int index) ParseCore(string name)
    {
        var parts = name.Split(',');
        return parts.Length == 2 && int.TryParse(parts[0], out var g) && int.TryParse(parts[1], out var i) ? (g, i) : (0, 0);
    }

    // ---------------- Memory ----------------
    MemSample ReadMemory()
    {
        var m = new MemSample();
        if (Native.GetPerformanceInfo(out var pi, (uint)sizeof(Native.PERFORMANCE_INFORMATION)))
        {
            var page = (ulong)pi.PageSize;
            m.Total = (ulong)pi.PhysicalTotal * page;
            m.Available = (ulong)pi.PhysicalAvailable * page;
            m.CommitTotal = (ulong)pi.CommitTotal * page;
            m.CommitLimit = (ulong)pi.CommitLimit * page;
            m.Cached = (ulong)pi.SystemCache * page;
            m.PagedPool = (ulong)pi.KernelPaged * page;
            m.NonPagedPool = (ulong)pi.KernelNonpaged * page;
        }
        m.Modified = (ulong)(_memModified?.Value() ?? 0);
        m.Standby = (ulong)((_memStandbyNormal?.Value() ?? 0) + (_memStandbyReserve?.Value() ?? 0) + (_memStandbyCore?.Value() ?? 0));
        m.Free = (ulong)(_memFree?.Value() ?? 0);
        return m;
    }

    // ---------------- Disks ----------------
    readonly Dictionary<string, (ulong cap, ulong free, DateTime at)> _volumeCache = [];

    List<DiskSample> ReadDisks()
    {
        static Dictionary<string, double> Map(PdhQuery.Counter? c) =>
            (c?.Values() ?? []).GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.First().Value);
        var idle = Map(_diskIdle);
        var read = Map(_diskRead);
        var write = Map(_diskWrite);
        var lat = Map(_diskLatency);
        var list = new List<DiskSample>();
        foreach (var (id, idleValue) in idle)
        {
            if (id.Equals("_Total", StringComparison.OrdinalIgnoreCase)) continue;
            var space = id.IndexOf(' ');
            var index = int.TryParse(space > 0 ? id[..space] : id, out var ix) ? ix : list.Count;
            var letters = space > 0 ? id[(space + 1)..].ToUpperInvariant().Trim() : "";
            var (cap, free) = Volumes(letters);
            list.Add(new DiskSample
            {
                Id = id,
                Index = index,
                Letters = letters,
                Active = Math.Clamp(100 - idleValue, 0, 100),
                ReadBps = read.GetValueOrDefault(id),
                WriteBps = write.GetValueOrDefault(id),
                ResponseMs = lat.GetValueOrDefault(id) * 1000,
                Capacity = cap,
                Free = free,
            });
        }
        return list.OrderBy(d => d.Index).ToList();
    }

    (ulong cap, ulong free) Volumes(string letters)
    {
        if (letters.Length == 0) return (0, 0);
        if (_volumeCache.TryGetValue(letters, out var c) && (DateTime.Now - c.at).TotalSeconds < 30) return (c.cap, c.free);
        ulong cap = 0, free = 0;
        foreach (var l in letters.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var d = new DriveInfo(l);
                if (!d.IsReady) continue;
                cap += (ulong)d.TotalSize;
                free += (ulong)d.TotalFreeSpace;
            }
            catch { }
        }
        _volumeCache[letters] = (cap, free, DateTime.Now);
        return (cap, free);
    }

    // ---------------- Network ----------------
    NetworkInterface[] _nics = [];
    DateTime _nicsAt;
    readonly Dictionary<string, (long rx, long tx)> _netLast = [];
    readonly Dictionary<string, (long rx, long tx)> _netBase = [];
    static readonly string[] FilterHints = ["LightWeight Filter", "Packet Scheduler", "NDIS LWF", "Native WiFi Filter", "Virtual WiFi Filter"];
    static readonly string[] VirtualHints = ["virtual", "hyper-v", "vmware", "virtualbox", "tap-", "wan miniport", "npcap", "loopback", "pseudo", "teredo", "isatap", "kernel debug", "wi-fi direct"];

    List<NetSample> ReadNetworks(double elapsed)
    {
        if ((DateTime.Now - _nicsAt).TotalSeconds > 5)
        {
            _nicsAt = DateTime.Now;
            try
            {
                _nics = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up
                                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                                && !VirtualHints.Any(h => n.Description.Contains(h, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                // Drop NDIS filter bindings ("Ethernet 3-QoS Packet Scheduler-0000", "...-WFP ... LightWeight Filter") that mirror a real adapter.
                var names = _nics.Select(n => n.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                _nics = _nics.Where(n =>
                {
                    var dash = n.Name.IndexOf('-');
                    return !(dash > 0 && names.Contains(n.Name[..dash]))
                           && !FilterHints.Any(h => n.Name.Contains(h, StringComparison.OrdinalIgnoreCase));
                }).ToArray();
            }
            catch { _nics = []; }
        }
        var list = new List<NetSample>();
        foreach (var nic in _nics)
        {
            try
            {
                var st = nic.GetIPStatistics();
                long rx = st.BytesReceived, tx = st.BytesSent;
                var s = new NetSample
                {
                    Id = nic.Id,
                    Name = nic.Name,
                    Description = nic.Description,
                    Kind = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Ethernet" : nic.NetworkInterfaceType.ToString(),
                    LinkSpeed = nic.Speed,
                };
                if (_netLast.TryGetValue(nic.Id, out var last) && elapsed > 0)
                {
                    s.RecvBps = Math.Max(0, rx - last.rx) / elapsed;
                    s.SendBps = Math.Max(0, tx - last.tx) / elapsed;
                }
                if (!_netBase.ContainsKey(nic.Id)) _netBase[nic.Id] = (rx, tx);
                s.TotalRecv = rx - _netBase[nic.Id].rx;
                s.TotalSent = tx - _netBase[nic.Id].tx;
                _netLast[nic.Id] = (rx, tx);
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                {
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && s.IPv4 == "") s.IPv4 = a.Address.ToString();
                    else if (a.Address.AddressFamily == AddressFamily.InterNetworkV6 && s.IPv6 == "" && !a.Address.IsIPv6LinkLocal) s.IPv6 = a.Address.ToString();
                }
                if (s.IPv6 == "")
                    s.IPv6 = nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6)?.Address.ToString() ?? "";
                list.Add(s);
            }
            catch { }
        }
        return list.OrderBy(n => n.Kind == "Wi-Fi" || n.Kind == "Ethernet" ? 0 : 1).ThenBy(n => n.Name).ToList();
    }

    // ---------------- Power ----------------
    PowerSample ReadPower(List<GpuSample> gpus)
    {
        var p = new PowerSample();
        foreach (var (name, mw) in _energy?.Values() ?? [])
        {
            var n = name.ToLowerInvariant();
            if (n.EndsWith("_pkg")) p.CpuPackageW = (p.CpuPackageW ?? 0) + mw / 1000;
            else if (n.EndsWith("_core")) p.CpuCoresW = (p.CpuCoresW ?? 0) + mw / 1000;
        }
        // Discrete NVIDIA power via NVML, only while the GPU is already awake (never wake a sleeping laptop dGPU).
        foreach (var g in gpus.Where(g => g.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)))
        {
            g.PowerW = g.Util > 0.5 || g.DedicatedUsed > 64UL * 1024 * 1024 ? Nvml.PowerW(g.Name) : null;
            if (g.PowerW is { } w) { p.GpuW = (p.GpuW ?? 0) + w; p.GpuName = g.Name; }
        }
        try
        {
            if (_battery.Read() is { } b)
            {
                p.HasBattery = true;
                p.BatteryRateW = b.rateW;
                p.BatteryPercent = b.percent;
                p.OnAc = b.onAc;
            }
        }
        catch { }

        if (p.HasBattery && !p.OnAc && p.BatteryRateW is double r && r < -0.1)
        {
            p.TotalW = -r;
            p.Source = "Whole system (battery discharge rate)";
        }
        else
        {
            p.TotalW = (p.CpuPackageW ?? 0) + (p.GpuW ?? 0);
            p.Source = p.GpuW != null ? "CPU package + NVIDIA GPU" : "CPU package (includes integrated GPU)";
        }
        return p;
    }

    // ---------------- GPU ----------------
    [GeneratedRegex(@"^pid_(\d+)_luid_(0x[0-9a-f]+_0x[0-9a-f]+)_phys_(\d+)_eng_(\d+)_engtype_(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex EngineRegex();

    [GeneratedRegex(@"luid_(0x[0-9a-f]+_0x[0-9a-f]+)", RegexOptions.IgnoreCase)]
    private static partial Regex LuidRegex();

    readonly record struct EngineKey(int Pid, string Luid, int Engine, string Type);
    readonly Dictionary<string, EngineKey?> _engineCache = [];
    readonly Dictionary<string, (double? temp, DateTime at)> _tempCache = [];

    (List<GpuSample>, Dictionary<int, ProcGpu>) ReadGpus()
    {
        var adapters = HardwareInfo.Gpus;
        var engines = new Dictionary<(string luid, int eng), (string type, double sum)>();
        var perPid = new Dictionary<int, Dictionary<(string luid, int eng), double>>();
        if (_engineCache.Count > 20000) _engineCache.Clear();
        foreach (var (name, value) in _gpuEngine?.Values() ?? [])
        {
            if (!_engineCache.TryGetValue(name, out var key))
            {
                var m = EngineRegex().Match(name);
                key = m.Success ? new EngineKey(int.Parse(m.Groups[1].Value), m.Groups[2].Value.ToLowerInvariant(), int.Parse(m.Groups[4].Value), PrettyEngine(m.Groups[5].Value)) : null;
                _engineCache[name] = key;
            }
            if (key is not { } k) continue;
            var ek = (k.Luid, k.Engine);
            engines[ek] = (k.Type, (engines.TryGetValue(ek, out var e) ? e.sum : 0) + value);
            if (value <= 0) continue;
            if (!perPid.TryGetValue(k.Pid, out var pd)) perPid[k.Pid] = pd = [];
            pd[ek] = pd.GetValueOrDefault(ek) + value;
        }

        static Dictionary<string, double> MemMap(PdhQuery.Counter? c)
        {
            var d = new Dictionary<string, double>();
            foreach (var (name, v) in c?.Values() ?? [])
            {
                var m = LuidRegex().Match(name);
                if (m.Success) { var l = m.Groups[1].Value.ToLowerInvariant(); d[l] = d.GetValueOrDefault(l) + v; }
            }
            return d;
        }
        var ded = MemMap(_gpuDedicated);
        var shared = MemMap(_gpuShared);

        var list = new List<GpuSample>();
        for (var i = 0; i < adapters.Count; i++)
        {
            var a = adapters[i];
            var mine = engines.Where(e => e.Key.luid == a.Luid).ToList();
            var byType = mine.GroupBy(e => e.Value.type)
                .Select(g => new KeyValuePair<string, double>(g.Key, Math.Clamp(g.Max(x => x.Value.sum), 0, 100)))
                .ToList();
            var util = byType.Count == 0 ? 0 : byType.Max(t => t.Value);
            var s = new GpuSample
            {
                Luid = a.Luid,
                Index = i,
                Name = a.Name,
                Util = util,
                Engines = byType,
                DedicatedUsed = (ulong)ded.GetValueOrDefault(a.Luid),
                DedicatedTotal = a.DedicatedTotal,
                SharedUsed = (ulong)shared.GetValueOrDefault(a.Luid),
                SharedTotal = a.SharedTotal,
            };
            // Only poll the sensor while the GPU is already busy so we never wake a sleeping laptop dGPU.
            if (!_tempCache.TryGetValue(a.Luid, out var tc) || (DateTime.Now - tc.at).TotalSeconds >= 2)
            {
                tc = (util > 0.5 ? HardwareInfo.ReadGpuTemperature(a) : null, DateTime.Now);
                _tempCache[a.Luid] = tc;
            }
            s.TemperatureC = tc.temp;
            list.Add(s);
        }

        var indexOf = adapters.Select((a, i) => (a.Luid, i)).ToDictionary(x => x.Luid, x => x.i);
        var byPid = new Dictionary<int, ProcGpu>();
        foreach (var (pid, d) in perPid)
        {
            var pg = new ProcGpu();
            foreach (var grp in d.GroupBy(x => x.Key.luid))
            {
                if (!indexOf.TryGetValue(grp.Key, out var gi)) continue;
                var top = grp.MaxBy(x => x.Value);
                var type = engines.TryGetValue(top.Key, out var info) ? info.type : "";
                var util = Math.Clamp(top.Value, 0, 100);
                pg.PerAdapter[gi] = (util, type);
                if (util > pg.Util) { pg.Util = util; pg.Engine = $"GPU {gi} - {type}"; }
            }
            byPid[pid] = pg;
        }
        return (list, byPid);
    }

    static string PrettyEngine(string raw)
    {
        raw = raw.Trim();
        if (raw.Equals("3d", StringComparison.OrdinalIgnoreCase)) return "3D";
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '_') { sb.Append(' '); continue; }
            if (i > 0 && char.IsUpper(ch) && char.IsLower(raw[i - 1])) sb.Append(' ');
            sb.Append(sb.Length == 0 || sb[^1] == ' ' ? char.ToUpperInvariant(ch) : ch);
        }
        return sb.ToString().Replace("3d", "3D");
    }

    // ---------------- Processes ----------------
    sealed class ProcState
    {
        public required string Name;
        public string Display = "";
        public string? Path;
        public System.Windows.Media.ImageSource? Icon;
        public long LastCpu, LastIo;
        public int Generation;
    }

    void* _procBuf;
    int _procBufSize;
    int _generation;
    readonly Dictionary<(int pid, long created), ProcState> _procs = [];
    readonly Dictionary<string, string> _descriptions = new(StringComparer.OrdinalIgnoreCase);

    List<ProcSample> ReadProcesses(double elapsed, Dictionary<int, ProcGpu> gpuByPid)
    {
        var list = new List<ProcSample>(400);
        while (true)
        {
            if (_procBuf == null)
            {
                _procBufSize = 1 << 20;
                _procBuf = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)_procBufSize);
            }
            var status = Native.NtQuerySystemInformation(Native.SystemProcessInformation, _procBuf, _procBufSize, out var needed);
            if (status == Native.STATUS_INFO_LENGTH_MISMATCH)
            {
                System.Runtime.InteropServices.NativeMemory.Free(_procBuf);
                _procBuf = null;
                _procBufSize = Math.Max(needed, _procBufSize) + (1 << 18);
                _procBuf = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)_procBufSize);
                continue;
            }
            if (status != 0) return list;
            break;
        }

        var gen = ++_generation;
        var cpus = Environment.ProcessorCount;
        var p = (byte*)_procBuf;
        while (true)
        {
            var next = *(uint*)p;
            var pid = (int)*(nint*)(p + 80);
            if (pid != 0)
            {
                var created = *(long*)(p + 32);
                var cpuTime = *(long*)(p + 40) + *(long*)(p + 48);
                var io = *(long*)(p + 232) + *(long*)(p + 240);
                var key = (pid, created);
                var isNew = false;
                if (!_procs.TryGetValue(key, out var st))
                {
                    var len = *(ushort*)(p + 56);
                    var buf = *(char**)(p + 64);
                    var name = pid == 4 ? "System" : buf != null ? new string(buf, 0, len / 2) : $"Process {pid}";
                    st = new ProcState { Name = name, LastCpu = cpuTime, LastIo = io };
                    Resolve(st, pid);
                    _procs[key] = st;
                    isNew = true;
                }
                var dCpu = isNew ? 0 : Math.Max(0, cpuTime - st.LastCpu);
                var dIo = isNew ? 0 : Math.Max(0, io - st.LastIo);
                st.LastCpu = cpuTime;
                st.LastIo = io;
                st.Generation = gen;
                var gpu = gpuByPid.GetValueOrDefault(pid);
                list.Add(new ProcSample
                {
                    Pid = pid,
                    Name = st.Name,
                    Display = st.Display,
                    Path = st.Path,
                    Icon = st.Icon,
                    CpuSeconds = dCpu / 1e7,
                    Cpu = elapsed > 0 ? Math.Clamp(dCpu / (elapsed * 1e7 * cpus) * 100, 0, 100) : 0,
                    Memory = (ulong)*(long*)(p + 8),
                    DiskBytes = dIo,
                    DiskBps = elapsed > 0 ? dIo / elapsed : 0,
                    Gpu = gpu?.Util ?? 0,
                    GpuEngine = gpu?.Engine ?? "",
                    GpuPerAdapter = gpu?.PerAdapter,
                    Threads = (int)*(uint*)(p + 4),
                    Handles = (int)*(uint*)(p + 96),
                });
            }
            if (next == 0) break;
            p += next;
        }

        foreach (var k in _procs.Where(kv => kv.Value.Generation != gen).Select(kv => kv.Key).ToList())
            _procs.Remove(k);
        return list;
    }

    void Resolve(ProcState st, int pid)
    {
        st.Display = st.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? st.Name[..^4] : st.Name;
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return;
        try
        {
            var size = 1024;
            var buf = stackalloc char[size];
            if (!Native.QueryFullProcessImageNameW(h, 0, buf, ref size)) return;
            st.Path = new string(buf, 0, size);
        }
        finally { Native.CloseHandle(h); }

        if (!_descriptions.TryGetValue(st.Path, out var desc))
        {
            try { desc = FileVersionInfo.GetVersionInfo(st.Path).FileDescription?.Trim(); } catch { desc = null; }
            desc = string.IsNullOrWhiteSpace(desc) ? st.Display : desc;
            _descriptions[st.Path] = desc;
        }
        st.Display = desc;
        st.Icon = IconCache.Get(st.Path);
    }
}
