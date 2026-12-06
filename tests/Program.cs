using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HuionVolume;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--silent-audio"])
        {
            using var sound = StartSilentAudio();
            Console.WriteLine("ready");
            Console.ReadLine();
            sound.Stop();
            return 0;
        }

        string artifacts = Path.GetFullPath(args.Single());
        Directory.CreateDirectory(artifacts);
        TestSettings(artifacts);
        TestHotkeys();
        TestK20(artifacts);
        TestGesturesAndProfiles(artifacts);
        TestWheelVolumeSteps();
        TestK20Controls(artifacts);
        TestWindow(artifacts);
        Task.Run(() => TestAudio(artifacts)).GetAwaiter().GetResult();
        return 0;
    }

    private static void TestSettings(string artifacts)
    {
        var settings = Settings.Default();
        var opera = settings.Profiles.Single();
        Require(opera.Name == "Opera GX" && Profile.IsExecutable(opera.Executable), "Стартовый профиль Opera GX");

        var custom = new Profile(Guid.NewGuid(), "Другой проигрыватель", "player.exe", 7, "#4242BD");
        var configured = settings with { Profiles = [opera, custom], ActiveId = custom.Id, ShowOverlay = false };
        string path = Path.Combine(artifacts, "test-settings.json");
        configured.Save(path);
        configured = configured with { ShowOverlay = true, Keys = new("Ctrl+Alt+W", "Ctrl+Alt+Q", "Ctrl+Alt+E") };
        configured.Save(path);
        var reloaded = Settings.Load(path);
        Require(reloaded.Profiles.SequenceEqual(configured.Profiles) && reloaded.ActiveId == custom.Id
            && reloaded.ShowOverlay && reloaded.Keys == configured.Keys, "Профили, цвет, шаг и клавиши после сохранения");
        Require(AudioMixer.Matches(@"D:\Opera\opera.exe", @"d:\opera\opera.exe") &&
            !AudioMixer.Matches(@"D:\Opera\opera.exe", @"D:\Different\opera.exe") &&
            !AudioMixer.Matches("opera.exe", @"D:\Opera\operagx.exe"), "Точное сопоставление процессов");
        Require(string.Equals(AudioMixer.ReadExecutable(Environment.ProcessId), Environment.ProcessPath,
            StringComparison.OrdinalIgnoreCase), "Получен полный путь исполняемого файла процесса");
        Require(AudioMixer.ReadExecutable(0) is null, "Недоступный процесс не мешает чтению остальных аудиосеансов");
        Console.WriteLine($"Стартовый профиль: {opera.Executable}");
    }

    private static void TestHotkeys()
    {
        string? recorded = Hotkey.FormatRecorded(Key.S, ModifierKeys.Control | ModifierKeys.Shift);
        Require(recorded == "Ctrl+Shift+S" && Hotkey.Parse(recorded, global: false) == new Hotkey(6, 0x53),
            "Записанное сочетание воспроизводится с теми же модификаторами и клавишей");
        var threeModifiers = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;
        string? recordedMinus = Hotkey.FormatRecorded(Key.OemMinus, threeModifiers);
        Require(Hotkey.FormatModifiers(threeModifiers) == "Ctrl+Alt+Shift+" &&
            Hotkey.FormatRecorded(Key.S, threeModifiers) == "Ctrl+Alt+Shift+S" &&
            recordedMinus == "Ctrl+Alt+Shift+OemMinus" && Hotkey.Display(recordedMinus) == "Ctrl+Alt+Shift+−" &&
            Hotkey.Parse(recordedMinus, global: false) == new Hotkey(7, 0xBD),
            "Три модификатора видны при записи и сохраняются с обычной клавишей или минусом");
        Require(Hotkey.FormatRecorded(Key.LeftCtrl, ModifierKeys.Control) is null &&
            Hotkey.FormatRecorded(Key.F6, ModifierKeys.None) == "F6" &&
            Hotkey.Parse(Hotkey.FormatRecorded(Key.D3, ModifierKeys.None), global: false).VirtualKey == 0x33 &&
            Hotkey.Parse(Hotkey.FormatRecorded(Key.NumPad3, ModifierKeys.None), global: false).VirtualKey == 0x63,
            "Запись различает цифры двух рядов, поддерживает одиночную клавишу и ждёт основной клавиши после Ctrl");
        var input = new HwndSourceParameters("HuionVolume.Checks.hotkeys") { ParentWindow = new IntPtr(-3) };
        using var source = new HwndSource(input);
        DialAction? handled = null;
        using var hotkeys = new GlobalHotkeys(source, action => handled = action);
        hotkeys.Attach();
        var bindings = new KeyBindings("Ctrl+Alt+Shift+F2", "Ctrl+Alt+Shift+F3", "Ctrl+Alt+Shift+F4");
        Require(GlobalHotkeys.ParseBindings(KeyBindings.Default).Count == 3, "Штатные сочетания корректны");
        hotkeys.Apply(bindings);
        Require(hotkeys.IsRegistered, "Windows зарегистрировала все штатные клавиши");

        var sameKey = bindings with { Down = bindings.Up };
        try
        {
            hotkeys.Apply(sameKey);
            throw new InvalidOperationException("Ожидался отказ при повторе сочетания.");
        }
        catch (FormatException)
        {
            Require(hotkeys.IsRegistered, "Ошибочный ввод сохраняет предыдущие клавиши");
        }

        using var otherSource = new HwndSource(new HwndSourceParameters("HuionVolume.Checks.conflict") { ParentWindow = new IntPtr(-3) });
        using var other = new GlobalHotkeys(otherSource, _ => { });
        var occupied = new KeyBindings("Ctrl+Alt+Shift+F8", "Ctrl+Alt+Shift+F9", "Ctrl+Alt+Shift+F10");
        other.Attach();
        other.Apply(occupied);
        try
        {
            hotkeys.Apply(bindings with { Down = occupied.Down });
            throw new InvalidOperationException("Ожидался отказ при занятом сочетании.");
        }
        catch (Win32Exception)
        {
            Require(hotkeys.IsRegistered, "После конфликта восстановлены предыдущие клавиши");
        }

        var louder = Hotkey.Parse(bindings.Up);
        SendMessage(source.Handle, 0x0312, new IntPtr((int)DialAction.Louder),
            new IntPtr((long)((louder.VirtualKey << 16) | louder.Modifiers)));
        Require(handled == DialAction.Louder, "Оконное сообщение горячей клавиши вызывает нужное действие");
        hotkeys.ApplyWindowShortcut("Ctrl+Alt+Shift+F5");
        var show = Hotkey.Parse("Ctrl+Alt+Shift+F5");
        SendMessage(source.Handle, 0x0312, new IntPtr((int)DialAction.ShowWindow),
            new IntPtr((long)((show.VirtualKey << 16) | show.Modifiers)));
        Require(handled == DialAction.ShowWindow, "Отдельная глобальная клавиша открывает прямую сборку");
    }

    private static void TestK20(string artifacts)
    {
        byte[] report = new byte[K20Report.Length];
        report[0] = 8;
        report[1] = 0xF1;
        report[5] = 1;
        Require(K20Report.Decode(report) is { Direction: 1, ButtonState: null }, "Поворот K20 вправо из USB-отчёта");
        report[5] = 2;
        Require(K20Report.Decode(report) is { Direction: -1 }, "Поворот K20 влево из USB-отчёта");
        report[1] = 0xF0;
        report[5] = 0;
        report[6] = 4;
        Require(K20Report.Decode(report) is { Direction: 0, ButtonState: 0x40000 }, "Нажатие центра K20 из USB-отчёта");
        report[0] = 4;
        Require(K20Report.Decode(report) is null, "Посторонний HID-отчёт игнорируется");

        var clock = new CheckClock();
        var preferences = new K20Preferences(true, 1, null, 3);
        var feedback = new K20BrightnessFeedback(clock);
        Require(feedback.Level(preferences, 100) == 1, "При запуске сохранена яркость покоя");
        feedback.ShowVolume();
        Require(feedback.Level(preferences, 100) == 5, "На время светодиод показывает уровень громкости");
        clock.Advance(2500);
        feedback.ShowVolume();
        clock.Advance(2900);
        Require(feedback.Level(preferences, 60) == 3, "Отсчёт начинается заново при следующем повороте");
        clock.Advance(100);
        Require(feedback.Level(preferences, 60) == 1 && feedback.Remaining(preferences) == TimeSpan.Zero,
            "По истечении интервала светодиод возвращается к яркости покоя");
        feedback.ShowVolume();
        Require(feedback.Level(preferences with { FollowVolume = false }, 100) == 1,
            "При выключенной индикации сохраняется яркость покоя");

        var settings = Settings.Default();
        var profile = settings.Profiles.Single();
        K20Action?[] actions = Enumerable.Range(0, K20Action.AssignmentCount).Select(profile.ActionFor).ToArray();
        actions[3] = new(K20ActionKind.Key, "F6");
        var configured = settings with { Profiles = [profile with { K20Bindings = actions }], K20 = preferences };
        string path = Path.Combine(artifacts, "test-k20-settings.json");
        configured.Save(path);
        var restored = Settings.Load(path);
        Require(restored.K20 == preferences && restored.Profiles.Single().ActionFor(3) == actions[3],
            "Яркость покоя, время и назначения K20 сохраняются вместе с профилем");
        string json = File.ReadAllText(path);
        json = json.Replace(",\r\n    \"FeedbackSeconds\": 3", "").Replace(",\n    \"FeedbackSeconds\": 3", "");
        Require(!json.Contains("FeedbackSeconds", StringComparison.Ordinal), "Подготовлены настройки первой USB-сборки");
        File.WriteAllText(path, json);
        Require(Settings.Load(path).K20?.FeedbackSeconds == 3, "Ранние настройки получают задержку 3 секунды");
    }

    private static void TestGesturesAndProfiles(string artifacts)
    {
        var clock = new CheckClock();
        var center = new K20CenterGesture(clock);
        Require(center.SetPressed(true) == K20CenterAction.None, "Нажатие центра ждёт жест");
        clock.Advance(60);
        center.SetPressed(false);
        clock.Advance(279);
        Require(center.Tick() == K20CenterAction.None, "Одиночное действие ждёт второй щелчок");
        clock.Advance(1);
        Require(center.Tick() == K20CenterAction.Single, "Одиночный щелчок сохранён");

        center.SetPressed(true);
        clock.Advance(50);
        center.SetPressed(false);
        clock.Advance(100);
        center.SetPressed(true);
        clock.Advance(60);
        Require(center.SetPressed(false) == K20CenterAction.Double && !center.NeedsTicks,
            "Двойное нажатие подавляет одиночное действие и вызывает mute");

        center.SetPressed(true);
        clock.Advance(520);
        Require(center.Tick() == K20CenterAction.ShowGuide, "Удержание открывает схему");
        Require(center.Tick() == K20CenterAction.None && center.SetPressed(false) == K20CenterAction.HideGuide,
            "Отпускание скрывает схему и пропускает обычный щелчок");
        center.SetPressed(true);
        center.Reset();
        Require(!center.NeedsTicks && center.Tick() == K20CenterAction.None, "Отключение K20 отменяет незавершённый жест");

        var wheel = new K20WheelSpeed(clock);
        Require(wheel.Step(1, 1, 5) == 1, "Первое деление колеса точное");
        clock.Advance(240);
        Require(wheel.Step(1, 1, 5) == 1, "Медленное вращение использует малый шаг");
        clock.Advance(70);
        Require(wheel.Step(1, 1, 7) == 7, "Быстрое вращение использует заданный быстрый шаг");
        clock.Advance(30);
        Require(wheel.Step(-1, 2, 7) == 2, "Смена направления сбрасывает ускорение");

        var initial = Settings.Default();
        var opera = initial.Profiles.Single() with { SlowStep = 2 };
        var game = new Profile(Guid.NewGuid(), "Игра", @"D:\Games\game.exe", 10, "#66AAFF");
        var settings = initial with { Profiles = [opera, game], K20 = K20Preferences.Default };
        Require(K20Profiles.Resolve(settings, game.Executable, true) == new K20ProfileSelection(opera, opera),
            "Ручной выбор остаётся активным по умолчанию");
        settings = settings with { K20 = settings.K20 with { AutoProfiles = true } };
        Require(K20Profiles.Resolve(settings, @"d:\games\GAME.exe", true) == new K20ProfileSelection(game, game),
            "Автопрофиль распознаёт исполняемый файл активного окна");
        settings = settings with { K20 = settings.K20 with { PinnedAudioId = opera.Id } };
        Require(K20Profiles.Resolve(settings, game.Executable, true) == new K20ProfileSelection(game, opera),
            "Кнопки переключаются на игру, колесо остаётся закреплено за Opera");
        Require(K20Profiles.Resolve(settings, @"D:\Other\unknown.exe", true) == new K20ProfileSelection(opera, opera),
            "Для неизвестного окна используется выбранный профиль");
        string path = Path.Combine(artifacts, "test-gestures-settings.json");
        settings.Save(path);
        var reloaded = Settings.Load(path);
        Require(reloaded.K20 == settings.K20 && reloaded.Profiles[0].SlowStep == 2,
            "Закрепление, автопрофили и малый шаг сохраняются");

        var feedback = new K20BrightnessFeedback(clock);
        feedback.ShowVolume(muted: true);
        Require(feedback.Level(K20Preferences.Default, 80) == 0, "Mute кратко гасит светодиод");
        clock.Advance(650);
        Require(feedback.Level(K20Preferences.Default, 80) == 2, "После mute возвращается спокойная яркость");
    }

    private sealed class CheckClock : TimeProvider
    {
        private long timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => timestamp;
        internal void Advance(long milliseconds) => timestamp += milliseconds;
    }

    private static void TestWindow(string artifacts)
    {
        var app = new App();
        app.InitializeComponent();
        string settingsPath = Path.Combine(artifacts, "window-test-settings.json");
        var defaults = Settings.Default();
        var initialProfile = defaults.Profiles.Single();
        var bindings = Enumerable.Range(0, K20Action.AssignmentCount).Select(initialProfile.ActionFor).ToArray();
        bindings[1] = new K20Action(K20ActionKind.NextTrack, Label: "Следующий трек");
        bindings[5] = new K20Action(K20ActionKind.PreviousTrack);
        (defaults with { Profiles = [initialProfile with { K20Bindings = bindings }] }).Save(settingsPath);
        var window = new MainWindow(directK20: true, settingsPath: settingsPath);
        try
        {
            window.StartInTray();
            Require(!window.IsVisible && new WindowInteropHelper(window).Handle != IntPtr.Zero,
                "Автозапуск создаёт USB-ввод без открытия окна");
            Require(window.Icon is null or { Width: > 0, Height: > 0 }, "Окно поддерживает встроенный и штатный значок");
            using (var trayMenu = window.CreateTrayMenu(direct: true))
            {
                var entries = trayMenu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().ToArray();
                Require(entries.Select(item => item.Text).SequenceEqual(["Настройки", "Быстрое меню K20", "Профили", "Автозапуск", "Выход"])
                    && entries.All(item => item.Image is not null), "В меню остаются необходимые пункты с иконками");
                var volumeStrip = trayMenu.Items.OfType<System.Windows.Forms.ToolStripControlHost>().Single();
                var controls = volumeStrip.Control.Controls.OfType<System.Windows.Forms.TableLayoutPanel>().Single();
                var buttons = controls.Controls.OfType<System.Windows.Forms.Button>().ToArray();
                Require(buttons.Select(button => button.AccessibleName).SequenceEqual(["Тише", "Выключить звук", "Громче"])
                    && buttons.All(button => button.Image is not null && !button.Enabled),
                    "У кнопок громкости есть иконки и доступные названия, без аудиосеанса они заблокированы");
                trayMenu.PerformLayout();
                var menuSize = trayMenu.GetPreferredSize(System.Drawing.Size.Empty);
                trayMenu.Size = menuSize;
                using var preview = new System.Drawing.Bitmap(menuSize.Width, menuSize.Height);
                trayMenu.DrawToBitmap(preview, new System.Drawing.Rectangle(System.Drawing.Point.Empty, menuSize));
                using var header = new System.Drawing.Bitmap(volumeStrip.Width, volumeStrip.Height);
                volumeStrip.Control.PerformLayout();
                volumeStrip.Control.DrawToBitmap(header, new System.Drawing.Rectangle(System.Drawing.Point.Empty, header.Size));
                using (var overlay = System.Drawing.Graphics.FromImage(preview))
                    overlay.DrawImageUnscaled(header, volumeStrip.Bounds.Location);
                preview.Save(Path.Combine(artifacts, "tray-menu.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            var view = (FrameworkElement)window.Content;
            TextElement.SetForeground(view, (Brush)app.FindResource("Text"));
            var navigation = (System.Windows.Controls.ListBox)window.FindName("Navigation");
            var map = (K20AssignmentMap)window.FindName("K20DeviceMap");
            var padGrid = (System.Windows.Controls.Grid)map.FindName("Pads");
            var pads = padGrid.Children.OfType<System.Windows.Controls.Button>().ToArray();
            var faces = padGrid.Children.OfType<System.Windows.Controls.Border>().ToArray();
            var selected = (System.Windows.Controls.TextBlock)window.FindName("K20SelectedLabel");
            Require(pads.Length == K20Action.PadKeys && System.Windows.Controls.Grid.GetRowSpan(pads[15]) == 2
                && System.Windows.Controls.Grid.GetColumnSpan(pads[16]) == 2,
                "Схема рисует 18 кнопок и сохраняет форму двух длинных клавиш");
            for (int index = 0; index < pads.Length; index++)
            {
                pads[index].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                if (selected.Text != $"Кнопка {index + 1}")
                    throw new InvalidOperationException($"Не совпала область кнопки {index + 1}.");
            }
            Require(true, "Все 18 областей схемы выбирают своё назначение");
            var dial = (System.Windows.Controls.Button)map.FindName("Dial");
            dial.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var dialMode = (System.Windows.Controls.ComboBox)window.FindName("K20EditorMode");
            var dialRight = (System.Windows.Controls.RadioButton)window.FindName("K20WheelRight");
            dialRight.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var action = (System.Windows.Controls.ComboBox)window.FindName("K20BindingAction");
            Require(selected.Text == "Колесо" && dialRight.IsChecked == true
                && action.SelectedValue is K20ActionKind.Louder, "Правая стрелка колеса выбирает правое направление");
            dialMode.SelectedIndex = 2;
            Require(dialMode.SelectedIndex == 2 && dialRight.IsChecked == true
                && action.SelectedValue is K20ActionKind.None, "Смена режима колеса сохраняет направление");
            var quick = (System.Windows.Controls.Primitives.UniformGrid)window.FindName("K20QuickTargets");
            var sixth = (System.Windows.Controls.RadioButton)quick.Children[5];
            sixth.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(quick.Visibility == Visibility.Visible && sixth.IsChecked == true
                && selected.Text == "Быстрое меню · 6", "Визуальный выбор открывает нужный пункт быстрого меню");
            pads[5].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(Equals(faces[1].Background, faces[5].Background) && !Equals(faces[1].Background, faces[0].Background)
                && !Equals(pads[1].BorderBrush, pads[5].BorderBrush),
                "Все назначенные клавиши выделены заливкой, а выбранная дополнительно отмечена контуром");
            pads[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var reset = (System.Windows.Controls.Button)window.FindName("K20ResetBinding");
            var label = (System.Windows.Controls.TextBox)window.FindName("K20BindingLabel");
            Require(reset.IsEnabled && label.Text == "Следующий трек", "Сброс доступен для сохранённого назначения");
            reset.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var afterReset = Settings.Load(settingsPath).Profiles.Single();
            Require(afterReset.ActionFor(1) is null && afterReset.ActionFor(5) == bindings[5]
                && afterReset.ActionFor(K20Action.PadKeys) == bindings[K20Action.PadKeys]
                && afterReset.ActionFor(K20Action.PadKeys + 1) == bindings[K20Action.PadKeys + 1]
                && action.SelectedValue is K20ActionKind.None && label.Text.Length == 0 && !reset.IsEnabled
                && Equals(faces[1].Background, faces[0].Background),
                "Сброс очищает действие, подпись и цвет только выбранной клавиши и сохраняется на диск");
            action.SelectedValue = K20ActionKind.NextTrack;
            ((System.Windows.Controls.Button)window.FindName("K20SaveBinding"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(reset.IsEnabled && Equals(faces[1].Background, faces[5].Background),
                "Новое назначение сразу возвращает цвет и возможность сброса");
            pads[5].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            navigation.SelectedIndex = 1;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            action.SelectedValue = K20ActionKind.Key;
            var shortcut = (System.Windows.Controls.Button)window.FindName("K20BindingShortcut");
            var bindingValue = (System.Windows.Controls.TextBox)window.FindName("K20BindingValue");
            Require(shortcut.Visibility == Visibility.Visible && bindingValue.Visibility == Visibility.Collapsed && !bindingValue.IsEnabled,
                "Назначение клавиш использует запись, поле обычного текста скрыто");
            var keyboardSource = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
            var f6 = new KeyEventArgs(Keyboard.PrimaryDevice, keyboardSource, 0, Key.F6)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            shortcut.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            shortcut.RaiseEvent(f6);
            Require(f6.Handled && Equals(shortcut.Content, "F6"), "Клавиша записывается сразу по нажатию");
            var f7 = new KeyEventArgs(Keyboard.PrimaryDevice, keyboardSource, 0, Key.F7)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            shortcut.RaiseEvent(f7);
            Require(!f7.Handled && Equals(shortcut.Content, "F6"), "После записи следующая клавиша не меняет сочетание");
            action.SelectedValue = K20ActionKind.Launch;
            Require(shortcut.Visibility == Visibility.Collapsed && bindingValue.Visibility == Visibility.Visible && bindingValue.IsEnabled,
                "Для запуска приложения путь по-прежнему можно ввести в поле");
            pads[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            pads[5].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            navigation.SelectedIndex = 0;
            string[] pages = ["VolumePage", "AssignmentsPage", "DevicePage", "SettingsPage"];
            string[] files = ["direct-window.png", "assignments-window.png", "device-window.png", "settings-window.png"];
            var views = pages.Select(name => (FrameworkElement)window.FindName(name)).ToArray();
            Require(navigation.SelectedIndex == 0 && navigation.Items.Count == pages.Length,
                "Главное окно открывается на громкости и содержит четыре раздела");
            for (int section = 0; section < pages.Length; section++)
            {
                navigation.SelectedIndex = section;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                Require(views[section].Visibility == Visibility.Visible &&
                    views.Count(page => page.Visibility == Visibility.Visible) == 1,
                    $"Переключается раздел {(navigation.SelectedItem as System.Windows.Controls.ListBoxItem)?.Name}");
                if (section == 0)
                {
                    ((System.Windows.Controls.TextBlock)window.FindName("VolumeValue")).Text = "62%";
                    ((System.Windows.Controls.TextBlock)window.FindName("AudioStatus")).Text = "Громкость приложения в Windows";
                    ((System.Windows.Controls.ProgressBar)window.FindName("VolumeBar")).Value = 62;
                }
                CaptureWindowPage(view, new Size(854, 623), Path.Combine(artifacts, files[section]));
            }
            navigation.SelectedIndex = 0;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            CaptureWindowPage(view, new Size(674, 441), Path.Combine(artifacts, "compact-window.png"));
            Require(window.FindName("ProfilesList") is System.Windows.Controls.ComboBox { Items.Count: 1 },
                "Окно и начальный профиль отображаются");
            var about = new AboutDialog();
            try
            {
                var author = (System.Windows.Controls.TextBlock)about.FindName("AuthorSignature");
                var details = (System.Windows.Controls.Border)about.FindName("AboutDetails");
                var metadata = FileVersionInfo.GetVersionInfo(typeof(AboutDialog).Assembly.Location);
                Require(author.Text == "JagerTv08" && metadata.CompanyName == "JagerTv08" &&
                    metadata.LegalCopyright?.Contains("JagerTv08", StringComparison.Ordinal) == true,
                    "Имя автора совпадает в диалоге и метаданных сборки");
                Require(details.Visibility == Visibility.Collapsed, "В обычном окне отображаются сведения о программе");
                CaptureWindowPage((FrameworkElement)about.Content, new Size(354, 188), Path.Combine(artifacts, "about.png"));
            }
            finally
            {
                about.Close();
            }
            var guide = new K20Guide();
            try
            {
                guide.Populate(new K20ProfileSelection(initialProfile, initialProfile), 0);
                Require(guide.FindName("GuideKeys") is System.Windows.Controls.Grid { Children.Count: 18 },
                    "Схема отображает все 18 кнопок K20");
                var scheme = (FrameworkElement)guide.Content;
                var schemeSize = new Size(480, 390);
                scheme.Measure(schemeSize);
                scheme.Arrange(new Rect(schemeSize));
                scheme.UpdateLayout();
                var schemeImage = new RenderTargetBitmap(480, 390, 96, 96, PixelFormats.Pbgra32);
                schemeImage.Render(scheme);
                var schemeEncoder = new PngBitmapEncoder();
                schemeEncoder.Frames.Add(BitmapFrame.Create(schemeImage));
                using var schemeFile = File.Create(Path.Combine(artifacts, "key-guide.png"));
                schemeEncoder.Save(schemeFile);
            }
            finally
            {
                guide.Close();
            }
            var menu = new K20QuickMenu();
            try
            {
                var profile = Settings.Default().Profiles.Single() with
                {
                    QuickMenu = [new(K20ActionKind.Key, "Ctrl+S", "Сохранить"), null, null, null, null, null]
                };
                menu.UpdateSlots(profile);
                var slots = (System.Windows.Controls.Primitives.UniformGrid)menu.FindName("QuickSlots");
                Require(slots.Children.Count == K20Action.QuickMenuSlots
                    && slots.Children[0] is System.Windows.Controls.Button
                        { Content: System.Windows.Controls.TextBlock { Text: "Сохранить" }, IsEnabled: true }
                    && slots.Children[1] is System.Windows.Controls.Button { IsEnabled: false },
                    "Быстрое меню показывает подписи и пропускает неназначенные команды");
            }
            finally
            {
                menu.ShutDown();
            }
            var applicationVolume = window.FindName("ExactVolume") as System.Windows.Controls.TextBox;
            Require(applicationVolume is { IsEnabled: true }, "Поле точной громкости доступно");
            Require(window.FindName("FeedbackSeconds") is System.Windows.Controls.TextBox { Text: "3" },
                "Окно прямой сборки отображает задержку 3 секунды");
        }
        finally
        {
            window.Close();
            app.Shutdown();
        }
    }

    private static void CaptureWindowPage(FrameworkElement view, Size size, string path)
    {
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        var capture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        var snapshot = new DrawingVisual();
        using (var drawings = snapshot.RenderOpen())
            drawings.DrawRectangle(new VisualBrush(view)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            }, null, new Rect(size));
        capture.Render(snapshot);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(capture));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void TestK20Controls(string artifacts)
    {
        var defaults = Settings.Default();
        var original = defaults.Profiles.Single();
        Require(original.DialEnabled && original.DialSensitivity == 3 && !original.RadialMode,
            "Обычное колесо включено с прежней чувствительностью");

        var menu = new K20Action(K20ActionKind.DoubleClick, "Ctrl+Shift", "Выбрать");
        Require(menu.IsValid() && menu.MouseModifiers == 6 &&
            !(menu with { Value = "Alt+Alt" }).IsValid(), "Модификаторы мыши проверяются перед сохранением");
        Require(Hotkey.Parse("Win+D", global: false).Modifiers == 8, "Поддерживается модификатор Win");

        var customized = original with { DialSensitivity = 5, RadialMode = true, QuickMenu = [menu, null, null, null, null, null] };
        var settings = defaults with { Profiles = [customized] };
        string path = Path.Combine(artifacts, "k20-controls.json");
        settings.Save(path);
        var imported = Settings.Load(path).Profiles.Single();
        Require(imported.DialEnabled && imported.RadialMode && imported.DialSensitivity == 5 &&
            imported.ActionFor(K20Action.AssignmentCount) == menu, "Резервная копия сохраняет колесо, команду и подпись");
        Require(!(imported with { DialSensitivity = 0 }).IsValid() &&
            !(imported with { DialEnabled = false }).IsValid() &&
            !(imported with { QuickMenu = [new(K20ActionKind.QuickMenu), null, null, null, null, null] }).IsValid(),
            "Импорт отклоняет неверную чувствительность, режим и рекурсивное меню");
        Require(TrayStartup.Command(@"D:\Мой пульт\HuionVolume.Direct.exe")
            == "\"D:\\Мой пульт\\HuionVolume.Direct.exe\" --tray", "Путь с пробелами и кириллицей в команде автозапуска");
    }

    private static void TestWheelVolumeSteps()
    {
        var upper = new WheelVolumeSteps();
        upper.Add(5);
        upper.Add(-1);
        Require(VolumeResult.ToPercent(upper.Apply(0.99f)) == 99,
            "Смена направления на 100% сохраняет первое деление обратно");

        var lower = new WheelVolumeSteps();
        lower.Add(-5);
        lower.Add(1);
        Require(VolumeResult.ToPercent(lower.Apply(0.01f)) == 1,
            "Смена направления на 0% сохраняет первое деление обратно");

        var random = new Random(20);
        for (int run = 0; run < 150; run++)
        {
            var batch = new WheelVolumeSteps();
            var steps = Enumerable.Range(0, random.Next(1, 150)).Select(_ => random.Next(-18, 19)).ToArray();
            foreach (int step in steps)
                batch.Add(step);
            for (int initial = 0; initial <= 100; initial++)
            {
                int expected = steps.Aggregate(initial, (volume, step) => Math.Clamp(volume + step, 0, 100));
                if (Math.Abs(batch.Apply(initial / 100f) - expected / 100f) > 0.00001f)
                    throw new InvalidOperationException("Серия шагов отличается от последовательной регулировки.");
            }
        }
        Require(true, "Серии поворотов сохраняют порядок и обе границы для любого исходного уровня");
    }

    private static void TestAudio(string artifacts)
    {
        string host = Environment.ProcessPath!;
        string workerFolder = Path.Combine(artifacts, "audio-worker");
        Directory.CreateDirectory(workerFolder);
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
            File.Copy(file, Path.Combine(workerFolder, Path.GetFileName(file)), overwrite: true);
        string workerExe = Path.Combine(workerFolder, Path.GetFileName(host));
        var startInfo = new ProcessStartInfo(workerExe, "--silent-audio")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using var other = Process.Start(startInfo) ?? throw new InvalidOperationException("Не запущен контрольный аудиопроцесс.");
        using var localAudio = StartSilentAudio();
        try
        {
            Require(other.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()
                == "ready", "Отдельный контрольный процесс начал воспроизведение");
            int? unrelated = null;
            bool sessionFound = SpinWait.SpinUntil(() =>
            {
                unrelated = AudioMixer.Read(workerExe).Maximum;
                return unrelated.HasValue && AudioMixer.Read(host).Maximum.HasValue;
            }, TimeSpan.FromSeconds(8));

            Require(sessionFound, "Windows видит два разных сеанса тестовых приложений");
            var initialHost = AudioMixer.Read(host);
            var initialWorker = AudioMixer.Read(workerExe);
            var mute = new AudioMuteToggle();
            var isolatedMute = new AudioMuteToggle();
            if (initialHost.IsMuted)
                isolatedMute.Toggle(host);
            if (!initialWorker.IsMuted)
                isolatedMute.Toggle(workerExe);
            try
            {
                var ready = AudioMixer.Read(host);
                var muted = mute.Toggle(host);
                Require(muted.IsMuted && muted.Maximum == ready.Maximum && AudioMixer.Read(workerExe).IsMuted,
                    "Mute меняет только флаг звука целевого аудиосеанса");
                var restored = mute.Toggle(host);
                Require(!restored.IsMuted && restored.Maximum == ready.Maximum, "Повторный mute возвращает прежнюю громкость");

                string basename = Path.GetFileName(host);
                if (AudioMixer.Read(basename).Levels.Select(item => item.Executable)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2)
                {
                    Require(mute.Toggle(basename).IsMuted, "Можно заглушить оба сеанса одного приложения");
                    mute.Toggle(basename);
                    Require(!AudioMixer.Read(host).IsMuted && AudioMixer.Read(workerExe).IsMuted,
                        "Восстановление не включает сеанс, который уже был выключен");
                }
            }
            finally
            {
                if (AudioMixer.Read(host).IsMuted != initialHost.IsMuted)
                    isolatedMute.Toggle(host);
                if (AudioMixer.Read(workerExe).IsMuted != initialWorker.IsMuted)
                    isolatedMute.Toggle(workerExe);
            }
            var initial = AudioMixer.Read(host).Maximum!.Value;
            Require(AudioMixer.Set(host, 38).Maximum == 38, "Точное значение громкости применяется к целевому сеансу");
            Require(AudioMixer.Adjust(host, 7).Maximum == 45, "Изменение на заданный шаг");
            Require(AudioMixer.Adjust(host, -60).Maximum == 0, "Нижняя граница громкости");
            Require(AudioMixer.Adjust(host, 110).Maximum == 100, "Верхняя граница громкости");
            var batch = new WheelVolumeSteps();
            batch.Add(5);
            batch.Add(-1);
            Require(AudioMixer.Adjust(host, batch).Maximum == 99, "Серия применена одним запросом к аудиосеансу");
            Require(AudioMixer.Read(workerExe).Maximum == unrelated, "Громкость второго приложения не изменилась");
            AudioMixer.Set(host, initial);
            var absent = AudioMixer.Adjust("huion-volume-nonexistent.exe", 5);
            Require(absent.Levels.Count == 0, "При отсутствии аудиосеанса операция пропускается");
            var operaProfile = Settings.Default().Profiles.Single();
            var opera = AudioMixer.Read(operaProfile.Executable);
            Console.WriteLine($"Opera GX: аудиосеансов {opera.Levels.Count}, ошибок чтения {opera.Errors}.");
            if (Environment.GetEnvironmentVariable("HUION_VOLUME_TEST_OPERA") == "1"
                && opera.Levels is [var session])
            {
                int nudge = session.Level >= 0.5f ? -1 : 1;
                float expected = session.Level + nudge / 100f;
                try
                {
                    var changed = AudioMixer.Adjust(operaProfile.Executable, nudge);
                    Require(changed.Levels is [var adjusted] && Math.Abs(adjusted.Level - expected) < 0.0001f,
                        "Реальная Opera GX приняла изменение на 1 п. п.");
                    Require(AudioMixer.Read(workerExe).Maximum == unrelated,
                        "Изменение Opera GX не затронуло контрольный сеанс");
                }
                finally
                {
                    var current = AudioMixer.Read(operaProfile.Executable);
                    if (current.Levels is [var tested] && Math.Abs(tested.Level - expected) < 0.0001f)
                        AudioMixer.Adjust(operaProfile.Executable, -nudge);
                    var restored = AudioMixer.Read(operaProfile.Executable);
                    Require(restored.Levels is [var result] && Math.Abs(result.Level - session.Level) < 0.0001f,
                        "Исходная громкость Opera GX восстановлена");
                }
            }
        }
        finally
        {
            localAudio.Stop();
            if (!other.HasExited)
            {
                other.StandardInput.WriteLine();
                other.StandardInput.Close();
                Require(other.WaitForExit(5000), "Контрольный процесс завершился штатно");
            }
        }
    }

    private static SoundPlayer StartSilentAudio()
    {
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            const int sampleRate = 16000, bytes = sampleRate * sizeof(short);
            writer.Write("RIFF"u8);
            writer.Write(36 + bytes);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(sampleRate * sizeof(short));
            writer.Write((short)sizeof(short));
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(bytes);
            writer.Write(new byte[bytes]);
        }
        stream.Position = 0;
        var player = new SoundPlayer(stream);
        player.PlayLooping();
        return player;
    }

    private static void Require(bool passed, string name)
    {
        if (!passed)
            throw new InvalidOperationException(name);
        Console.WriteLine($"OK  {name}");
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
}
