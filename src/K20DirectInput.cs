using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HuionVolume;

internal enum K20Connection { None, Usb, Bluetooth, BluetoothMouse }

internal sealed record K20HardwareState(int? Brightness, int? SleepOption, string? Firmware = null, bool? RadialMode = null,
    int? BatteryPercent = null);

internal static class K20DirectInput
{
    internal static async Task Run(Action<K20Report> receive, Action<string> status, Action<K20Connection, bool> connected,
        Func<K20HardwareState> requested, Action<K20HardwareState> hardware, Func<int> stockWheelVersion,
        CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (HuionRuns())
                    status("Завершите HuionTablet через меню значка в трее, чтобы подключить K20 напрямую.");
                else if (K20Usb.Find() is { } usb)
                    await Read(usb, receive, status, value => connected(K20Connection.Usb, value),
                        requested, hardware, stop).ConfigureAwait(false);
                else if (await K20BluetoothGatt.Connect(stop).ConfigureAwait(false) is { } bluetooth)
                {
                    using (bluetooth)
                    {
                        if (await ReadBluetooth(bluetooth, receive, status, value => connected(K20Connection.Bluetooth, value),
                            requested, hardware, stockWheelVersion, stop).ConfigureAwait(false))
                            continue;
                    }
                }
                else
                    status("Подключите Keydial Mini K20 по USB или Bluetooth.");

                await Task.Delay(TimeSpan.FromSeconds(2), stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    private static async Task Read(K20Usb device, Action<K20Report> receive, Action<string> status, Action<bool> connected,
        Func<K20HardwareState> requested, Action<K20HardwareState> hardware, CancellationToken stop)
    {
        try
        {
            using var input = device.OpenInput();
            if (!device.EnableDirectReports())
            {
                status("K20 обнаружен, но Windows не смогла включить прямой ввод.");
                return;
            }

            connected(true);
            status("K20 подключён по USB.");
            var buffer = new byte[K20Report.Length];
            using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var monitor = MonitorDevice(device, device.ReadFirmware(), requested, hardware, session);
            try
            {
                while (!session.IsCancellationRequested)
                {
                    int count = await input.ReadAsync(buffer, session.Token).ConfigureAwait(false);
                    if (count == 0)
                        break;

                    if (K20Report.Decode(buffer.AsSpan(0, count)) is { } report)
                        receive(report);
                }
            }
            finally
            {
                connected(false);
                session.Cancel();
                await monitor.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown or the vendor app was opened again.
        }
        catch (Exception error) when (error is Win32Exception or IOException)
        {
            status("Связь с K20 по USB прервалась. Ожидаю подключения.");
        }
    }

    private static async Task<bool> ReadBluetooth(K20BluetoothGatt device, Action<K20Report> receive,
        Action<string> status, Action<bool> connected, Func<K20HardwareState> requested,
        Action<K20HardwareState> hardware, Func<int> stockWheelVersion, CancellationToken stop)
    {
        int initialWheelVersion = stockWheelVersion();
        connected(true);
        status("K20 подключён напрямую по Bluetooth.");
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var monitor = MonitorBluetooth(device, requested, hardware, stockWheelVersion, initialWheelVersion, session);
        bool reconnect;
        try
        {
            await foreach (var report in device.Reports.ReadAllAsync(session.Token).ConfigureAwait(false))
                receive(report);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
        }
        finally
        {
            connected(false);
            session.Cancel();
            reconnect = await monitor.ConfigureAwait(false);
        }
        return reconnect;
    }

    internal static bool BluetoothModeLost(int initialWheelVersion, int wheelVersion, long? connectedAt, long? lastConnectedAt) =>
        initialWheelVersion != wheelVersion || connectedAt is long previous && lastConnectedAt > previous;

    private static async Task<bool> MonitorBluetooth(K20BluetoothGatt device, Func<K20HardwareState> requested,
        Action<K20HardwareState> hardware, Func<int> stockWheelVersion, int initialWheelVersion, CancellationTokenSource session)
    {
        var stop = session.Token;
        long? connectedAt = device.LastConnectionTime();
        try
        {
            int? brightness = await device.ReadBrightness(stop).ConfigureAwait(false);
            if (!stop.IsCancellationRequested)
                device.ReadInitialBattery();
            K20HardwareState? lastReported = null;
            while (!stop.IsCancellationRequested && device.IsPresent() && !HuionRuns() && K20Usb.Find() is null)
            {
                long? latest = device.LastConnectionTime();
                if (BluetoothModeLost(initialWheelVersion, stockWheelVersion(), connectedAt, latest))
                    return true;
                connectedAt ??= latest;

                int? level = requested().Brightness;
                bool updateBrightness = level.HasValue && level != brightness;
                if (updateBrightness)
                    brightness = await device.SetBrightness(level.GetValueOrDefault(), brightness, stop).ConfigureAwait(false);

                var state = new K20HardwareState(brightness, null, device.Firmware, BatteryPercent: device.BatteryPercent);
                if (state != lastReported)
                {
                    hardware(state);
                    lastReported = state;
                }
                if (updateBrightness && brightness is null)
                    break;

                await Task.Delay(TimeSpan.FromMilliseconds(350), stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        finally
        {
            session.Cancel();
        }
        return false;
    }

    private static async Task MonitorDevice(K20Usb device, string? firmware, Func<K20HardwareState> requested,
        Action<K20HardwareState> hardware, CancellationTokenSource session)
    {
        TimeSpan interval = TimeSpan.FromMilliseconds(350);
        K20HardwareState? lastCommand = null;
        K20HardwareState? lastReported = null;
        bool? radialApplied = null;
        try
        {
            while (!session.IsCancellationRequested)
            {
                if (HuionRuns())
                {
                    session.Cancel();
                    return;
                }

                var command = requested();
                if (command != lastCommand)
                {
                    if (command.RadialMode is bool radial && radial != lastCommand?.RadialMode)
                        radialApplied = device.SetRadial(radial) ? radial : null;
                    if (command.Brightness is int level && level != lastCommand?.Brightness)
                        await device.SetBrightness(level, session.Token).ConfigureAwait(false);
                    if (command.SleepOption is int sleep && sleep != lastCommand?.SleepOption)
                        await device.SetSleepOption(sleep, session.Token).ConfigureAwait(false);
                    lastCommand = command;
                }

                var state = new K20HardwareState(device.ReadBrightness(), device.ReadSleepOption(), firmware, radialApplied);
                if (state != lastReported)
                {
                    hardware(state);
                    lastReported = state;
                }
                await Task.Delay(interval, session.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
        }
    }

    internal static bool HuionRuns() => IsRunning("HuionTablet") || IsRunning("HuionTabletCore");

    private static bool IsRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var process in processes)
            process.Dispose();
        return processes.Length > 0;
    }
}
