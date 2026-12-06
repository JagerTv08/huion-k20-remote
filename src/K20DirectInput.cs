using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HuionVolume;

internal sealed record K20HardwareState(int? Brightness, int? SleepOption, string? Firmware = null, bool? RadialMode = null);

internal static class K20DirectInput
{
    internal static async Task Run(Action<K20Report> receive, Action<string> status, Action<bool> connected,
        Func<K20HardwareState> requested, Action<K20HardwareState> hardware, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (HuionRuns())
                    status("Завершите HuionTablet через меню значка в трее, чтобы подключить K20 напрямую.");
                else if (K20Usb.Find() is not { } device)
                    status("Подключите Keydial Mini K20 по USB.");
                else
                    await Read(device, receive, status, connected, requested, hardware, stop).ConfigureAwait(false);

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
            status("Связь с K20 прервалась. Ожидаю USB-подключение.");
        }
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
