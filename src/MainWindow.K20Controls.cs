using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace HuionVolume;

public partial class MainWindow
{
    private K20AudioPicker? audioPicker;
    private CancellationTokenSource? activeChain;

    private void LoadK20Microphones(string id)
    {
        K20Microphone.ItemsSource = MicrophoneAudio.Choices(id);
        K20Microphone.SelectedValue = id;
    }

    private async Task ToggleK20Microphone(string id)
    {
        try
        {
            var state = await Task.Run(() => MicrophoneAudio.Toggle(id));
            if (closing)
                return;
            if (id.Length == 0) ShowMixerMic(state);
            string reading = state.Muted ? "Микрофон выключен" : "Микрофон включён";
            Report($"{reading} · {state.Name}");
            if (settings.ShowOverlay)
                overlay.PresentStatus(state.Name, reading, state.Muted ? theme.LegibleColor("#FF8BA2") : theme.Accent);
        }
        catch (COMException)
        {
            if (closing)
                return;
            Report("Микрофон недоступен. Проверьте устройство записи Windows.");
            if (settings.ShowOverlay)
                overlay.PresentStatus("Микрофон", "Недоступен", theme.LegibleColor("#FF8BA2"));
        }
    }

    private void RefreshChainSummary() =>
        K20ChainSummary.Text = k20Chain is { Length: > 0 } chain ? $"Шагов: {chain.Length}" : "Добавьте шаги";

    private void EditK20Chain_Click(object sender, RoutedEventArgs args)
    {
        var editor = new K20ChainDialog(k20Chain) { Owner = this, Icon = Icon };
        editor.SourceInitialized += (_, _) => ApplyWindowFrame(editor);
        if (editor.ShowDialog() == true)
        {
            k20Chain = editor.Result;
            RefreshChainSummary();
        }
    }

    private async Task RunK20Chain(K20ChainStep[] steps)
    {
        if (activeChain is not null)
            return;

        using var run = CancellationTokenSource.CreateLinkedTokenSource(directInputStop?.Token ?? CancellationToken.None);
        activeChain = run;
        try
        {
            foreach (var step in steps)
            {
                run.Token.ThrowIfCancellationRequested();
                await PlayK20Action(step.Action);
                if (step.DelayAfterMs > 0)
                    await Task.Delay(step.DelayAfterMs, run.Token);
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        finally
        {
            activeChain = null;
        }
    }

    private void RefreshAudioPins()
    {
        var choices = K20Profiles.AudioChoices(settings, []);
        PinnedAudio.ItemsSource = choices;
        PinnedAudio.SelectedItem = K20Profiles.SelectedAudio(settings, choices);
    }

    private async void OpenAudioPicker_Click(object sender, RoutedEventArgs args) => await ShowAudioPicker();

    private void EditAudioPickerStyle_Click(object sender, RoutedEventArgs args)
    {
        var editor = new K20PickerStyleDialog(Appearance, PickColor)
        {
            Owner = this,
            Icon = Icon
        };
        editor.SourceInitialized += (_, _) => ApplyWindowFrame(editor);
        if (editor.ShowDialog() != true)
            return;
        var preferences = settings.K20 ?? K20Preferences.Default;
        var style = editor.Selection;
        if (Save(settings with { K20 = preferences with { PickerStyle = style == K20PickerStyle.Default ? null : style } }))
            Report("Общее оформление сохранено.");
    }

    private async Task ShowAudioPicker()
    {
        if (audioPicker is not null || closing)
            return;
        if (ResolveProfiles().Audio.RadialMode)
        {
            Report("Для выбора приложения переключите колесо K20 в настраиваемый режим.");
            return;
        }

        guide?.Dismiss();
        quickMenu?.Hide();
        overlay.Dismiss();
        padGestures.Reset();
        padTimer.Stop();
        wheelSpeed.Reset();
        centerGesture.Reset();
        centerTimer.Stop();

        var picker = new K20AudioPicker(Appearance);
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        bool reading = false;
        bool listedSessions = false;
        audioPicker = picker;
        picker.Closed += (_, _) =>
        {
            refresh.Stop();
            audioPicker = null;
        };
        picker.Chosen += async choice => await SelectWheelAudio(choice);
        refresh.Tick += async (_, _) => await RefreshLevels();
        SetChoices([]);
        picker.Show();
        refresh.Start();
        await RefreshLevels();

        async Task RefreshLevels()
        {
            if (reading || audioPicker != picker)
                return;
            reading = true;
            try
            {
                var sessions = await Task.Run(AudioMixer.ReadApplications);
                if (audioPicker != picker)
                    return;
                if (!listedSessions)
                {
                    SetChoices(sessions.Levels.Select(session => session.Executable).ToArray());
                    listedSessions = true;
                }
                picker.UpdateVolumes(sessions.Levels, ResolveProfiles().Buttons.Executable);
            }
            catch (COMException)
            {
                if (audioPicker == picker)
                    picker.UpdateVolumes([], ResolveProfiles().Buttons.Executable);
            }
            finally
            {
                reading = false;
            }
        }

        void SetChoices(string[] applications)
        {
            var choices = K20Profiles.AudioChoices(settings, applications);
            picker.UpdateChoices(choices, K20Profiles.SelectedAudio(settings, choices));
        }
    }

    private async Task SelectWheelAudio(K20AudioChoice choice)
    {
        if (closing || choice.ProfileId is Guid id && !settings.Profiles.Any(profile => profile.Id == id))
            return;
        var preferences = (settings.K20 ?? K20Preferences.Default) with
        {
            PinnedAudioId = choice.ProfileId,
            PinnedAudioExecutable = choice.Executable
        };
        if (!Save(settings with { K20 = preferences }))
            return;

        RefreshAudioPins();
        var selection = SyncProfiles();
        _ = RefreshMixer();
        UpdateK20Request();
        Report($"Колесо управляет звуком · {selection.Audio.Name}");
        if (settings.ShowOverlay)
            overlay.PresentStatus("Громкость приложения", selection.Audio.Name, VolumeAccent(selection.Audio.Color));
        await RefreshAudio();
    }
}
