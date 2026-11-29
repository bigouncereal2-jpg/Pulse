using Microsoft.Win32;
using Pulse.Interop;

namespace Pulse.Services;

public sealed record GpuAdapter(string Luid, uint LuidLow, int LuidHigh, string Name, ulong DedicatedTotal, ulong SharedTotal);

/// <summary>Static hardware facts gathered once at startup.</summary>
public static unsafe class HardwareInfo
{
    public static string CpuName { get; private set; } = "Processor";
    public static int Cores { get; private set; }
    public static int Sockets { get; private set; }
    public static int LogicalProcessors { get; } = Environment.ProcessorCount;
    public static long L1Kb { get; private set; }
    public static long L2Kb { get; private set; }
    public static long L3Kb { get; private set; }
    public static bool Virtualization { get; private set; }
    public static List<GpuAdapter> Gpus { get; private set; } = [];

    public static void Load()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            CpuName = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? CpuName;
        }
        catch { }
        try { Virtualization = Native.IsProcessorFeaturePresent(21); } catch { }
        LoadTopology();
        LoadGpus();
    }

    static void LoadTopology()
    {
        try
        {
            var len = 0;
            Native.GetLogicalProcessorInformation(null, ref len);
            if (len <= 0) return;
            var buf = new byte[len];
            fixed (byte* p = buf)
            {
                if (!Native.GetLogicalProcessorInformation(p, ref len)) return;
                const int entry = 32; // sizeof(SYSTEM_LOGICAL_PROCESSOR_INFORMATION) on x64
                for (var off = 0; off + entry <= len; off += entry)
                {
                    switch (*(int*)(p + off + 8))
                    {
                        case 0: Cores++; break;
                        case 3: Sockets++; break;
                        case 2:
                            var level = *(p + off + 16);
                            long kb = *(uint*)(p + off + 20) / 1024;
                            if (level == 1) L1Kb += kb; else if (level == 2) L2Kb += kb; else if (level == 3) L3Kb += kb;
                            break;
                    }
                }
            }
        }
        catch { }
    }

    static void LoadGpus()
    {
        var list = new List<GpuAdapter>();
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (Native.CreateDXGIFactory1(ref iid, out var factory) < 0) return;
            var fvt = *(IntPtr**)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)fvt[12];
            for (uint i = 0; ; i++)
            {
                IntPtr adapter;
                if (enumAdapters1(factory, i, &adapter) < 0) break;
                var avt = *(IntPtr**)adapter;
                var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, Native.DXGI_ADAPTER_DESC1*, int>)avt[10];
                Native.DXGI_ADAPTER_DESC1 d;
                if (getDesc1(adapter, &d) >= 0 && (d.Flags & 2) == 0 && d.VendorId != 0x1414)
                {
                    var name = new string(d.Description).TrimEnd('\0').Trim();
                    var luid = LuidKey(d.LuidHigh, d.LuidLow);
                    if (list.All(g => g.Luid != luid))
                        list.Add(new GpuAdapter(luid, d.LuidLow, d.LuidHigh, name, d.DedicatedVideoMemory, d.SharedSystemMemory));
                }
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)avt[2])(adapter);
            }
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)fvt[2])(factory);
        }
        catch { }
        Gpus = list;
    }

    public static string LuidKey(int high, uint low) => $"0x{high:x8}_0x{low:x8}";

    /// <summary>Reads GPU temperature through D3DKMT. Returns null if the driver doesn't report it.</summary>
    public static double? ReadGpuTemperature(GpuAdapter gpu)
    {
        try
        {
            var open = new Native.D3DKMT_OPENADAPTERFROMLUID { LuidLow = gpu.LuidLow, LuidHigh = gpu.LuidHigh };
            if (Native.D3DKMTOpenAdapterFromLuid(ref open) != 0) return null;
            try
            {
                var perf = new Native.D3DKMT_ADAPTER_PERFDATA();
                var q = new Native.D3DKMT_QUERYADAPTERINFO
                {
                    hAdapter = open.hAdapter,
                    Type = Native.KMTQAITYPE_ADAPTERPERFDATA,
                    pData = &perf,
                    Size = (uint)sizeof(Native.D3DKMT_ADAPTER_PERFDATA),
                };
                if (Native.D3DKMTQueryAdapterInfo(ref q) != 0 || perf.Temperature == 0) return null;
                var c = perf.Temperature / 10.0;
                return c is > 0 and < 150 ? c : null;
            }
            finally { Native.D3DKMTCloseAdapter(ref open.hAdapter); }
        }
        catch { return null; }
    }
}
