using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace HuionVolume;

public partial class MainWindow
{
    private readonly Dictionary<string, MixerChannel> channels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> mixerWrites = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer mixerWriteTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private bool readingMixer, writingMixer, changingMic;
    private long mixerVersion, micVersion;

    private async Task RefreshMixer()
    {
        if (directInputStop is null || readingMixer || closing || !IsVisible ||
            WindowState == WindowState.Minimized || !NavVolume.IsSelected) return;
        readingMixer = true;
        long before = mixerVersion;
        try
        {
            VolumeResult result;
            try { result = await Task.Run(AudioMixer.ReadApplications); }
            catch (COMException) { result = new VolumeResult([], 1); }
            if (closing || !IsVisible || !NavVolume.IsSelected) return;
            if (before == mixerVersion && !writingMixer)
                PresentChannels(result);
            if (!changingMic)
            {
                long version = micVersion;
                try
                {
                    var mic = await Task.Run(() => MicrophoneAudio.Read(""));
                    if (!closing && !changingMic && version == micVersion) ShowMixerMic(mic);
                }
                catch (COMException)
                {
                    if (closing || version != micVersion) return;
                    MixerMic.IsEnabled = false;
                    MicState.Text = "Недоступен";
                }
            }
        }
        finally { readingMixer = false; }
    }

    private void ShowMixerMic(MicrophoneState mic)
    {
        micVersion++;
        MicState.Text = mic.Muted ? "Выключен" : "Включён";
        MicState.SetResourceReference(ForegroundProperty, mic.Muted ? "DangerText" : "Accent");
        MixerMic.ToolTip = mic.Name;
        MixerMic.IsEnabled = true;
    }

    private async void MixerMic_Click(object sender, RoutedEventArgs e)
    {
        if (changingMic) return;
        changingMic = true;
        MixerMic.IsEnabled = false;
        try { await ToggleK20Microphone(""); }
        finally { changingMic = false; MixerMic.IsEnabled = true; }
    }

    internal void PresentChannels(VolumeResult result)
    {
        var target = ResolveProfiles().Audio;
        var sessions = result.Levels.Where(s => Profile.IsExecutable(s.Executable) && Path.IsPathFullyQualified(s.Executable))
            .GroupBy(s => s.Executable, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => new VolumeResult(g.ToArray(), 0), StringComparer.OrdinalIgnoreCase);
        foreach (var path in channels.Keys.Where(p => !sessions.ContainsKey(p)).ToArray())
        {
            if (channels[path].IsMouseCaptureWithin || mixerWrites.ContainsKey(path)) continue;
            MixerRows.Children.Remove(channels[path]);
            channels.Remove(path);
        }
        foreach (var (path, state) in sessions.OrderBy(s => Path.GetFileName(s.Key), StringComparer.CurrentCultureIgnoreCase))
        {
            if (!channels.TryGetValue(path, out var row))
            {
                channels[path] = row = new MixerChannel(path);
                row.Pinned += async () => await PinMixerChannel(path);
                row.Adjusted += level => QueueMixerWrite(path, level);
                MixerRows.Children.Add(row);
            }
            var profile = ProfileForSession(path);
            row.Present(profile?.Name ?? Path.GetFileNameWithoutExtension(path), AudioMixer.Matches(target.Executable, path),
                state, mixerWrites.ContainsKey(path));
        }
        MixerEmpty.Text = result.Errors == 0 ? "Запустите звук в приложении, чтобы оно появилось здесь." : "Не удалось получить аудиосеансы Windows.";
        MixerEmpty.Visibility = channels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Profile? ProfileForSession(string path) => settings.Profiles
        .OrderByDescending(p => Path.IsPathFullyQualified(p.Executable))
        .FirstOrDefault(p => AudioMixer.Matches(p.Executable, path));

    private async Task PinMixerChannel(string path)
    {
        var profile = ProfileForSession(path);
        var choice = profile is not null && Path.IsPathFullyQualified(profile.Executable)
            ? new K20AudioChoice(profile.Id, null, profile.Name)
            : new K20AudioChoice(null, path, Path.GetFileNameWithoutExtension(path));
        await SelectWheelAudio(choice);
    }

    private void UpdateMixerReading(string executable, VolumeResult result)
    {
        if (writingMixer) return;
        foreach (var (path, channel) in channels)
        {
            if (mixerWrites.ContainsKey(path) || !AudioMixer.Matches(executable, path)) continue;
            channel.UpdateLevel(new VolumeResult(result.Levels.Where(s => AudioMixer.Matches(path, s.Executable)).ToArray(), 0));
        }
    }

    private void QueueMixerWrite(string path, int value)
    {
        if (closing) return;
        mixerVersion++;
        mixerWrites[path] = value;
        if (!writingMixer) mixerWriteTimer.Start();
    }

    private async void FlushMixerWrites(object? sender, EventArgs e)
    {
        mixerWriteTimer.Stop();
        if (writingMixer || closing) return;
        writingMixer = true;
        var updates = mixerWrites.ToArray();
        mixerWrites.Clear();
        try
        {
            foreach (var (path, value) in updates)
            {
                if (closing) return;
                await audioQueue.WaitAsync();
                try
                {
                    if (closing || mixerWrites.ContainsKey(path)) continue;
                    var state = await Task.Run(() => AudioMixer.Set(path, value));
                    if (state.Errors > 0 || state.Levels.Count == 0)
                        Report("Не удалось изменить громкость · " + Path.GetFileNameWithoutExtension(path));
                }
                catch (COMException) { Report("Служба звука Windows недоступна."); }
                finally { audioQueue.Release(); }
            }
        }
        finally
        {
            writingMixer = false;
            mixerVersion++;
            if (!closing && mixerWrites.Count > 0) mixerWriteTimer.Start();
        }
        if (!closing && mixerWrites.Count == 0)
        {
            await RefreshAudio();
            await RefreshMixer();
        }
    }
}
