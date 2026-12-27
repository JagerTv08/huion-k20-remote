using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace HuionVolume;

internal sealed class K20BluetoothGatt : IDisposable
{
    private static readonly Guid ServiceClass = new("0000ffe0-0000-1000-8000-00805f9b34fb");
    private static readonly Guid BatteryService = new("0000180f-0000-1000-8000-00805f9b34fb");
    private static readonly Guid BatteryLevel = new("00002a19-0000-1000-8000-00805f9b34fb");
    private static readonly DevicePropertyKey InstanceId = new(new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), 256);
    private static readonly DevicePropertyKey LastConnectedTime = new(new Guid("2bd67d8b-8beb-48d5-87e0-6cda3428040a"), 11);
    private const uint StringProperty = 0x12;
    private const uint FileTimeProperty = 0x10;
    private const string DevicePrefix = @"\\?\BTHLEDevice#{0000ffe0-0000-1000-8000-00805f9b34fb}_Dev_VID&02256c_PID&8251_";
    private const ushort ReportsCharacteristic = 0xffe1;
    private const ushort CommandsCharacteristic = 0xffe2;
    private const byte DirectReports = 0xc8;
    private const byte FirmwareIndex = 0xc9;
    private const byte BrightnessUp = 0xd7;
    private const byte BrightnessDown = 0xd8;
    private const byte BrightnessIndex = 0xd9;
    private const uint WriteWithoutResponse = 0x20;
    private static readonly byte[] BrightnessCodes = [0, 1, 2, 4, 8, 16];
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromMilliseconds(600);

    private readonly SafeFileHandle handle;
    private readonly uint? bluetoothNode;
    private readonly Characteristic command;
    private readonly NotificationCallback onNotification;
    private readonly Channel<K20Report> reports = Channel.CreateUnbounded<K20Report>(
        new UnboundedChannelOptions { SingleReader = true });
    private IntPtr reportSubscription;
    private IntPtr commandSubscription;
    private CommandReply? reply;
    private int batteryPercent = -1;

    private sealed class CommandReply(byte index)
    {
        internal readonly byte Index = index;
        internal readonly TaskCompletionSource First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal byte[]? Last;
    }

    private K20BluetoothGatt(string path, SafeFileHandle handle, Characteristic command)
    {
        Path = path;
        bluetoothNode = FindBluetoothNode(path);
        this.handle = handle;
        this.command = command;
        onNotification = OnNotification;
    }

    private string Path { get; }
    internal string? Firmware { get; private set; }
    internal ChannelReader<K20Report> Reports => reports.Reader;
    internal int? BatteryPercent => Volatile.Read(ref batteryPercent) is >= 0 and <= 100 and var percent ? percent : null;

    internal static async Task<K20BluetoothGatt?> Connect(CancellationToken stop)
    {
        foreach (var path in K20Usb.GetPresentInterfaces(ServiceClass))
        {
            if (!path.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase) || Open(path) is not { } link)
                continue;

            bool connected = false;
            try
            {
                var firmware = await link.Request(FirmwareIndex, stop).ConfigureAwait(false);
                link.Firmware = firmware is { Length: > 2 } ? Encoding.ASCII.GetString(firmware.AsSpan(2)).TrimEnd('\0') : null;
                if (link.Firmware?.StartsWith("HUION_T21h_", StringComparison.Ordinal) != true)
                    continue;

                var direct = await link.Request(DirectReports, stop).ConfigureAwait(false);
                if (direct is not { Length: >= 3 } || direct[2] != 1)
                    continue;
                connected = true;
                return link;
            }
            finally
            {
                if (!connected)
                    link.Dispose();
            }
        }
        return null;
    }

    private static K20BluetoothGatt? Open(string path)
    {
        var handle = CreateFile(path, 0xc0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid || FindCharacteristics(handle) is not { } pair)
        {
            handle.Dispose();
            return null;
        }

        var link = new K20BluetoothGatt(path, handle, pair.Commands);
        if (link.Subscribe(pair.Reports, ReportsCharacteristic, out link.reportSubscription)
            && link.Subscribe(pair.Commands, CommandsCharacteristic, out link.commandSubscription))
            return link;

        link.Dispose();
        return null;
    }

    private static Characteristic[] ReadService(SafeFileHandle handle, ushort shortId, Guid serviceId)
    {
        GetServices(handle, 0, null, out ushort count, 0);
        if (count != 1)
            return [];
        var services = new Service[count];
        if (GetServices(handle, count, services, out count, 0) != 0 || count != 1 ||
            !services[0].Uuid.Matches(shortId, serviceId))
            return [];

        var service = services[0];
        GetCharacteristics(handle, service, 0, null, out count, 0);
        if (count is < 1 or > 16)
            return [];
        var characteristics = new Characteristic[count];
        return GetCharacteristics(handle, service, count, characteristics, out count, 0) == 0 &&
            count <= characteristics.Length ? characteristics[..count] : [];
    }

    private static (Characteristic Reports, Characteristic Commands)? FindCharacteristics(SafeFileHandle handle)
    {
        Characteristic? reports = null, commands = null;
        foreach (var item in ReadService(handle, 0xffe0, ServiceClass))
        {
            if (item.Uuid.Matches(ReportsCharacteristic, new Guid("0000ffe1-0000-1000-8000-00805f9b34fb")) && item.Notifiable != 0)
                reports = item;
            if (item.Uuid.Matches(CommandsCharacteristic, new Guid("0000ffe2-0000-1000-8000-00805f9b34fb")) && item.WriteWithoutResponse != 0 &&
                (item.Notifiable != 0 || item.Indicatable != 0))
                commands = item;
        }
        return reports is { } input && commands is { } output ? (input, output) : null;
    }

    private bool Subscribe(Characteristic value, ushort channel, out IntPtr subscription)
    {
        var registration = new Registration { Number = 1, Characteristic = value };
        return RegisterEvent(handle, 0, registration, onNotification, new IntPtr(channel), out subscription, 0) == 0;
    }

    private void OnNotification(int eventType, IntPtr parameters, IntPtr channel)
    {
        if (eventType != 0 || parameters == IntPtr.Zero)
            return;

        IntPtr value = Marshal.ReadIntPtr(parameters, 2 * IntPtr.Size);
        if (value == IntPtr.Zero)
            return;

        int size = Marshal.ReadInt32(value);
        if (size is < 2 or > 64)
            return;

        var packet = new byte[size];
        Marshal.Copy(value + 4, packet, 0, size);
        if (channel.ToInt64() == ReportsCharacteristic)
        {
            if (K20Report.DecodeBluetooth(packet) is { } report)
                reports.Writer.TryWrite(report);
        }
        else if (DecodeBatteryStatus(packet) is int percent)
            Volatile.Write(ref batteryPercent, percent);
        else if (Volatile.Read(ref reply) is { } current && packet[0] == size && packet[1] == current.Index)
        {
            Volatile.Write(ref current.Last, packet);
            current.First.TrySetResult();
        }
    }

    internal static int? DecodeBatteryStatus(ReadOnlySpan<byte> packet) =>
        packet is [6, 0xd1, 0x63, <= 100 and var percent, _, _] ? percent : null;

    internal void ReadInitialBattery()
    {
        if (BatteryPercent is null && bluetoothNode is uint node && ReadBatteryLevel(node) is int percent)
            Interlocked.CompareExchange(ref batteryPercent, percent, -1);
    }

    private static int? ReadBatteryLevel(uint node)
    {
        // Read once from the standard service on the same K20. Later readings arrive as status notifications.
        foreach (var path in K20Usb.GetPresentInterfaces(BatteryService))
        {
            if (FindBluetoothNode(path) != node)
                continue;

            using var batteryHandle = CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (batteryHandle.IsInvalid)
                continue;

            foreach (var characteristic in ReadService(batteryHandle, 0x180f, BatteryService))
            {
                if (!characteristic.Uuid.Matches(0x2a19, BatteryLevel) || characteristic.Readable == 0)
                    continue;

                var value = new byte[8];
                if (GetCharacteristicValue(batteryHandle, characteristic, (uint)value.Length, value, out _, 0) == 0 &&
                    BitConverter.ToUInt32(value) == 1 && value[4] <= 100)
                    return value[4];
            }
        }
        return null;
    }

    // One request at a time; the device acknowledges commands on the same characteristic.
    private async Task<byte[]?> Request(byte index, CancellationToken stop, bool settle = false)
    {
        stop.ThrowIfCancellationRequested();
        var pending = new CommandReply(index);
        Volatile.Write(ref reply, pending);
        try
        {
            byte[] value = [8, 0, 0, 0, 0xcd, index, 0, 0, 0, 0, 0, 0];
            if (SetCharacteristic(handle, command, value, IntPtr.Zero, WriteWithoutResponse) != 0)
                return null;

            await pending.First.Task.WaitAsync(ResponseTimeout, stop).ConfigureAwait(false);
            if (settle)
                await Task.Delay(TimeSpan.FromMilliseconds(120), stop).ConfigureAwait(false);
            return Volatile.Read(ref pending.Last);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            Volatile.Write(ref reply, null);
        }
    }

    private static uint? FindBluetoothNode(string servicePath)
    {
        byte[] instance = new byte[512];
        uint size = (uint)instance.Length;
        if (GetInterfaceProperty(servicePath, InstanceId, out uint type, instance, ref size, 0) != 0 ||
            type != StringProperty || size < 2 || size > instance.Length || size % 2 != 0)
            return null;

        string id = Encoding.Unicode.GetString(instance, 0, (int)size).TrimEnd('\0');
        return LocateNode(out uint service, id, 0) == 0 && GetParent(out uint parent, service, 0) == 0
            ? parent : null;
    }

    internal long? LastConnectionTime()
    {
        uint size = sizeof(long);
        return bluetoothNode is uint node &&
            GetNodeProperty(node, LastConnectedTime, out uint type, out long value, ref size, 0) == 0 &&
            type == FileTimeProperty && size == sizeof(long) && value > 0
            ? value : null;
    }

    internal bool IsPresent() => Array.Exists(K20Usb.GetPresentInterfaces(ServiceClass),
        item => string.Equals(item, Path, StringComparison.OrdinalIgnoreCase));

    internal async Task<int?> ReadBrightness(CancellationToken stop)
    {
        if (await Request(BrightnessIndex, stop, settle: true).ConfigureAwait(false) is not { Length: >= 3 } value)
            return null;
        int level = Array.IndexOf(BrightnessCodes, value[2]);
        return level >= 0 ? level : null;
    }

    internal async Task<int?> SetBrightness(int requested, int? initial, CancellationToken stop)
    {
        if (requested is < 0 or > 5)
            return null;
        int? from = initial ?? await ReadBrightness(stop).ConfigureAwait(false);
        if (from is not int current || current == requested)
            return from;

        byte index = requested > current ? BrightnessUp : BrightnessDown;
        for (int steps = Math.Abs(requested - current); steps > 0; steps--)
        {
            if (await Request(index, stop).ConfigureAwait(false) is not { Length: >= 3 } response || response[2] != 1)
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(70), stop).ConfigureAwait(false);
        }
        return await ReadBrightness(stop).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (reportSubscription != IntPtr.Zero)
            UnregisterEvent(reportSubscription, 0);
        if (commandSubscription != IntPtr.Zero)
            UnregisterEvent(commandSubscription, 0);
        reportSubscription = IntPtr.Zero;
        commandSubscription = IntPtr.Zero;
        reports.Writer.TryComplete();
        handle.Dispose();
    }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct Uuid
    {
        [FieldOffset(0)] internal byte IsShort;
        [FieldOffset(4)] internal ushort Short;
        [FieldOffset(4)] internal Guid Long;

        internal bool Matches(ushort shortId, Guid longId) => IsShort != 0 ? Short == shortId : Long == longId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Service
    {
        [FieldOffset(0)] internal Uuid Uuid;
        [FieldOffset(20)] internal ushort Handle;
    }

    [StructLayout(LayoutKind.Explicit, Size = 36)]
    private struct Characteristic
    {
        [FieldOffset(0)] internal ushort ServiceHandle;
        [FieldOffset(4)] internal Uuid Uuid;
        [FieldOffset(24)] internal ushort AttributeHandle;
        [FieldOffset(26)] internal ushort ValueHandle;
        [FieldOffset(28)] internal byte Broadcastable;
        [FieldOffset(29)] internal byte Readable;
        [FieldOffset(30)] internal byte Writable;
        [FieldOffset(31)] internal byte WriteWithoutResponse;
        [FieldOffset(32)] internal byte SignedWritable;
        [FieldOffset(33)] internal byte Notifiable;
        [FieldOffset(34)] internal byte Indicatable;
        [FieldOffset(35)] internal byte HasExtendedProperties;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Registration
    {
        [FieldOffset(0)] internal ushort Number;
        [FieldOffset(4)] internal Characteristic Characteristic;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DevicePropertyKey(Guid Format, uint Id);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_PropertyW", CharSet = CharSet.Unicode)]
    private static extern int GetInterfaceProperty(string path, in DevicePropertyKey property, out uint type,
        [Out] byte[] value, ref uint size, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)]
    private static extern int LocateNode(out uint node, string instanceId, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Parent")]
    private static extern int GetParent(out uint parent, uint node, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static extern int GetNodeProperty(uint node, in DevicePropertyKey property, out uint type,
        out long value, ref uint size, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void NotificationCallback(int eventType, IntPtr parameters, IntPtr channel);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint mode, uint flags, IntPtr template);

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTGetServices")]
    private static extern int GetServices(SafeFileHandle device, ushort count, [Out] Service[]? services,
        out ushort actual, uint flags);

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTGetCharacteristics")]
    private static extern int GetCharacteristics(SafeFileHandle device, in Service service, ushort count,
        [Out] Characteristic[]? chars, out ushort actual, uint flags);

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTGetCharacteristicValue")]
    private static extern int GetCharacteristicValue(SafeFileHandle handle, in Characteristic characteristic,
        uint size, [Out] byte[] value, out ushort required, uint flags);

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTSetCharacteristicValue")]
    private static extern int SetCharacteristic(SafeFileHandle device, in Characteristic characteristic,
        byte[] value, IntPtr reliableWrite, uint flags);

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTRegisterEvent")]
    private static extern int RegisterEvent(SafeFileHandle handle, int eventType, in Registration registration,
        NotificationCallback callback, IntPtr context, out IntPtr token, uint flags);

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTUnregisterEvent")]
    private static extern int UnregisterEvent(IntPtr token, uint flags);
}
