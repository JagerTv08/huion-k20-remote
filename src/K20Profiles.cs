using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace HuionVolume;

internal sealed record K20ProfileSelection(Profile Buttons, Profile Audio);

internal static class K20Profiles
{
    internal static K20ProfileSelection Resolve(Settings settings, string? foreground, bool direct)
    {
        Profile active = settings.Profiles.Single(item => item.Id == settings.ActiveId);
        if (!direct || settings.K20 is not { } k20)
            return new(active, active);

        Profile? matching = null;
        if (k20.AutoProfiles && foreground is not null)
        {
            matching = settings.Profiles.FirstOrDefault(item =>
                Path.IsPathFullyQualified(item.Executable) && AudioMixer.Matches(item.Executable, foreground));
            matching ??= settings.Profiles.FirstOrDefault(item => AudioMixer.Matches(item.Executable, foreground));
        }

        var buttons = matching ?? active;
        var audio = settings.Profiles.FirstOrDefault(item => item.Id == k20.PinnedAudioId) ?? buttons;
        return new(buttons, audio);
    }
}

internal sealed class ForegroundApplication
{
    private uint lastProcess;
    private string? executable;

    internal string? Read()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out uint pid) == 0)
            return null;

        if (pid != lastProcess)
        {
            executable = AudioMixer.ReadExecutable((int)pid);
            lastProcess = pid;
        }

        return executable;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
