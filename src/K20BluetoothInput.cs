using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace HuionVolume;

internal sealed class K20BluetoothInput : IDisposable
{
    private const int InputMessage = 0x00FF;
    private const int DeviceChangeMessage = 0x00FE;
    private const uint Mouse = 0;
    private const uint ReadHeader = 0x10000005;
    private const uint ReadInput = 0x10000003;
    private const uint ReadDeviceName = 0x20000007;
    private const uint InputSinkAndDeviceNotifications = 0x2100;
    private const uint Remove = 1;
    private const ushort MouseWheel = 0x0400;
    private const int WheelUnit = 120;
    private const string DevicePrefix = @"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&02256c_PID&8251_";
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<InputHeader>();
    private static readonly uint MouseInputSize = (uint)Marshal.SizeOf<MouseInput>();
    private static readonly uint DeviceSize = (uint)Marshal.SizeOf<RawDevice>();
    private static readonly uint DeviceEntrySize = (uint)Marshal.SizeOf<DeviceEntry>();

    private readonly HwndSource source;
    private readonly Action<int> wheel;
    private readonly Action<bool> connected;
    private Dictionary<IntPtr, int> remainders = [];
    private bool disposed;

    private K20BluetoothInput(HwndSource source, Action<int> wheel, Action<bool> connected)
    {
        this.source = source;
        this.wheel = wheel;
        this.connected = connected;
        source.AddHook(WindowMessage);
        RefreshDevices();
    }

    internal static K20BluetoothInput? Attach(HwndSource source, Action<int> wheel, Action<bool> connected)
    {
        RawDevice[] registration = [new(InputSinkAndDeviceNotifications, source.Handle)];
        return RegisterRawInputDevices(registration, 1, DeviceSize)
            ? new K20BluetoothInput(source, wheel, connected)
            : null;
    }

    internal static bool IsK20(string? path) =>
        path?.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase) == true;

    internal static int WheelDetents(short delta, ref int remainder)
    {
        int total = remainder + delta;
        remainder = total % WheelUnit;
        // The K20 reports Bluetooth wheel directions opposite to its USB reports.
        return -(total / WheelUnit);
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == DeviceChangeMessage)
            RefreshDevices();
        else if (message == InputMessage && remainders.Count > 0)
            ReadWheel(lParam);
        return IntPtr.Zero;
    }

    private void ReadWheel(IntPtr input)
    {
        uint size = HeaderSize;
        if (GetHeader(input, ReadHeader, out var header, ref size, HeaderSize) != HeaderSize ||
            header.Type != Mouse || !remainders.TryGetValue(header.Device, out int remainder))
            return;

        size = MouseInputSize;
        if (GetMouse(input, ReadInput, out var report, ref size, HeaderSize) != MouseInputSize ||
            (report.ButtonFlags & MouseWheel) == 0)
            return;

        int detents = WheelDetents(report.WheelDelta, ref remainder);
        remainders[header.Device] = remainder;
        for (int count = Math.Abs(detents); count > 0; count--)
            wheel(Math.Sign(detents));
    }

    private void RefreshDevices()
    {
        uint count = 0;
        if (GetRawInputDeviceList(null, ref count, DeviceEntrySize) == uint.MaxValue)
            return;
        var entries = new DeviceEntry[count];
        if (count != 0 && GetRawInputDeviceList(entries, ref count, DeviceEntrySize) == uint.MaxValue)
            return;

        bool wasConnected = remainders.Count > 0;
        Dictionary<IntPtr, int> present = [];
        for (int index = 0; index < count; index++)
        {
            var entry = entries[index];
            if (entry.Type == Mouse && (remainders.ContainsKey(entry.Handle) || IsK20(DeviceName(entry.Handle))))
                present[entry.Handle] = remainders.GetValueOrDefault(entry.Handle);
        }
        remainders = present;
        bool isConnected = remainders.Count > 0;
        if (isConnected != wasConnected)
            connected(isConnected);
    }

    private static string? DeviceName(IntPtr device)
    {
        uint size = 0;
        if (GetRawInputDeviceInfo(device, ReadDeviceName, null, ref size) == uint.MaxValue || size == 0)
            return null;
        var name = new StringBuilder((int)size);
        return GetRawInputDeviceInfo(device, ReadDeviceName, name, ref size) == uint.MaxValue
            ? null : name.ToString();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        source.RemoveHook(WindowMessage);
        RawDevice[] registration = [new(Remove, IntPtr.Zero)];
        RegisterRawInputDevices(registration, 1, DeviceSize);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice(uint flags, IntPtr target)
    {
        public ushort UsagePage = 1;
        public ushort Usage = 2;
        public uint Flags = flags;
        public IntPtr Target = target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceEntry
    {
        public IntPtr Handle;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputHeader
    {
        public uint Type, Size;
        public IntPtr Device, Param;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public InputHeader Header;
        public ushort Flags, Padding;
        public ushort ButtonFlags;
        public short WheelDelta;
        public uint Buttons;
        public int X, Y;
        public uint Extra;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputDeviceList([Out] DeviceEntry[]? devices, ref uint count, uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder? name, ref uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputData")]
    private static extern uint GetHeader(IntPtr input, uint command, out InputHeader header, ref uint size, uint headerSize);

    [DllImport("user32.dll", EntryPoint = "GetRawInputData")]
    private static extern uint GetMouse(IntPtr input, uint command, out MouseInput data, ref uint size, uint headerSize);
}
