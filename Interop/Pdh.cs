using System.Runtime.InteropServices;

namespace Pulse.Interop;

/// <summary>Thin wrapper over the Performance Data Helper API (the same counters Task Manager reads).</summary>
internal sealed class PdhQuery : IDisposable
{
    const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000;
    const uint PDH_MORE_DATA = 0x800007D2;

    [StructLayout(LayoutKind.Explicit)]
    struct FmtValue { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double Double; }

    [StructLayout(LayoutKind.Explicit)]
    struct FmtItem { [FieldOffset(0)] public IntPtr Name; [FieldOffset(8)] public uint CStatus; [FieldOffset(16)] public double Double; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);

    IntPtr _query;

    public PdhQuery() => PdhOpenQueryW(null, IntPtr.Zero, out _query);

    public Counter? Add(string path) =>
        _query != IntPtr.Zero && PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out var c) == 0 ? new Counter(c) : null;

    public void Collect() { if (_query != IntPtr.Zero) PdhCollectQueryData(_query); }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    internal sealed class Counter(IntPtr handle)
    {
        IntPtr _buffer;
        uint _capacity;

        public double? Value()
        {
            if (PdhGetFormattedCounterValue(handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var v) != 0) return null;
            return v.CStatus is 0 or 1 ? v.Double : null;
        }

        public List<KeyValuePair<string, double>> Values()
        {
            var result = new List<KeyValuePair<string, double>>();
            for (var attempt = 0; attempt < 3; attempt++)
            {
                uint size = _capacity;
                var status = PdhGetFormattedCounterArrayW(handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out var count, _buffer);
                if (status == PDH_MORE_DATA)
                {
                    if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                    _capacity = size + 4096;
                    _buffer = Marshal.AllocHGlobal((int)_capacity);
                    continue;
                }
                if (status != 0) return result;
                var itemSize = Marshal.SizeOf<FmtItem>();
                for (var i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<FmtItem>(_buffer + i * itemSize);
                    if (item.CStatus is 0 or 1)
                        result.Add(new(Marshal.PtrToStringUni(item.Name) ?? "", item.Double));
                }
                return result;
            }
            return result;
        }
    }
}
