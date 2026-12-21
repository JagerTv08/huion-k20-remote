using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HuionVolume;

internal record Profile(Guid Id, string Name, string Executable, int Step, string Color,
    K20Action?[]? K20Bindings = null, int SlowStep = 1, bool DialEnabled = true, int DialSensitivity = 3,
    K20Action?[]? QuickMenu = null, bool RadialMode = false, K20Action?[]? HeldBindings = null)
{
    internal static bool IsExecutable(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && (Path.IsPathFullyQualified(value) ||
            (Path.GetFileName(value) == value && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0));

    internal bool IsValid() => Id != Guid.Empty && !string.IsNullOrWhiteSpace(Name)
        && IsExecutable(Executable) && Step is >= 1 and <= 100 && SlowStep is >= 1 and <= 100
        && DialSensitivity is >= 1 and <= 5 && (!RadialMode || DialEnabled)
        && Settings.IsHexColor(Color)
        && (K20Bindings is null || K20Bindings.Length == K20Action.AssignmentCount
            && K20Bindings.All(action => action?.IsValid() != false))
        && (HeldBindings is null || HeldBindings.Length == K20Action.PadKeys
            && HeldBindings.All(action => action?.IsValid() != false))
        && (QuickMenu is null || QuickMenu.Length == K20Action.QuickMenuSlots
            && QuickMenu.All(action => action is null || action.Kind != K20ActionKind.QuickMenu && action.IsValid()));

    internal K20Action? ActionFor(int index) => index >= K20Action.AssignmentCount
        ? QuickMenu?[index - K20Action.AssignmentCount]
        : K20Bindings is null ? K20Action.DefaultFor(index) : K20Bindings[index];

    internal K20Action? HoldActionFor(int index) => HeldBindings?[index];
}

internal record KeyBindings(string Up, string Down, string Next)
{
    internal static KeyBindings Default { get; } =
        new("Ctrl+Alt+Shift+PageUp", "Ctrl+Alt+Shift+PageDown", "Ctrl+Alt+Shift+Home");
}

internal record K20Preferences(bool FollowVolume, int Brightness, int? SleepOption, int FeedbackSeconds = 3,
    bool AutoProfiles = false, Guid? PinnedAudioId = null, string? WindowShortcut = null,
    string? PinnedAudioExecutable = null, K20PickerStyle? PickerStyle = null)
{
    internal static K20Preferences Default { get; } = new(true, 2, null);

    internal static int LevelForVolume(int percent) => (Math.Clamp(percent, 0, 100) + 19) / 20;
}

internal sealed record K20PickerStyle(string BackgroundColor = "#1B222A", int OpacityPercent = 100, int TextSize = 13,
    string? AccentColor = null, int Radius = 10, int OverlayOpacity = 100, bool KeyNumbers = true)
{
    internal static K20PickerStyle Default { get; } = new();
    internal bool IsValid() => Settings.IsHexColor(BackgroundColor)
        && OpacityPercent is >= 55 and <= 100 && TextSize is >= 11 and <= 21
        && Radius is >= 0 and <= 18 && OverlayOpacity is >= 60 and <= 100
        && (AccentColor is null || Settings.IsHexColor(AccentColor));
}

internal record Settings(Profile[] Profiles, Guid ActiveId, KeyBindings Keys, bool ShowOverlay,
    K20Preferences? K20 = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static bool IsHexColor(string? color) => color is not null && Regex.IsMatch(color, @"\A#[0-9A-Fa-f]{6}\z");

    internal static Settings Default()
    {
        string path = "opera.exe";
        foreach (Process opera in Process.GetProcessesByName("opera"))
        {
            using (opera)
            {
                string? executable = AudioMixer.ReadExecutable(opera.Id);
                if (executable is null)
                    continue;
                try
                {
                    if (FileVersionInfo.GetVersionInfo(executable).ProductName
                        ?.StartsWith("Opera GX", StringComparison.OrdinalIgnoreCase) == true)
                        path = executable;
                }
                catch (FileNotFoundException)
                {
                    // The browser may have updated while its processes were being inspected.
                }
            }
        }

        var profile = new Profile(Guid.NewGuid(), "Opera GX", path, 5, "#FF6488");
        return new([profile], profile.Id, KeyBindings.Default, true);
    }

    internal static Settings Load(string path)
    {
        using var stream = File.OpenRead(path);
        var settings = JsonSerializer.Deserialize<Settings>(stream)
            ?? throw new InvalidDataException("Пустой файл настроек.");
        if (settings.Profiles is not { Length: > 0 } ||
            settings.Profiles.Any(profile => profile is null || !profile.IsValid()) ||
            settings.Profiles.Select(profile => profile.Id).Distinct().Count() != settings.Profiles.Length ||
            !settings.Profiles.Any(profile => profile.Id == settings.ActiveId) ||
            settings.Keys is null || settings.K20 is { Brightness: < 0 or > 5 } ||
            settings.K20?.SleepOption is < 0 or > 5 || settings.K20?.FeedbackSeconds is < 1 or > 3600 ||
            settings.K20?.PinnedAudioExecutable is string target &&
                (!Profile.IsExecutable(target) || !Path.IsPathFullyQualified(target)))
            throw new InvalidDataException("Проверьте профили в файле настроек.");

        GlobalHotkeys.ParseBindings(settings.Keys);
        if (!string.IsNullOrWhiteSpace(settings.K20?.WindowShortcut))
            Hotkey.Parse(settings.K20.WindowShortcut);
        if (settings.K20?.PinnedAudioId is Guid pin && !settings.Profiles.Any(profile => profile.Id == pin))
            settings = settings with { K20 = settings.K20 with { PinnedAudioId = null } };
        if (settings.K20?.PickerStyle is { } style && !style.IsValid())
            settings = settings with { K20 = settings.K20 with { PickerStyle = null } };
        return settings;
    }

    internal void Save(string path)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, this, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
