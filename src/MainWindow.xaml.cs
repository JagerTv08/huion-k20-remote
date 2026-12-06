using System;
using System.ComponentModel;
using System.Drawing;
using System.Diagnostics;
using System.Numerics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace HuionVolume;

public partial class MainWindow : Window
{
    private readonly string settingsPath;
    private readonly SemaphoreSlim audioQueue = new(1, 1);
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly VolumeOverlay overlay;
    private readonly K20Guide? guide;
    private K20QuickMenu? quickMenu;
    private readonly AudioMuteToggle audioMute = new();
    private readonly K20CenterGesture centerGesture = new(TimeProvider.System);
    private readonly K20WheelSpeed wheelSpeed = new(TimeProvider.System);
    private readonly ForegroundApplication foreground = new();
    private readonly DispatcherTimer centerTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private K20ProfileSelection? lastRouting;
    private readonly Forms.NotifyIcon tray;
    private readonly Icon? trayIcon;
    private static readonly Uri BrandIcon = new("pack://application:,,,/HuionVolume;component/Assets/HuionTablet.ico");
    private GlobalHotkeys? hotkeys;
    private Settings settings;
    private bool rendering;
    private bool closing;
    private string? loadError;
    private VolumeResult? lastVolume;
    private WheelVolumeBatch? pendingWheelVolume;
    private readonly CancellationTokenSource? directInputStop;
    private uint k20Buttons;
    private int k20WheelMode;
    private int k20BindingIndex;
    private bool syncingK20EditorMode;
    private bool learnK20Button;
    private bool recordingK20Shortcut;
    private string k20Shortcut = "";
    private K20HardwareState? lastHardware;

    private record ActionChoice(K20ActionKind Kind, string Label);
    private record PinChoice(Guid Id, string Label);
    private sealed record WheelVolumeBatch(Profile Profile, WheelVolumeSteps Steps);
    private static readonly ActionChoice[] K20Choices = Enum.GetValues<K20ActionKind>()
        .Select(kind => new ActionChoice(kind, K20Action.LabelFor(kind))).ToArray();
    private static readonly ActionChoice[] K20QuickChoices = K20Choices
        .Where(choice => choice.Kind != K20ActionKind.QuickMenu).ToArray();
    private K20HardwareState k20Request = new(null, null);
    private readonly K20BrightnessFeedback k20Feedback = new(TimeProvider.System);
    private readonly DispatcherTimer k20IdleTimer = new();
    private static readonly string[] SleepModes = ["Никогда", "15 минут", "30 минут", "1 час", "1 час 30 минут", "2 часа"];

    public MainWindow(bool directK20 = false)
        : this(directK20, Path.Combine(AppContext.BaseDirectory, "settings.json")) { }

    internal MainWindow(bool directK20, string settingsPath)
    {
        this.settingsPath = settingsPath;
        settings = LoadSettings();
        InitializeComponent();
        AttachBrandMark();
        overlay = new VolumeOverlay();
        if (directK20)
        {
            directInputStop = new CancellationTokenSource();
            guide = new K20Guide();
            centerTimer.Tick += async (_, _) => await HandleCenterAction(centerGesture.Tick());
            MuteButton.Visibility = Visibility.Visible;
            RoutingPanel.Visibility = Visibility.Visible;
            SlowStepPanel.Visibility = Visibility.Visible;
            WheelModePanel.Visibility = Visibility.Visible;
            NavAssignments.Visibility = Visibility.Visible;
            NavDevice.Visibility = Visibility.Visible;
            LinkDot.Visibility = Visibility.Visible;
            FastStepLabel.Text = "Быстрый шаг, п. п.";
            Title = "Пульт громкости HUION · прямой USB";
            Icon = LoadWindowIcon();
            K20Mode.Text = "Keydial Mini K20";
            k20IdleTimer.Tick += (_, _) => UpdateK20Request();
            DriverSettingsPanel.Visibility = Visibility.Collapsed;
            DirectSettingsPanel.Visibility = Visibility.Visible;
            K20ActionsPanel.Visibility = Visibility.Visible;
            SupportPanel.Visibility = Visibility.Visible;
            StartupButton.Visibility = Visibility.Visible;
            RefreshStartupButton();
            K20EditorMode.ItemsSource = new[] { "Режим 1", "Режим 2", "Режим 3" };
            K20DeviceMap.PadSelected += SelectK20Binding;
            K20DeviceMap.DialSelected += () => SelectK20Binding(IsEditingK20Wheel ? k20BindingIndex : K20Action.PadKeys + 2 * k20WheelMode);
            Navigation.SelectionChanged += (_, _) =>
            {
                if (!NavAssignments.IsSelected)
                    learnK20Button = false;
            };
            ManualBrightness.ItemsSource = Enumerable.Range(0, 6);
            DeviceSleep.ItemsSource = new[] { "Оставить текущий" }.Concat(SleepModes);
            DialSensitivity.ItemsSource = Enumerable.Range(1, 5);
            DialMode.ItemsSource = new[] { "Настраиваемое", "Windows Radial", "Выключено" };
        }
        trayIcon = directK20 ? LoadTrayIcon() : null;
        tray = new Forms.NotifyIcon
        {
            Icon = trayIcon ?? SystemIcons.Application,
            Text = Title,
            ContextMenuStrip = CreateTrayMenu(directK20),
            Visible = directK20
        };
        tray.DoubleClick += (_, _) => ShowFromTray();

        SourceInitialized += (_, _) =>
        {
            EnableDarkWindowFrame(this);
            if (directInputStop is { } stop)
            {
                Report("Подключаю K20 напрямую по USB…");
                if (HwndSource.FromHwnd(new WindowInteropHelper(this).Handle) is { } directSource)
                {
                    hotkeys = new GlobalHotkeys(directSource, HandleDial);
                    hotkeys.Attach();
                    TryApplyWindowShortcut(settings.K20?.WindowShortcut);
                }
                _ = Task.Run(() => K20DirectInput.Run(
                    report => Dispatcher.BeginInvoke(() => HandleDirectReport(report)),
                    message => Dispatcher.BeginInvoke(() =>
                    {
                        if (!closing && StatusLine.Text != message)
                            Report(message);
                    }),
                    connected => Dispatcher.BeginInvoke(() => HandleK20Connection(connected)),
                    () => Volatile.Read(ref k20Request),
                    state => Dispatcher.BeginInvoke(() => ShowHardwareState(state)),
                    stop.Token));
                return;
            }

            var source = (HwndSource)PresentationSource.FromVisual(this);
            hotkeys = new GlobalHotkeys(source, HandleDial);
            hotkeys.Attach();
            try
            {
                hotkeys.Apply(settings.Keys);
                Report(loadError ?? "Пульт готов. Настройте направления в HuionTablet или проверьте кнопками + / −.");
            }
            catch (Exception exception) when (exception is FormatException or Win32Exception)
            {
                Report(exception.Message);
            }
            UpdateHotkeyStatus();
        };

        Loaded += async (_, _) => await RefreshAudio();
        refreshTimer.Tick += async (_, _) =>
        {
            if (audioQueue.CurrentCount != 0 && (directInputStop is not null || IsVisible && WindowState != WindowState.Minimized))
                await RefreshAudio();
        };
        refreshTimer.Start();
        Closing += (_, _) => ShutDown();
        RenderSettings();
    }

    private Profile Active => settings.Profiles.Single(item => item.Id == settings.ActiveId);

    private K20ProfileSelection ResolveProfiles()
    {
        bool direct = directInputStop is not null;
        return K20Profiles.Resolve(settings,
            direct && settings.K20?.AutoProfiles == true ? foreground.Read() : null, direct);
    }

    private K20ProfileSelection SyncProfiles()
    {
        var selection = ResolveProfiles();
        if (directInputStop is null)
            return selection;

        if (lastRouting is { } previous && (previous.Audio.Id != selection.Audio.Id ||
            previous.Audio.Executable != selection.Audio.Executable))
        {
            k20WheelMode = 0;
            wheelSpeed.Reset();
            ExactVolume.Clear();
            ResetVolumeReading();
        }
        if (lastRouting is { } old && (old.Audio.RadialMode != selection.Audio.RadialMode
            || old.Audio.DialEnabled != selection.Audio.DialEnabled))
        {
            centerGesture.Reset();
            centerTimer.Stop();
            wheelSpeed.Reset();
            guide?.Dismiss();
        }
        if (guide?.IsVisible == true && lastRouting != selection)
            guide.Populate(selection, k20WheelMode);
        if (quickMenu?.IsVisible == true && lastRouting?.Buttons != selection.Buttons)
            quickMenu.UpdateSlots(selection.Buttons);
        lastRouting = selection;
        ProfilesCaption.Text = selection.Buttons.Id == selection.Audio.Id
            ? "Профиль"
            : $"Кнопки · {selection.Buttons.Name}    Звук · {selection.Audio.Name}";
        ProfilesCaption.ToolTip = ProfilesCaption.Text;
        return selection;
    }

    private Settings LoadSettings()
    {
        try
        {
            return Settings.Load(settingsPath);
        }
        catch (FileNotFoundException)
        {
            return Settings.Default();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or FormatException)
        {
            loadError = "Не удалось прочитать settings.json. Используется профиль по умолчанию.";
            return Settings.Default();
        }
    }

    private bool Save(Settings proposed)
    {
        try
        {
            // Preserve a damaged settings file once before replacing it with a valid one.
            if (loadError is not null && File.Exists(settingsPath) && !File.Exists(settingsPath + ".backup"))
                File.Copy(settingsPath, settingsPath + ".backup");
            proposed.Save(settingsPath);
            settings = proposed;
            loadError = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Report("Не удалось сохранить settings.json. Проверьте права на папку приложения.");
            return false;
        }
    }

    private void RenderSettings()
    {
        rendering = true;
        try
        {
            ProfilesList.ItemsSource = settings.Profiles;
            ProfilesList.SelectedValue = settings.ActiveId;
            ProfileName.Text = Active.Name;
            Executable.Text = Active.Executable;
            Step.Text = Active.Step.ToString();
            SlowStep.Text = Active.SlowStep.ToString();
            DialMode.SelectedIndex = Active.RadialMode ? 1 : Active.DialEnabled ? 0 : 2;
            DialSensitivity.SelectedItem = Active.DialSensitivity;
            UpdateColor(Active.Color);
            DeleteProfile.IsEnabled = settings.Profiles.Length > 1;
            ShowOverlay.IsChecked = settings.ShowOverlay;
            LouderKey.Text = settings.Keys.Up;
            QuieterKey.Text = settings.Keys.Down;
            NextKey.Text = settings.Keys.Next;
            var hardware = settings.K20 ?? K20Preferences.Default;
            FollowVolume.IsChecked = hardware.FollowVolume;
            ManualBrightness.SelectedIndex = hardware.Brightness;
            FeedbackSeconds.Text = hardware.FeedbackSeconds.ToString();
            WindowShortcut.Text = hardware.WindowShortcut ?? "";
            DeviceSleep.SelectedIndex = hardware.SleepOption is int sleep ? sleep + 1 : 0;
            AutoProfiles.IsChecked = hardware.AutoProfiles;
            PinnedAudio.ItemsSource = new[] { new PinChoice(Guid.Empty, "Звук текущего профиля") }
                .Concat(settings.Profiles.Select(item => new PinChoice(item.Id, item.Name))).ToArray();
            PinnedAudio.SelectedValue = hardware.PinnedAudioId ?? Guid.Empty;
            if (directInputStop is not null)
            {
                RenderK20Binding();
                SyncProfiles();
            }
            UpdateK20Request();
        }
        finally
        {
            rendering = false;
        }
    }

    private void UpdateColor(string value)
    {
        ColorValue.Text = value;
        ColorSwatch.Background = VolumeOverlay.BrushFor(value);
    }

    private void Report(string message) => StatusLine.Text = message;

    private async Task RefreshAudio() => await RunAudio(AudioMixer.Read, show: false);

    private Task RunAudio(Func<string, VolumeResult> operation, bool show, bool muteChange = false)
    {
        // Enqueue other audio operations between the wheel steps before and after them.
        pendingWheelVolume = null;
        return RunAudio(SyncProfiles().Audio, operation, show, muteChange);
    }

    private async Task RunAudio(Profile profile, Func<string, VolumeResult> operation, bool show,
        bool muteChange = false, WheelVolumeBatch? wheelBatch = null)
    {
        await audioQueue.WaitAsync();
        try
        {
            if (ReferenceEquals(pendingWheelVolume, wheelBatch))
                pendingWheelVolume = null;
            if (closing)
                return;

            var result = await Task.Run(() => operation(profile.Executable));
            if (closing || profile != ResolveProfiles().Audio)
                return;

            int? previousVolume = lastVolume?.Maximum;
            lastVolume = result;
            if (directInputStop is not null && result.Maximum is int currentVolume
                && (show || previousVolume is int previous && previous != currentVolume))
                k20Feedback.ShowVolume(muteChange && result.IsMuted);
            UpdateK20Request();
            VolumeValue.Text = result.Minimum.HasValue ? result.Display : "—";
            VolumeBar.Foreground = VolumeOverlay.BrushFor(profile.Color);
            VolumeBar.Value = result.IsMuted ? 0 : result.Maximum ?? 0;
            MuteButton.IsEnabled = result.Levels.Count > 0;
            MuteButton.Content = result.IsMuted ? "Включить звук" : "Выключить звук";
            AudioStatus.Text = result switch
            {
                { Errors: > 0, Levels.Count: 0 } => "Не удалось прочитать аудиосеансы Windows.",
                { Levels.Count: 0 } => "Нет аудиосеанса. Запустите звук в этом приложении.",
                { Errors: > 0 } => "Часть аудиосеансов недоступна.",
                { IsMuted: true } => "Звук выключен",
                _ => "Громкость приложения в Windows"
            };
            if (show && settings.ShowOverlay)
                overlay.Present(profile.Name, profile.Color,
                    result.IsMuted ? "Без звука" : result.Minimum.HasValue ? result.Display : "Нет звука",
                    result.IsMuted ? 0 : result.Maximum ?? 0);
        }
        catch (COMException)
        {
            if (closing || profile != ResolveProfiles().Audio)
                return;
            lastVolume = null;
            k20Feedback.Clear();
            UpdateK20Request();
            VolumeBar.Value = 0;
            VolumeValue.Text = "—";
            MuteButton.IsEnabled = false;
            AudioStatus.Text = "Служба звука Windows недоступна.";
            if (show && settings.ShowOverlay)
                overlay.Present(profile.Name, profile.Color, "Звук недоступен", 0);
        }
        finally
        {
            audioQueue.Release();
        }
    }

    private async Task Adjust(int direction)
    {
        int points = ResolveProfiles().Audio.Step * direction;
        await RunAudio(path => AudioMixer.Adjust(path, points), show: true);
    }

    private Task QueueWheelVolume(Profile profile, int points)
    {
        if (pendingWheelVolume is { } queued && queued.Profile == profile)
        {
            queued.Steps.Add(points);
            return Task.CompletedTask;
        }

        // Only a batch waiting for Core Audio can collect more detents.
        var batch = new WheelVolumeBatch(profile, new WheelVolumeSteps());
        batch.Steps.Add(points);
        pendingWheelVolume = batch;
        return RunAudio(profile, path => AudioMixer.Adjust(path, batch.Steps), show: true, wheelBatch: batch);
    }

    private async Task ToggleMute() => await RunAudio(audioMute.Toggle, show: true, muteChange: true);

    private async void ToggleMute_Click(object sender, RoutedEventArgs args) => await ToggleMute();

    private void UpdateK20Request()
    {
        if (directInputStop is null)
            return;
        var preferences = settings.K20 ?? K20Preferences.Default;
        int level = k20Feedback.Level(preferences, lastVolume?.Maximum);
        Volatile.Write(ref k20Request, new K20HardwareState(level, preferences.SleepOption,
            RadialMode: lastRouting?.Audio.RadialMode ?? Active.RadialMode));

        k20IdleTimer.Stop();
        TimeSpan remaining = k20Feedback.Remaining(preferences);
        if (remaining > TimeSpan.Zero)
        {
            k20IdleTimer.Interval = remaining > TimeSpan.FromMilliseconds(20)
                ? remaining : TimeSpan.FromMilliseconds(20);
            k20IdleTimer.Start();
        }
    }

    private void ShowHardwareState(K20HardwareState state)
    {
        if (closing)
            return;
        lastHardware = state;
        string brightness = state.Brightness?.ToString() ?? "—";
        string sleep = state.SleepOption is int option ? SleepModes[option] : "—";
        K20HardwareStatus.Text = $"Светодиод {brightness} / 5 · сон {sleep}";
    }

    private void SaveK20_Click(object sender, RoutedEventArgs args)
    {
        if (ManualBrightness.SelectedIndex < 0 || DeviceSleep.SelectedIndex < 0)
            return;

        int? sleepOption = DeviceSleep.SelectedIndex == 0 ? null : DeviceSleep.SelectedIndex - 1;
        if (!int.TryParse(FeedbackSeconds.Text, out int feedbackSeconds) || feedbackSeconds is < 1 or > 3600)
        {
            Report("Укажите задержку от 1 до 3600 секунд.");
            return;
        }

        var preferences = (settings.K20 ?? K20Preferences.Default) with
        {
            FollowVolume = FollowVolume.IsChecked == true,
            Brightness = ManualBrightness.SelectedIndex,
            SleepOption = sleepOption,
            FeedbackSeconds = feedbackSeconds
        };
        if (Save(settings with { K20 = preferences }))
        {
            k20Feedback.Clear();
            UpdateK20Request();
            Report("Настройки K20 сохранены.");
        }
    }

    private async void SaveRouting_Click(object sender, RoutedEventArgs args)
    {
        if (PinnedAudio.SelectedValue is not Guid pin)
            return;
        var preferences = (settings.K20 ?? K20Preferences.Default) with
        {
            AutoProfiles = AutoProfiles.IsChecked == true,
            PinnedAudioId = pin == Guid.Empty ? null : pin
        };
        if (Save(settings with { K20 = preferences }))
        {
            SyncProfiles();
            Report("Настройки выбора профиля сохранены.");
            await RefreshAudio();
        }
    }

    private void ShowGuide_Click(object sender, RoutedEventArgs args)
    {
        if (guide?.IsVisible == true)
            guide.Dismiss();
        else
            guide?.Present(SyncProfiles(), k20WheelMode, timed: true);
    }

    private bool IsEditingK20Pad => k20BindingIndex < K20Action.PadKeys;
    private bool IsEditingK20Wheel => k20BindingIndex is >= K20Action.PadKeys and < K20Action.AssignmentCount;

    private void SelectK20Binding(int index)
    {
        learnK20Button = false;
        if (k20BindingIndex == index)
            return;
        k20BindingIndex = index;
        RenderK20Binding();
    }

    private void RenderK20Binding()
    {
        int index = k20BindingIndex;
        bool menuSlot = index >= K20Action.AssignmentCount;
        bool wheelSlot = IsEditingK20Wheel;
        K20SelectedLabel.Text = wheelSlot ? "Колесо"
            : menuSlot ? $"Быстрое меню · {index - K20Action.AssignmentCount + 1}" : $"Кнопка {index + 1}";
        K20WheelTargets.Visibility = wheelSlot ? Visibility.Visible : Visibility.Collapsed;
        K20QuickTargets.Visibility = menuSlot ? Visibility.Visible : Visibility.Collapsed;
        if (wheelSlot)
        {
            int direction = index - K20Action.PadKeys;
            syncingK20EditorMode = true;
            K20EditorMode.SelectedIndex = direction / 2;
            syncingK20EditorMode = false;
            K20WheelLeft.IsChecked = direction % 2 == 0;
            K20WheelRight.IsChecked = direction % 2 != 0;
        }
        if (menuSlot)
        {
            for (int slot = 0; slot < K20QuickTargets.Children.Count; slot++)
                ((RadioButton)K20QuickTargets.Children[slot]).IsChecked = index == K20Action.AssignmentCount + slot;
        }

        var binding = Active.ActionFor(index);
        K20DeviceMap.Present(Active, index);
        K20ResetBinding.Visibility = IsEditingK20Pad ? Visibility.Visible : Visibility.Collapsed;
        K20ResetBinding.IsEnabled = IsEditingK20Pad && binding is not null;
        K20BindingAction.ItemsSource = menuSlot ? K20QuickChoices : K20Choices;
        K20BindingAction.SelectedValue = binding?.Kind ?? K20ActionKind.None;
        k20Shortcut = binding is { Kind: K20ActionKind.Key } ? binding.Value : "";
        K20BindingValue.Text = binding is { Kind: not K20ActionKind.Key } ? binding.Value : "";
        SetK20ShortcutRecording(false);
        K20BindingLabel.Text = binding?.Label ?? "";
    }

    private void K20EditorMode_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (syncingK20EditorMode || !IsEditingK20Wheel || K20EditorMode.SelectedIndex < 0)
            return;
        int direction = (k20BindingIndex - K20Action.PadKeys) % 2;
        SelectK20Binding(K20Action.PadKeys + 2 * K20EditorMode.SelectedIndex + direction);
    }

    private void K20WheelDirection_Click(object sender, RoutedEventArgs args) =>
        SelectK20Binding(K20Action.PadKeys + 2 * K20EditorMode.SelectedIndex + (ReferenceEquals(sender, K20WheelRight) ? 1 : 0));

    private void K20QuickEditor_Click(object sender, RoutedEventArgs args) =>
        SelectK20Binding(k20BindingIndex >= K20Action.AssignmentCount ? k20BindingIndex : K20Action.AssignmentCount);

    private void K20QuickSlot_Click(object sender, RoutedEventArgs args) =>
        SelectK20Binding(K20Action.AssignmentCount + int.Parse((string)((RadioButton)sender).Tag));

    private void K20BindingAction_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (K20BindingValue is null || K20BindingHint is null || K20BrowseAction is null || K20BindingShortcut is null)
            return;
        var action = new K20Action(K20BindingAction.SelectedValue is K20ActionKind kind ? kind : K20ActionKind.None);
        bool isShortcut = action.Kind == K20ActionKind.Key;
        SetK20ShortcutRecording(false);
        K20BindingShortcut.Visibility = isShortcut ? Visibility.Visible : Visibility.Collapsed;
        K20BindingValue.IsEnabled = action.NeedsValue && !isShortcut;
        K20BindingValue.Visibility = K20BindingValue.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        K20BrowseAction.Visibility = action.Kind == K20ActionKind.Launch ? Visibility.Visible : Visibility.Collapsed;
        K20BindingHint.Text = action.Kind switch
        {
            K20ActionKind.Key => "Начните запись, удерживайте модификаторы и нажмите основную клавишу.",
            K20ActionKind.Launch => "Полный путь к .exe",
            _ => "Модификаторы мыши, например Ctrl+Shift. Можно оставить пустым."
        };
        K20BindingHint.Visibility = action.NeedsValue ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetK20ShortcutRecording(bool recording)
    {
        recordingK20Shortcut = recording;
        UpdateK20ShortcutLabel(Keyboard.Modifiers);
    }

    private void UpdateK20ShortcutLabel(ModifierKeys modifiers)
    {
        if (recordingK20Shortcut)
        {
            K20BindingShortcut.Content = modifiers == ModifierKeys.None ? "Нажмите клавишу…" : Hotkey.FormatModifiers(modifiers) + "…";
            return;
        }
        K20BindingShortcut.Content = k20Shortcut.Length == 0 ? "Записать сочетание" : Hotkey.Display(k20Shortcut);
    }

    private void K20BindingShortcut_Click(object sender, RoutedEventArgs args)
    {
        K20BindingShortcut.Focus();
        SetK20ShortcutRecording(!recordingK20Shortcut);
    }

    private void K20BindingShortcut_LostFocus(object sender, KeyboardFocusChangedEventArgs args) =>
        SetK20ShortcutRecording(false);

    private void K20BindingShortcut_KeyDown(object sender, KeyEventArgs args)
    {
        if (!recordingK20Shortcut && !args.IsRepeat)
            return;
        args.Handled = true;
        if (args.IsRepeat)
            return;

        var key = args.Key switch
        {
            Key.System => args.SystemKey,
            Key.ImeProcessed => args.ImeProcessedKey,
            Key.DeadCharProcessed => args.DeadCharProcessedKey,
            _ => args.Key
        };
        var modifiers = args.KeyboardDevice.Modifiers;
        if (Hotkey.FormatRecorded(key, modifiers) is string shortcut)
        {
            k20Shortcut = shortcut;
            SetK20ShortcutRecording(false);
        }
        else
            UpdateK20ShortcutLabel(modifiers);
    }

    private void K20BindingShortcut_KeyUp(object sender, KeyEventArgs args)
    {
        if (recordingK20Shortcut)
            UpdateK20ShortcutLabel(args.KeyboardDevice.Modifiers);
    }

    private void BrowseK20Action_Click(object sender, RoutedEventArgs args)
    {
        if (PickExecutable() is string path)
        {
            K20BindingAction.SelectedValue = K20ActionKind.Launch;
            K20BindingValue.Text = path;
        }
    }

    private void SaveK20Action_Click(object sender, RoutedEventArgs args)
    {
        if (K20BindingAction.SelectedValue is not K20ActionKind kind)
            return;
        string value = kind == K20ActionKind.Key ? k20Shortcut
            : K20BindingValue.IsEnabled ? K20BindingValue.Text.Trim() : "";
        var action = new K20Action(kind, value, K20BindingLabel.Text.Trim());
        if (!action.IsValid())
        {
            Report(K20BindingHint.Text);
            return;
        }

        if (SaveK20Binding(kind == K20ActionKind.None && action.Label.Length == 0 ? null : action))
            Report("Назначение K20 сохранено.");
    }

    private void ResetK20Binding_Click(object sender, RoutedEventArgs args)
    {
        if (IsEditingK20Pad && Active.ActionFor(k20BindingIndex) is not null && SaveK20Binding(null))
            Report($"Назначение кнопки {k20BindingIndex + 1} сброшено.");
    }

    private bool SaveK20Binding(K20Action? assignment)
    {
        int index = k20BindingIndex;
        bool menuSlot = index >= K20Action.AssignmentCount;
        if (menuSlot && assignment?.Kind == K20ActionKind.QuickMenu)
            return false;
        var profile = Active;
        int first = menuSlot ? K20Action.AssignmentCount : 0;
        int count = menuSlot ? K20Action.QuickMenuSlots : K20Action.AssignmentCount;
        K20Action?[] bindings = Enumerable.Range(first, count).Select(profile.ActionFor).ToArray();
        bindings[index - first] = assignment;
        var updated = menuSlot ? profile with { QuickMenu = bindings } : profile with { K20Bindings = bindings };
        if (!Save(settings with { Profiles = settings.Profiles.Select(item => item.Id == profile.Id ? updated : item).ToArray() }))
            return false;

        RenderK20Binding();
        if (!WheelModeExists(SyncProfiles().Audio, k20WheelMode))
            k20WheelMode = 0;
        return true;
    }

    private void LearnK20Button_Click(object sender, RoutedEventArgs args)
    {
        learnK20Button = true;
        Report("Нажмите на K20 кнопку, которую хотите настроить.");
    }

    private async void HandleDirectReport(K20Report report)
    {
        if (closing)
            return;
        var selection = SyncProfiles();
        if (report.Direction != 0)
        {
            if (!selection.Audio.DialEnabled || selection.Audio.RadialMode)
                return;
            int index = K20Action.PadKeys + 2 * k20WheelMode + (report.Direction > 0 ? 1 : 0);
            int step = wheelSpeed.Step(report.Direction, selection.Audio.SlowStep, selection.Audio.Step,
                selection.Audio.DialSensitivity);
            var action = selection.Audio.ActionFor(index);
            if (action?.Kind is K20ActionKind.Louder or K20ActionKind.Quieter)
                await QueueWheelVolume(selection.Audio, action.Kind == K20ActionKind.Louder ? step : -step);
            else
                await PlayK20Action(action);
            return;
        }
        if (report.ButtonState is not uint buttons)
            return;

        uint newlyPressed = buttons & ~k20Buttons;
        k20Buttons = buttons;
        const uint wheelCenter = 1u << K20Action.PadKeys;
        uint pad = newlyPressed & (wheelCenter - 1);
        if (learnK20Button && pad != 0)
        {
            learnK20Button = false;
            SelectK20Binding(BitOperations.TrailingZeroCount(pad));
            Report($"Выбрана кнопка {k20BindingIndex + 1}.");
            return;
        }

        if (selection.Audio.DialEnabled && !selection.Audio.RadialMode)
            await HandleCenterAction(centerGesture.SetPressed((buttons & wheelCenter) != 0));

        while (pad != 0 && !closing)
        {
            int index = BitOperations.TrailingZeroCount(pad);
            pad &= pad - 1;
            await PlayK20Action(selection.Buttons.ActionFor(index));
        }
    }

    private void HandleK20Connection(bool connected)
    {
        LinkDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, connected ? "Accent" : "Muted");
        if (connected)
            return;
        lastHardware = null;
        K20HardwareStatus.Text = "Ожидаю подключения K20.";
        k20Buttons = 0;
        centerGesture.Reset();
        centerTimer.Stop();
        wheelSpeed.Reset();
        guide?.Dismiss();
        quickMenu?.Hide();
    }

    private async Task HandleCenterAction(K20CenterAction action)
    {
        if (closing)
            return;

        if (centerGesture.NeedsTicks)
            centerTimer.Start();
        else
            centerTimer.Stop();

        switch (action)
        {
            case K20CenterAction.Single:
                AdvanceWheelMode();
                break;
            case K20CenterAction.Double:
                await ToggleMute();
                break;
            case K20CenterAction.ShowGuide:
                guide?.Present(SyncProfiles(), k20WheelMode, timed: false);
                break;
            case K20CenterAction.HideGuide:
                guide?.Dismiss();
                break;
        }
    }

    private static bool WheelModeExists(Profile profile, int mode) =>
        mode == 0 || profile.ActionFor(K20Action.PadKeys + 2 * mode) is { Kind: not K20ActionKind.None }
            || profile.ActionFor(K20Action.PadKeys + 2 * mode + 1) is { Kind: not K20ActionKind.None };

    private void AdvanceWheelMode()
    {
        var selection = SyncProfiles();
        int next = (k20WheelMode + 1) % 3;
        while (!WheelModeExists(selection.Audio, next))
            next = (next + 1) % 3;

        if (next == k20WheelMode)
            HandleDial(DialAction.NextProfile);
        else
        {
            wheelSpeed.Reset();
            k20WheelMode = next;
            Report($"Колесо K20 · режим {next + 1}");
            if (guide?.IsVisible == true)
                guide.Populate(selection, next);
        }
    }

    private async Task PlayK20Action(K20Action? action)
    {
        if (action is null)
            return;

        switch (action.Kind)
        {
            case K20ActionKind.None:
                break;
            case K20ActionKind.Louder:
                await Adjust(1);
                break;
            case K20ActionKind.Quieter:
                await Adjust(-1);
                break;
            case K20ActionKind.NextProfile:
                HandleDial(DialAction.NextProfile);
                break;
            case K20ActionKind.ToggleMute:
                await ToggleMute();
                break;
            case K20ActionKind.ShowWindow:
                ShowFromTray();
                break;
            case K20ActionKind.ShowGuide:
                guide?.Present(SyncProfiles(), k20WheelMode, timed: true);
                break;
            case K20ActionKind.QuickMenu:
                PresentQuickMenu();
                break;
            case K20ActionKind.Key:
                if (!K20WindowsActions.SendKeys(Hotkey.Parse(action.Value, global: false)))
                    Report("Windows не приняла назначенное сочетание.");
                break;
            case K20ActionKind.Launch:
                try
                {
                    if (!File.Exists(action.Value))
                        throw new FileNotFoundException();
                    using var launched = Process.Start(new ProcessStartInfo(action.Value) { UseShellExecute = true });
                }
                catch (Exception error) when (error is FileNotFoundException or Win32Exception)
                {
                    Report("Не удалось открыть приложение из назначения K20.");
                }
                break;
            default:
                try
                {
                    if (!K20WindowsActions.SendMouseOrMedia(action))
                        Report("Windows не приняла назначение K20.");
                }
                catch (Win32Exception)
                {
                    Report("Windows не смогла выполнить назначение K20.");
                }
                break;
        }
    }

    private async void HandleDial(DialAction action)
    {
        switch (action)
        {
            case DialAction.Louder:
                await Adjust(1);
                break;
            case DialAction.Quieter:
                await Adjust(-1);
                break;
            case DialAction.ShowWindow:
                ShowFromTray();
                break;
            case DialAction.NextProfile:
                int current = Array.FindIndex(settings.Profiles, item => item.Id == settings.ActiveId);
                await SelectProfile(settings.Profiles[(current + 1) % settings.Profiles.Length].Id, show: true);
                break;
        }
    }

    private async Task SelectProfile(Guid id, bool show)
    {
        if (id != settings.ActiveId)
        {
            if (!Save(settings with { ActiveId = id }))
            {
                RenderSettings();
                return;
            }
            ExactVolume.Clear();
            k20WheelMode = 0;
            ResetVolumeReading();
            RenderSettings();
            Report($"Выбрано приложение «{Active.Name}».");
        }
        await RunAudio(AudioMixer.Read, show);
    }

    private void ResetVolumeReading()
    {
        lastVolume = null;
        k20Feedback.Clear();
        UpdateK20Request();
        VolumeBar.Value = 0;
        VolumeValue.Text = "—";
        AudioStatus.Text = "Поиск аудиосеанса…";
        MuteButton.IsEnabled = false;
        overlay.Dismiss();
    }

    private async void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!rendering && ProfilesList.SelectedValue is Guid id)
            await SelectProfile(id, show: false);
    }

    private async void AddProfile_Click(object sender, RoutedEventArgs args)
    {
        string? executable = PickExecutable();
        if (executable is null)
            return;
        var profile = new Profile(Guid.NewGuid(), Path.GetFileNameWithoutExtension(executable),
            executable, 5, "#A7E9DA");
        if (Save(settings with { Profiles = [.. settings.Profiles, profile], ActiveId = profile.Id }))
        {
            ExactVolume.Clear();
            k20WheelMode = 0;
            ResetVolumeReading();
            RenderSettings();
            Report("Профиль добавлен.");
            await RefreshAudio();
        }
    }

    private string? PickExecutable()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Выберите исполняемый файл приложения",
            Filter = "Приложения Windows (*.exe)|*.exe",
            CheckFileExists = true
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void BrowseExecutable_Click(object sender, RoutedEventArgs args)
    {
        if (PickExecutable() is string path)
            Executable.Text = path;
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs args)
    {
        if (settings.Profiles.Length == 1 || MessageBox.Show(this, $"Удалить профиль «{Active.Name}»?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var remaining = settings.Profiles.Where(item => item.Id != Active.Id).ToArray();
        var preferences = settings.K20;
        if (preferences?.PinnedAudioId == Active.Id)
            preferences = preferences with { PinnedAudioId = null };
        if (Save(settings with { Profiles = remaining, ActiveId = remaining[0].Id, K20 = preferences }))
        {
            ExactVolume.Clear();
            k20WheelMode = 0;
            ResetVolumeReading();
            RenderSettings();
            Report("Профиль удалён.");
            await RefreshAudio();
        }
    }

    private async void SaveProfile_Click(object sender, RoutedEventArgs args)
    {
        string name = ProfileName.Text.Trim();
        string executable = Executable.Text.Trim().Trim('"');
        if (name.Length == 0 || !Profile.IsExecutable(executable) ||
            !int.TryParse(Step.Text, out int step) || step is < 1 or > 100)
        {
            Report("Заполните название, укажите файл .exe и задайте шаг от 1 до 100.");
            return;
        }

        int slow = Active.SlowStep;
        if (directInputStop is not null && (!int.TryParse(SlowStep.Text, out slow) || slow is < 1 or > 100))
        {
            Report("Укажите медленный шаг от 1 до 100.");
            return;
        }

        var profile = Active with { Name = name, Executable = executable, Step = step, SlowStep = slow,
            Color = ColorValue.Text, DialEnabled = DialMode.SelectedIndex != 2, RadialMode = DialMode.SelectedIndex == 1,
            DialSensitivity = DialSensitivity.SelectedItem is int sensitivity ? sensitivity : 3 };
        var profiles = settings.Profiles.Select(item => item.Id == profile.Id ? profile : item).ToArray();
        if (Save(settings with { Profiles = profiles }))
        {
            ResetVolumeReading();
            RenderSettings();
            Report("Профиль сохранён.");
            await RefreshAudio();
        }
    }

    private void ChooseColor_Click(object sender, RoutedEventArgs args)
    {
        using var picker = new Forms.ColorDialog { Color = ColorTranslator.FromHtml(ColorValue.Text), FullOpen = true };
        if (picker.ShowDialog() == Forms.DialogResult.OK)
            UpdateColor($"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
    }

    private void Preview_Click(object sender, RoutedEventArgs args)
    {
        int previewLevel = lastVolume?.Maximum ?? 65;
        overlay.Present(ProfileName.Text.Trim(), ColorValue.Text, $"{previewLevel}%", previewLevel);
    }

    private void ShowOverlay_Changed(object sender, RoutedEventArgs args)
    {
        if (rendering)
            return;
        if (!Save(settings with { ShowOverlay = ShowOverlay.IsChecked == true }))
            RenderSettings();
        else if (!settings.ShowOverlay)
            overlay.Dismiss();
    }

    private async void Increase_Click(object sender, RoutedEventArgs args) => await Adjust(1);
    private async void Decrease_Click(object sender, RoutedEventArgs args) => await Adjust(-1);

    private async void SetVolume_Click(object sender, RoutedEventArgs args)
    {
        if (!int.TryParse(ExactVolume.Text, out int percent) || percent is < 0 or > 100)
        {
            Report("Укажите громкость от 0 до 100%.");
            return;
        }
        await RunAudio(path => AudioMixer.Set(path, percent), show: true);
    }

    private void SaveHotkeys_Click(object sender, RoutedEventArgs args)
    {
        var keys = new KeyBindings(LouderKey.Text.Trim(), QuieterKey.Text.Trim(), NextKey.Text.Trim());
        try
        {
            hotkeys?.Apply(keys);
            if (Save(settings with { Keys = keys }))
                Report("Горячие клавиши сохранены.");
            else
                hotkeys?.Apply(settings.Keys);
        }
        catch (Exception exception) when (exception is FormatException or Win32Exception)
        {
            Report(exception.Message);
        }
        UpdateHotkeyStatus();
    }

    private void UpdateHotkeyStatus() => HotkeyStatus.Text = hotkeys?.IsRegistered == true
        ? "Горячие клавиши действуют по всей Windows."
        : "Горячие клавиши не подключены.";

    internal void StartInTray()
    {
        new WindowInteropHelper(this).EnsureHandle();
        tray.Visible = true;
    }

    private static void EnableDarkWindowFrame(Window window)
    {
        if (SystemParameters.HighContrast)
            return;
        const int useImmersiveDarkMode = 20;
        const int captionColor = 35;
        const int textColor = 36;
        var handle = new WindowInteropHelper(window).Handle;
        int dark = 1;
        int caption = 0x251F1B;
        int text = 0xF4F0EC;
        DwmSetWindowAttribute(handle, useImmersiveDarkMode, in dark, sizeof(int));
        DwmSetWindowAttribute(handle, captionColor, in caption, sizeof(int));
        DwmSetWindowAttribute(handle, textColor, in text, sizeof(int));
    }

    partial void AttachBrandMark();

    private void About_Click(object sender, RoutedEventArgs args) => ShowAbout(new AboutDialog());

    private void ShowAbout(AboutDialog dialog)
    {
        dialog.Owner = this;
        dialog.Icon = Icon;
        dialog.SourceInitialized += (_, _) => EnableDarkWindowFrame(dialog);
        dialog.ShowDialog();
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, in int value, int size);

    private static Icon? LoadTrayIcon()
    {
        try
        {
            using var stream = System.Windows.Application.GetResourceStream(BrandIcon)?.Stream;
            return stream is null ? null : new Icon(stream, 32, 32);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static BitmapFrame? LoadWindowIcon()
    {
        try
        {
            using var stream = System.Windows.Application.GetResourceStream(BrandIcon)?.Stream;
            return stream is null ? null : BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private void ShowQuickMenu_Click(object sender, RoutedEventArgs args) => PresentQuickMenu();

    private void PresentQuickMenu()
    {
        quickMenu ??= new K20QuickMenu();
        quickMenu.Present(SyncProfiles().Buttons, PlayK20Action);
    }

    private void Diagnostics_Click(object sender, RoutedEventArgs args)
    {
        string details = lastHardware is { } device
            ? $"Keydial Mini K20 подключён по USB.\nПрошивка {device.Firmware ?? "не прочитана"}.\n{K20HardwareStatus.Text}\n"
                + (device.RadialMode is true ? "Windows Radial включён." : device.RadialMode is false
                    ? "Устройство в режиме настраиваемого колеса." : "Команда режима колеса не подтверждена.")
            : StatusLine.Text;
        MessageBox.Show(this, details, "Диагностика K20", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ExportSettings_Click(object sender, RoutedEventArgs args)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Резервная копия пульта (*.json)|*.json",
            FileName = "huion-k20-backup.json"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            settings.Save(dialog.FileName);
            Report("Резервная копия сохранена.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Report("Windows не смогла сохранить резервную копию.");
        }
    }

    private async void ImportSettings_Click(object sender, RoutedEventArgs args)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Резервная копия пульта (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        Settings imported;
        try
        {
            imported = Settings.Load(dialog.FileName);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or FormatException or System.Text.Json.JsonException)
        {
            Report("Не удалось прочитать резервную копию пульта.");
            return;
        }

        if (MessageBox.Show(this, $"Заменить текущие настройки? В резервной копии профилей — {imported.Profiles.Length}.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        string? previousShortcut = settings.K20?.WindowShortcut;
        if (!TryApplyWindowShortcut(imported.K20?.WindowShortcut))
            return;
        if (Save(imported))
        {
            k20WheelMode = 0;
            wheelSpeed.Reset();
            ResetVolumeReading();
            RenderSettings();
            Report("Настройки восстановлены из копии.");
            await RefreshAudio();
        }
        else
            TryApplyWindowShortcut(previousShortcut);
    }

    private bool TryApplyWindowShortcut(string? shortcut)
    {
        try
        {
            hotkeys?.ApplyWindowShortcut(shortcut);
            return true;
        }
        catch (Exception error) when (error is FormatException or Win32Exception)
        {
            Report(error.Message);
            return false;
        }
    }

    private void SaveWindowShortcut_Click(object sender, RoutedEventArgs args)
    {
        var preferences = settings.K20 ?? K20Preferences.Default;
        string input = WindowShortcut.Text.Trim();
        if (!TryApplyWindowShortcut(input))
            return;
        if (Save(settings with { K20 = preferences with { WindowShortcut = input.Length == 0 ? null : input } }))
            Report(input.Length == 0 ? "Клавиша открытия отключена." : "Клавиша открытия сохранена.");
        else
            TryApplyWindowShortcut(preferences.WindowShortcut);
    }

    private void RestoreK20_Click(object sender, RoutedEventArgs args)
    {
        var profile = Active;
        if (MessageBox.Show(this, $"Сбросить назначения K20 в профиле «{profile.Name}», яркость и время сна?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var original = profile with { K20Bindings = null, QuickMenu = null, DialEnabled = true, DialSensitivity = 3, RadialMode = false };
        var hardware = settings.K20 ?? K20Preferences.Default;
        if (Save(settings with { K20 = hardware with { Brightness = 3, SleepOption = 2 },
                Profiles = settings.Profiles.Select(item => item.Id == profile.Id ? original : item).ToArray() }))
        {
            k20WheelMode = 0;
            wheelSpeed.Reset();
            k20Feedback.Clear();
            RenderSettings();
            Report("Настройки K20 сброшены.");
        }
    }

    private void ToggleStartup_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            TrayStartup.SetEnabled(!TrayStartup.IsEnabled());
            RefreshStartupButton();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            Report("Не удалось изменить автозапуск.");
        }
    }

    private void RefreshStartupButton()
    {
        try
        {
            StartupButton.Content = TrayStartup.IsEnabled() ? "Автозапуск включён" : "Автозапуск выключен";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            StartupButton.IsEnabled = false;
        }
    }

    private void UpdateStartupItem(Forms.ToolStripMenuItem item)
    {
        try
        {
            item.Checked = TrayStartup.IsEnabled();
            item.Enabled = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            item.Enabled = false;
        }
    }

    private void ToggleStartup(Forms.ToolStripMenuItem item)
    {
        try
        {
            TrayStartup.SetEnabled(!item.Checked);
            UpdateStartupItem(item);
            RefreshStartupButton();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            tray.ShowBalloonTip(3000, Title, "Не удалось изменить автозапуск.", Forms.ToolTipIcon.Warning);
        }
    }

    private void HideToTray_Click(object sender, RoutedEventArgs args)
    {
        tray.Visible = true;
        Hide();
    }

    internal void ShowFromTray()
    {
        if (closing)
            return;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        tray.Visible = directInputStop is not null;
    }

    private void ShutDown()
    {
        closing = true;
        k20IdleTimer.Stop();
        centerTimer.Stop();
        guide?.Close();
        quickMenu?.ShutDown();
        directInputStop?.Cancel();
        refreshTimer.Stop();
        overlay.Close();
        hotkeys?.Dispose();
        var menu = tray.ContextMenuStrip;
        tray.Dispose();
        menu?.Dispose();
        trayIcon?.Dispose();
    }
}
