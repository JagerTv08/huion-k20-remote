using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace HuionVolume;

internal record K20Usb(string Path, ushort InputLength, ushort OutputLength, ushort FeatureLength)
{
    private const int NoError = 0;
    private const int BufferTooSmall = 26;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint GenericRead = 0x80000000;
    private const uint Overlapped = 0x40000000;
    private const int HidParserSuccess = 0x00110000;

    internal static K20Usb? Find()
    {
        HidD_GetHidGuid(out var hidClass);
        foreach (var path in GetPresentInterfaces(hidClass))
        {
            if (!path.Contains("vid_256c&pid_0069&mi_00", StringComparison.OrdinalIgnoreCase))
                continue;

            using var handle = CreateFile(path, 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out var data))
                continue;

            try
            {
                if (HidP_GetCaps(data, out var caps) == HidParserSuccess &&
                    caps.UsagePage == 0xFF00 && caps.Usage == 1 && caps.InputLength == 12)
                    return new K20Usb(path, caps.InputLength, caps.OutputLength, caps.FeatureLength);
            }
            finally
            {
                HidD_FreePreparsedData(data);
            }
        }

        return null;
    }

    internal string? ReadFirmware() => ReadDescriptor(201) is { } data
        ? Encoding.Unicode.GetString(data).TrimEnd('\0') : null;

    private static readonly byte[] BrightnessCodes = [0, 1, 2, 4, 8, 16];
    private static readonly byte[] SleepCodes = [0, 15, 30, 60, 90, 120];

    internal int? ReadBrightness() => ReadLevel(0xD9, BrightnessCodes);
    internal int? ReadSleepOption() => ReadLevel(0xDC, SleepCodes);

    // Huion's K20 Windows Radial setting toggles the device's system wheel collection.
    internal bool SetRadial(bool enabled) => ReadDescriptor(enabled ? 0xD3u : 0xD4u) is not null;

    internal Task<bool> SetBrightness(int requested, CancellationToken stop) =>
        SetLevel(requested, 0xD9, 0xD7, 0xD8, BrightnessCodes, stop);
    internal Task<bool> SetSleepOption(int requested, CancellationToken stop) =>
        SetLevel(requested, 0xDC, 0xDA, 0xDB, SleepCodes, stop);

    private int? ReadLevel(uint index, byte[] levels)
    {
        byte[]? data = ReadDescriptor(index);
        int level = data is null ? -1 : Array.IndexOf(levels, data[0]);
        return level >= 0 ? level : null;
    }

    private async Task<bool> SetLevel(int requested, uint read, uint up, uint down, byte[] levels, CancellationToken stop)
    {
        if (requested < 0 || requested >= levels.Length)
            throw new ArgumentOutOfRangeException(nameof(requested));
        if (ReadLevel(read, levels) is not int current)
            return false;

        int steps = Math.Abs(requested - current);
        uint index = requested > current ? up : down;
        for (int step = 0; step < steps; step++)
        {
            stop.ThrowIfCancellationRequested();
            // The change is verified by reading its setting, which uses a separate USB string.
            if (ReadDescriptor(index) is null)
                return false;
            await Task.Delay(TimeSpan.FromMilliseconds(70), stop).ConfigureAwait(false);
        }

        return ReadLevel(read, levels) == requested;
    }

    internal bool EnableDirectReports()
    {
        if (ReadFirmware()?.StartsWith("HUION_T21h_", StringComparison.OrdinalIgnoreCase) != true)
            return false;

        // Reading string index 200 switches supported Huion devices to raw reports.
        // This is a volatile input mode restored by reconnecting the USB device.
        return ReadDescriptor(200) is not null;
    }

    private byte[]? ReadDescriptor(uint index)
    {
        using var handle = CreateFile(Path, 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            return null;

        var buffer = new byte[128];
        return HidD_GetIndexedString(handle, index, buffer, (uint)buffer.Length)
            ? buffer
            : null;
    }

    internal FileStream OpenInput()
    {
        var handle = CreateFile(Path, GenericRead, ShareReadWrite, IntPtr.Zero, OpenExisting, Overlapped, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            handle.Dispose();
            throw error;
        }

        return new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: true);
    }

    internal static string[] GetPresentInterfaces(Guid hidClass, string? device = null)
    {
        // The size can change between calls if a device is unplugged.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_Interface_List_Size(out uint length, ref hidClass, device, 0) != NoError || length <= 1)
                return [];

            var buffer = Marshal.AllocHGlobal(checked((int)length * sizeof(char)));
            try
            {
                int result = CM_Get_Device_Interface_List(ref hidClass, device, buffer, length, 0);
                if (result == NoError)
                    return (Marshal.PtrToStringUni(buffer, (int)length) ?? "")
                        .Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (result != BufferTooSmall)
                    return [];
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return [];
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(0)] internal ushort Usage;
        [FieldOffset(2)] internal ushort UsagePage;
        [FieldOffset(4)] internal ushort InputLength;
        [FieldOffset(6)] internal ushort OutputLength;
        [FieldOffset(8)] internal ushort FeatureLength;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid guid);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(IntPtr data);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetIndexedString(SafeFileHandle device, uint index, [Out] byte[] value, uint length);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_Size(out uint size, ref Guid guid, string? device, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List(ref Guid guid, string? device, IntPtr buffer, uint size, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string file, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
}
