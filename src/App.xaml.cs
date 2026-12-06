using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace HuionVolume;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activateWindow;
    private RegisteredWaitHandle? activationListener;
    private bool exiting;

    protected override void OnStartup(StartupEventArgs args)
    {
        base.OnStartup(args);
        bool direct = string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath),
            "HuionVolume.Direct", StringComparison.OrdinalIgnoreCase);
        bool fromStartup = direct && args.Args.Contains(TrayStartup.Argument, StringComparer.OrdinalIgnoreCase);
        string instanceName = direct ? @"Local\HuionVolume.Direct" : @"Local\HuionVolume.SettingsWindow";
        activateWindow = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Open");
        instance = new Mutex(true, instanceName, out bool first);
        if (!first)
        {
            if (!fromStartup)
                activateWindow.Set();
            Shutdown();
            return;
        }

        var window = new MainWindow(direct);
        MainWindow = window;
        activationListener = ThreadPool.RegisterWaitForSingleObject(activateWindow, (_, _) =>
            Dispatcher.BeginInvoke(() =>
            {
                if (!exiting)
                    window.ShowFromTray();
            }), null, Timeout.Infinite, executeOnlyOnce: false);
        if (fromStartup)
            window.StartInTray();
        else
            window.Show();
    }

    protected override void OnExit(ExitEventArgs args)
    {
        exiting = true;
        activationListener?.Unregister(null);
        activateWindow?.Dispose();
        instance?.Dispose();
        base.OnExit(args);
    }
}
