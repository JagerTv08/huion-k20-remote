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
    private readonly Characteristic command;
    private readonly NotificationCallback onNotification;
    private readonly Channel<K20Report> reports = Channel.CreateUnbounded<K20Report>(
        new UnboundedChannelOptions { SingleReader = true });
    private IntPtr reportSubscription;
    private IntPtr commandSubscription;
    private CommandReply? reply;

    private sealed class CommandReply(byte index)
    {
        internal readonly byte Index = index;
        internal readonly TaskCompletionSource First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal byte[]? Last;
    }

    private K20BluetoothGatt(string path, SafeFileHandle handle, Characteristic command)
    {
        Path = path;
        this.handle = handle;
        this.command = command;
        onNotification = OnNotification;
    }

    private string Path { get; }
    internal string? Firmware { get; private set; }
    internal ChannelReader<K20Report> Reports => reports.Reader;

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

    private static (Characteristic Reports, Characteristic Commands)? FindCharacteristics(SafeFileHandle handle)
    {
        GetServices(handle, 0, null, out ushort count, 0);
        if (count != 1)
            return null;
        var services = new Service[count];
        if (GetServices(handle, count, services, out count, 0) != 0 || count != 1 ||
            !services[0].Uuid.Matches(0xffe0, ServiceClass))
            return null;

        var service = services[0];
        GetCharacteristics(handle, service, 0, null, out count, 0);
        if (count is < 2 or > 16)
            return null;
        var characteristics = new Characteristic[count];
        if (GetCharacteristics(handle, service, count, characteristics, out count, 0) != 0)
            return null;

        Characteristic? reports = null, commands = null;
        for (int index = 0; index < count; index++)
        {
            var item = characteristics[index];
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
        else if (Volatile.Read(ref reply) is { } current && packet[0] == size && packet[1] == current.Index)
        {
            Volatile.Write(ref current.Last, packet);
            current.First.TrySetResult();
        }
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

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTSetCharacteristicValue")]
    private static extern int SetCharacteristic(SafeFileHandle device, in Characteristic characteristic,
        byte[] value, IntPtr reliableWrite, uint flags);

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTRegisterEvent")]
    private static extern int RegisterEvent(SafeFileHandle handle, int eventType, in Registration registration,
        NotificationCallback callback, IntPtr context, out IntPtr token, uint flags);

    [DllImport("BluetoothApis.dll", EntryPoint = "BluetoothGATTUnregisterEvent")]
    private static extern int UnregisterEvent(IntPtr token, uint flags);
}
