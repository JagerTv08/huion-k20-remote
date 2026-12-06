using System;
using System.IO;
using Microsoft.Win32;

namespace HuionVolume;

internal static class TrayStartup
{
    internal const string Argument = "--tray";
    internal const string EntryName = "HuionVolume.Direct";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    internal static string Command(string executable) => $"\"{Path.GetFullPath(executable)}\" {Argument}";

    internal static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(EntryName) is string command &&
            string.Equals(command, Command(Environment.ProcessPath!), StringComparison.OrdinalIgnoreCase);
    }

    internal static void SetEnabled(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enable)
            key.SetValue(EntryName, Command(Environment.ProcessPath!), RegistryValueKind.String);
        else
            key.DeleteValue(EntryName, throwOnMissingValue: false);
    }
}
