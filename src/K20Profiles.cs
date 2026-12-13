using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace HuionVolume;

internal sealed record K20ProfileSelection(Profile Buttons, Profile Audio);
internal sealed record K20AudioChoice(Guid? ProfileId, string? Executable, string Label)
{
    public string? ProfileExecutable { get; init; }
}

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
        var audio = settings.Profiles.FirstOrDefault(item => item.Id == k20.PinnedAudioId);
        if (audio is null && k20.PinnedAudioExecutable is string path)
            audio = active with { Name = AudioName(path), Executable = path, K20Bindings = null,
                DialEnabled = true, RadialMode = false };
        audio ??= buttons;
        return new(buttons, audio);
    }

    internal static K20AudioChoice[] AudioChoices(Settings settings, IEnumerable<string> applications)
    {
        var choices = new List<K20AudioChoice> { new(null, null, "Звук текущего профиля") };
        choices.AddRange(settings.Profiles.Select(item => new K20AudioChoice(item.Id, null, item.Name)
        {
            ProfileExecutable = item.Executable
        }));
        var paths = applications.ToList();
        if (settings.K20?.PinnedAudioExecutable is string pinned)
            paths.Insert(0, pinned);
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(item => Profile.IsExecutable(item) && Path.IsPathFullyQualified(item))
            .OrderBy(item => AudioName(item), StringComparer.CurrentCultureIgnoreCase))
        {
            if (!settings.Profiles.Any(profile => AudioMixer.Matches(profile.Executable, path)) ||
                string.Equals(path, settings.K20?.PinnedAudioExecutable, StringComparison.OrdinalIgnoreCase))
                choices.Add(new(null, path, AudioName(path)));
        }
        return choices.ToArray();
    }

    internal static K20AudioChoice SelectedAudio(Settings settings, K20AudioChoice[] choices) =>
        choices.FirstOrDefault(item => item.ProfileId == settings.K20?.PinnedAudioId &&
            string.Equals(item.Executable, settings.K20?.PinnedAudioExecutable, StringComparison.OrdinalIgnoreCase)) ?? choices[0];

    private static string AudioName(string executable) => Path.GetFileNameWithoutExtension(executable);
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
