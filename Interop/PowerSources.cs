using System.Runtime.InteropServices;

namespace Pulse.Interop;

/// <summary>Reads the battery charge/discharge rate through the Windows battery IOCTLs.</summary>
internal sealed unsafe class BatteryReader : IDisposable
{
    const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    const uint IOCTL_BATTERY_QUERY_TAG = 0x294040, IOCTL_BATTERY_QUERY_INFORMATION = 0x294044, IOCTL_BATTERY_QUERY_STATUS = 0x29404C;
    static Guid BatteryClass = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct BATTERY_WAIT_STATUS { public uint BatteryTag, Timeout, PowerState, LowCapacity, HighCapacity; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BATTERY_STATUS { public uint PowerState, Capacity, Voltage; public int Rate; }

    [StructLayout(LayoutKind.Sequential)]
    struct BATTERY_QUERY_INFORMATION { public uint BatteryTag; public int InformationLevel; public int AtRate; }

    [StructLayout(LayoutKind.Sequential)]
    struct BATTERY_INFORMATION
    {
        public uint Capabilities;
        public byte Technology, R1, R2, R3;
        public uint Chemistry;
        public uint DesignedCapacity, FullChargedCapacity, DefaultAlert1, DefaultAlert2, CriticalBias, CycleCount;
    }

    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevsW(ref Guid cls, IntPtr enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid cls, uint index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, void* detail, int size, out int required, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(IntPtr h, uint code, void* inBuf, int inSize, void* outBuf, int outSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    IntPtr _handle = new(-1);
    uint _tag;
    uint _fullCapacity;
    DateTime _retryAt;

    public bool Present { get; private set; }

    bool Open()
    {
        if (_handle != new IntPtr(-1)) return true;
        if (DateTime.Now < _retryAt) return false;
        _retryAt = DateTime.Now.AddSeconds(30);
        var set = SetupDiGetClassDevsW(ref BatteryClass, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1)) return false;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref BatteryClass, 0, ref data)) return false;
            SetupDiGetDeviceInterfaceDetailW(set, ref data, null, 0, out var size, IntPtr.Zero);
            if (size <= 0) return false;
            var buf = stackalloc byte[size];
            *(int*)buf = IntPtr.Size == 8 ? 8 : 6;
            if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, buf, size, out _, IntPtr.Zero)) return false;
            var path = new string((char*)(buf + 4));
            var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == new IntPtr(-1)) return false;
            uint wait = 0, tag = 0;
            if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_TAG, &wait, 4, &tag, 4, out _, IntPtr.Zero) || tag == 0) { CloseHandle(h); return false; }
            var q = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = 0 };
            var info = new BATTERY_INFORMATION();
            if (DeviceIoControl(h, IOCTL_BATTERY_QUERY_INFORMATION, &q, sizeof(BATTERY_QUERY_INFORMATION), &info, sizeof(BATTERY_INFORMATION), out _, IntPtr.Zero))
                _fullCapacity = info.FullChargedCapacity;
            _handle = h;
            _tag = tag;
            Present = true;
            return true;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    /// <summary>Returns (rate in watts: + charging / − discharging, percent, on AC) or null when there is no battery.</summary>
    public (double? rateW, double? percent, bool onAc)? Read()
    {
        if (!Open()) return null;
        var ws = new BATTERY_WAIT_STATUS { BatteryTag = _tag };
        var st = new BATTERY_STATUS();
        if (!DeviceIoControl(_handle, IOCTL_BATTERY_QUERY_STATUS, &ws, sizeof(BATTERY_WAIT_STATUS), &st, sizeof(BATTERY_STATUS), out _, IntPtr.Zero))
        {
            Dispose();
            return null;
        }
        double? rate = st.Rate == unchecked((int)0x80000000) ? null : st.Rate / 1000.0;
        double? pct = _fullCapacity > 0 && st.Capacity != 0xFFFFFFFF ? Math.Min(100, st.Capacity * 100.0 / _fullCapacity) : null;
        return (rate, pct, (st.PowerState & 1) != 0);
    }

    public void Dispose()
    {
        if (_handle != new IntPtr(-1)) CloseHandle(_handle);
        _handle = new IntPtr(-1);
    }
}

/// <summary>NVIDIA board power through NVML (ships with the NVIDIA driver).</summary>
internal static class Nvml
{
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);

    static bool _tried, _ok;
    static readonly List<(string name, IntPtr handle)> Devices = [];

    static bool Init()
    {
        if (_tried) return _ok;
        _tried = true;
        try
        {
            if (nvmlInit_v2() != 0 || nvmlDeviceGetCount_v2(out var n) != 0) return false;
            for (uint i = 0; i < n; i++)
            {
                if (nvmlDeviceGetHandleByIndex_v2(i, out var d) != 0) continue;
                var buf = new byte[96];
                nvmlDeviceGetName(d, buf, (uint)buf.Length);
                Devices.Add((System.Text.Encoding.ASCII.GetString(buf).TrimEnd('\0').Trim(), d));
            }
            _ok = Devices.Count > 0;
        }
        catch { _ok = false; }
        return _ok;
    }

    /// <summary>Board power in watts for the NVIDIA adapter with this name.</summary>
    public static double? PowerW(string adapterName)
    {
        if (!Init()) return null;
        var dev = Devices.FirstOrDefault(d => d.name.Equals(adapterName, StringComparison.OrdinalIgnoreCase));
        if (dev.handle == IntPtr.Zero && Devices.Count == 1) dev = Devices[0];
        if (dev.handle == IntPtr.Zero) return null;
        try { return nvmlDeviceGetPowerUsage(dev.handle, out var mw) == 0 ? mw / 1000.0 : null; }
        catch { return null; }
    }
}
