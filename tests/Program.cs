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
        Task.Run(TestMicrophone).GetAwaiter().GetResult();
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
        Require(reloaded.K20?.PickerStyle is null, "Старые настройки открываются со стандартным оформлением меню");
        var pickerStyle = new K20PickerStyle("#D7E5F0", 73, 18, "#30706A");
        configured = configured with { K20 = K20Preferences.Default with { PickerStyle = pickerStyle } };
        configured.Save(path);
        Require(Settings.Load(path).K20?.PickerStyle == pickerStyle, "Общий стиль сохраняется отдельно от профилей");
        (configured with { K20 = configured.K20 with { PickerStyle = pickerStyle with { OpacityPercent = 180 } } }).Save(path);
        var repaired = Settings.Load(path);
        Require(repaired.K20?.PickerStyle is null && repaired.Profiles.SequenceEqual(configured.Profiles),
            "Некорректное оформление сбрасывается с сохранением профилей");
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

        var clockwise = Convert.FromHexString("5554F101010001000000000000F4");
        var counterclockwise = Convert.FromHexString("5554F101010002000000000000F5");
        Require(K20Report.DecodeBluetooth(clockwise) is { Direction: 1, ButtonState: null }
            && K20Report.DecodeBluetooth(counterclockwise) is { Direction: -1, ButtonState: null },
            "Прямой Bluetooth-ввод сохраняет направления USB-колеса");
        var centerPressed = Convert.FromHexString("5554E001010000040000000000E6");
        var centerReleased = Convert.FromHexString("5554E001010000000000000000E2");
        Require(K20Report.DecodeBluetooth(centerPressed) is { Direction: 0, ButtonState: 0x40000 }
            && K20Report.DecodeBluetooth(centerReleased) is { Direction: 0, ButtonState: 0 },
            "Прямой Bluetooth-ввод читает нажатие и отпускание центра");
        centerPressed[^1] ^= 1;
        Require(K20Report.DecodeBluetooth(centerPressed) is null
            && K20Report.DecodeBluetooth(clockwise.AsSpan(1)) is null
            && K20Report.DecodeBluetooth(Convert.FromHexString("5554E101010000000000000000E3")) is null,
            "Прямой Bluetooth-ввод игнорирует повреждённые и посторонние отчёты");

        Require(K20BluetoothGatt.DecodeBatteryStatus([6, 0xd1, 0x63, 90, 0, 0]) == 90
            && K20BluetoothGatt.DecodeBatteryStatus([6, 0xd1, 0x63, 0, 0, 0]) == 0
            && K20BluetoothGatt.DecodeBatteryStatus([6, 0xd1, 0x63, 100, 0, 0]) == 100,
            "Принимается процент заряда K20 от 0 до 100");
        Require(K20BluetoothGatt.DecodeBatteryStatus([6, 0xd1, 0x63, 255, 0, 0]) is null
            && K20BluetoothGatt.DecodeBatteryStatus([6, 0xd9, 0x63, 90, 0, 0]) is null
            && K20BluetoothGatt.DecodeBatteryStatus([6, 0xd1, 0x63, 90]) is null,
            "Посторонние и неверные BLE-значения заряда игнорируются");

        const string bluetoothK20 = @"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&02256c_PID&8251_REV&0001_001122334455&Col03";
        Require(K20BluetoothInput.IsK20(bluetoothK20), "Bluetooth-ввод определяет HID-коллекцию K20");
        Require(!K20BluetoothInput.IsK20(bluetoothK20.Replace("PID&8251", "PID&8252"))
            && !K20BluetoothInput.IsK20(@"\\?\HID#VID_256C&PID_0069&MI_00"),
            "Bluetooth-ввод игнорирует другие устройства и USB K20");
        Require(K20DirectInput.BluetoothModeLost(3, 3, 100, 101)
            && !K20DirectInput.BluetoothModeLost(3, 3, 100, null)
            && !K20DirectInput.BluetoothModeLost(3, 3, null, 101)
            && !K20DirectInput.BluetoothModeLost(3, 3, 100, 100),
            "Новая Bluetooth-сессия определяется даже при прежнем интерфейсе");
        Require(K20DirectInput.BluetoothModeLost(3, 4, 100, 100)
            && K20DirectInput.BluetoothModeLost(3, 4, null, null),
            "Штатная прокрутка K20 запускает повторное подключение независимо от отметки Windows");
        int remainder = 0;
        Require(K20BluetoothInput.WheelDetents(120, ref remainder) == -1
            && K20BluetoothInput.WheelDetents(-240, ref remainder) == 2 && remainder == 0,
            "Bluetooth-колесо приводит направление к USB и сохраняет число щелчков");
        Require(K20BluetoothInput.WheelDetents(-60, ref remainder) == 0
            && K20BluetoothInput.WheelDetents(30, ref remainder) == 0 && remainder == -30
            && K20BluetoothInput.WheelDetents(-90, ref remainder) == 1 && remainder == 0,
            "Дробные события Bluetooth-колеса накапливаются и учитывают смену направления");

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
        Require(center.SetPressed(false) == K20CenterAction.None && center.NeedsTicks,
            "Двойное нажатие ждёт третье");
        clock.Advance(280);
        Require(center.Tick() == K20CenterAction.Double && !center.NeedsTicks,
            "Два щелчка подавляют одиночное действие и вызывают mute");

        for (int click = 0; click < 3; click++)
        {
            center.SetPressed(true);
            clock.Advance(60);
            Require(center.SetPressed(false) == (click == 2 ? K20CenterAction.Triple : K20CenterAction.None),
                $"Тройное нажатие · отпускание {click + 1}");
            clock.Advance(80);
        }
        clock.Advance(280);
        Require(!center.NeedsTicks && center.Tick() == K20CenterAction.None,
            "Тройное нажатие открывает выбор без переключения режима и mute");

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
        const string player = @"C:\Audio\Player.exe";
        const string otherPlayer = @"D:\Other\Player.exe";
        var choices = K20Profiles.AudioChoices(settings, [player, otherPlayer, player.ToUpperInvariant(), game.Executable]);
        Require(choices.Length == 5 && choices.Count(choice => choice.Executable is not null) == 2,
            "Выбор звука объединяет профили и уникальные пути аудиосеансов");
        settings = settings with { K20 = settings.K20 with { PinnedAudioId = null, PinnedAudioExecutable = player } };
        var routed = K20Profiles.Resolve(settings, game.Executable, true);
        Require(routed.Buttons == game && routed.Audio.Executable == player
            && !AudioMixer.Matches(routed.Audio.Executable, otherPlayer)
            && routed.Audio.ActionFor(K20Action.PadKeys)?.Kind == K20ActionKind.Quieter,
            "Кнопки профиля сохраняются, а колесо управляет только выбранным путём");
        settings.Save(path);
        reloaded = Settings.Load(path);
        var savedChoices = K20Profiles.AudioChoices(reloaded, []);
        Require(K20Profiles.SelectedAudio(reloaded, savedChoices).Executable == player,
            "Выбранное приложение сохраняется после закрытия аудиосеанса");

        var tap = new K20Action(K20ActionKind.ShowGuide);
        var hold = new K20Action(K20ActionKind.MicrophoneMute);
        var tapBindings = new K20Action?[K20Action.AssignmentCount];
        var holdBindings = new K20Action?[K20Action.PadKeys];
        tapBindings[0] = tapBindings[1] = tap;
        holdBindings[0] = hold;
        var profile = opera with { K20Bindings = tapBindings, HeldBindings = holdBindings };
        var pad = new K20PadGestures(clock);
        Require(pad.Update(0, 2, profile).SequenceEqual([tap]) && !pad.NeedsTicks,
            "Кнопка без действия удержания реагирует сразу");
        Require(pad.Update(0, 1, profile).Count == 0 && pad.NeedsTicks, "Кнопка с удержанием ждёт развязку жеста");
        clock.Advance(140);
        Require(pad.Update(1, 0, game).SequenceEqual([tap]) && !pad.NeedsTicks,
            "Короткое нажатие выполняет действие исходного профиля при смене активного окна");
        pad.Update(0, 1, profile);
        clock.Advance(520);
        Require(pad.Tick().SequenceEqual([hold]) && pad.Tick().Count == 0 && pad.Update(1, 0, profile).Count == 0,
            "Удержание срабатывает один раз и подавляет короткое нажатие");
        pad.Update(0, 1, profile);
        clock.Advance(530);
        Require(pad.Update(1, 0, profile).SequenceEqual([hold]), "Задержка таймера не теряет удержание на отпускании");
        pad.Update(0, 1, profile);
        pad.Reset();
        Require(!pad.NeedsTicks && pad.Update(1, 0, profile).Count == 0,
            "Сброс отменяет незавершённое удержание кнопки K20");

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
        var app = new App(openMainWindow: false);
        app.InitializeComponent();
        string settingsPath = Path.Combine(artifacts, "window-test-settings.json");
        var defaults = Settings.Default();
        var initialProfile = defaults.Profiles.Single();
        var configuredTheme = new K20PickerStyle("#27365B", AccentColor: "#FFD078");
        var palette = new HuionTheme(configuredTheme);
        var bindings = Enumerable.Range(0, K20Action.AssignmentCount).Select(initialProfile.ActionFor).ToArray();
        bindings[1] = new K20Action(K20ActionKind.NextTrack, Label: "Следующий трек");
        bindings[5] = new K20Action(K20ActionKind.PreviousTrack);
        (defaults with
        {
            Profiles = [initialProfile with { K20Bindings = bindings }],
            K20 = K20Preferences.Default with { PickerStyle = configuredTheme }
        }).Save(settingsPath);
        var window = new MainWindow(directK20: true, settingsPath: settingsPath, connectHardware: false);
        try
        {
            window.StartInTray();
            Require(!window.IsVisible && new WindowInteropHelper(window).Handle != IntPtr.Zero,
                "Автозапуск создаёт дескриптор в трее без открытия окна");
            Require(window.Icon is null or { Width: > 0, Height: > 0 }, "Окно поддерживает встроенный и штатный значок");
            Require(window.Background is SolidColorBrush mainBrush && mainBrush.Color == palette.Canvas,
                "Сохранённый фон применяется к главному окну при запуске");
            using (var trayMenu = window.CreateTrayMenu(direct: true))
            {
                var entries = trayMenu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().ToArray();
                Require(entries.Select(item => item.Text).SequenceEqual(["Настройки", "Быстрое меню K20", "Профили", "Автозапуск", "Выход"])
                    && entries.All(item => item.Image is not null), "В меню остаются необходимые пункты с иконками");
                var volumeStrip = trayMenu.Items.OfType<System.Windows.Forms.ToolStripControlHost>().Single();
                if (!System.Windows.Forms.SystemInformation.HighContrast)
                    Require(trayMenu.BackColor.ToArgb() == System.Drawing.Color.FromArgb(palette.Canvas.R, palette.Canvas.G, palette.Canvas.B).ToArgb()
                        && volumeStrip.Control.BackColor.ToArgb() == System.Drawing.Color.FromArgb(palette.Control.R, palette.Control.G, palette.Control.B).ToArgb(),
                        "Меню трея и регулятор используют общую палитру");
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
            var holdOption = (System.Windows.Controls.RadioButton)window.FindName("K20PadHold");
            var tapOption = (System.Windows.Controls.RadioButton)window.FindName("K20PadTap");
            holdOption.IsChecked = true;
            holdOption.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            action.SelectedValue = K20ActionKind.MicrophoneMute;
            var mic = (System.Windows.Controls.ComboBox)window.FindName("K20Microphone");
            Require(mic.Visibility == Visibility.Visible && mic.SelectedValue is "",
                "Назначение микрофона показывает выбранное устройство Windows");
            ((System.Windows.Controls.Button)window.FindName("K20SaveBinding"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var both = Settings.Load(settingsPath).Profiles.Single();
            Require(both.HoldActionFor(5)?.Kind == K20ActionKind.MicrophoneMute && both.ActionFor(5) == bindings[5]
                && System.Windows.Automation.AutomationProperties.GetHelpText(pads[5]).Contains("удержание:"),
                "Редактор сохраняет удержание отдельно и показывает два назначения на схеме");
            tapOption.IsChecked = true;
            tapOption.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(action.SelectedValue is K20ActionKind.PreviousTrack, "Переключение обратно показывает действие нажатия");
            pads[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            pads[5].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            navigation.SelectedIndex = 0;
            var search = (System.Windows.Controls.TextBox)window.FindName("CommandSearch");
            var library = (System.Windows.Controls.Primitives.UniformGrid)window.FindName("CommandLibrary");
            search.Text = "микрофон";
            Require(library.Children.Count == 1 && ((FrameworkElement)library.Children[0]).Tag is K20ActionKind.MicrophoneMute,
                "Поиск по библиотеке находит команду микрофона");
            search.Clear();
            Require(library.Children.Count == Enum.GetValues<K20ActionKind>().Length - 1, "Доступны все команды библиотеки");
            window.ChooseCommand(3, K20ActionKind.Chain);
            Require(navigation.SelectedIndex == 1 && action.SelectedValue is K20ActionKind.Chain &&
                Settings.Load(settingsPath).Profiles.Single().ActionFor(3) is null, "Перенос команды выбирает клавишу и оставляет изменение черновиком");
            pads[5].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            map.ShowPressed(5);
            Require(faces[0].BorderThickness.Left == 3 && faces[2].BorderThickness.Left == 3 && faces[1].BorderThickness.Left == 1,
                "Подсветка учитывает одновременное нажатие разных клавиш");
            map.ShowPressed(0);
            Require(faces.All(f => f.BorderThickness.Left == 1) && Equals(faces[1].Background, faces[5].Background),
                "При отпускании возвращается цвет сохранённого назначения");
            navigation.SelectedIndex = 0;
            TestAudioPickerStyle(window, settingsPath, artifacts);
            TestAudioPickerRouting(window, settingsPath, artifacts);
            TestChannelSlider(window, settingsPath);
            TestK20Dialogs(defaults, artifacts);
            ((System.Windows.Controls.Button)window.FindName("PreviewProfileOverlay"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var volumeOverlay = Application.Current.Windows.OfType<VolumeOverlay>().Single();
            Require(volumeOverlay.FindName("OverlayBody") is System.Windows.Controls.Border { Background: SolidColorBrush volumeBrush }
                && volumeBrush.Color == palette.Panel
                && volumeOverlay.FindName("Level") is System.Windows.Controls.ProgressBar { Foreground: SolidColorBrush volumeAccent }
                && volumeAccent.Color == palette.Accent,
                "Подсказка громкости использует общий фон и общий акцент");
            var battery = (System.Windows.Controls.TextBlock)volumeOverlay.FindName("BatteryReading");
            Require(battery.Visibility == Visibility.Collapsed, "При неизвестном заряде ряд скрыт");
            volumeOverlay.Present("Opera GX", palette.Accent, "34%", 34, 90);
            volumeOverlay.UpdateLayout();
            Require(battery.Visibility == Visibility.Visible && battery.HorizontalAlignment == HorizontalAlignment.Right &&
                battery.Text == "Заряд K20 90%" &&
                ((System.Windows.Controls.TextBlock)volumeOverlay.FindName("Reading")).Text == "34%",
                "Во всплывающей шкале проценты громкости и заряда показаны отдельно");
            var overlayBody = (FrameworkElement)volumeOverlay.FindName("OverlayBody");
            CaptureWindowPage(overlayBody, new Size(overlayBody.ActualWidth, overlayBody.ActualHeight),
                Path.Combine(artifacts, "volume-battery.png"));
            volumeOverlay.Present("Opera GX", palette.Accent, "34%", 34, 0);
            Require(battery.Visibility == Visibility.Visible && battery.Text == "Заряд K20 0%",
                "Разряженный K20 показывает нулевой заряд");
            volumeOverlay.Present("Opera GX", palette.Accent, "34%", 34);
            Require(battery.Visibility == Visibility.Collapsed && battery.Text.Length == 0,
                "После отключения заряд не остаётся во всплывающей шкале");
            volumeOverlay.Dismiss();
            const string app1 = @"D:\Audio\Player.exe";
            const string app2 = @"D:\Audio\Discord.exe";
            window.PresentChannels(new([new(app1, .62f, false), new(app2, .45f, false), new(app2, .45f, false)], 0));
            var mixer = (System.Windows.Controls.StackPanel)window.FindName("MixerRows");
            var row = mixer.Children.OfType<MixerChannel>().Single(r => r.Executable == app1);
            Require(mixer.Children.Count == 2 && row.Level.Value == 62 && row.Reading.Text == "62%",
                "Микшер группирует сеансы по пути и показывает проценты");
            window.PresentChannels(new([new(app1, .54f, false)], 0));
            Require(mixer.Children.Count == 1 && ReferenceEquals(mixer.Children[0], row) && row.Level.Value == 54,
                "Микшер сохраняет активную строку при обновлении и убирает закрытый сеанс");
            window.PresentChannels(new([new(app1, .62f, false), new(app2, .45f, false), new(@"D:\Audio\Opera GX.exe", .88f, false)], 0));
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
            Require(navigation.ActualHeight < 60, "На минимальной ширине навигация помещается в одну строку");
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
                var selection = new K20ProfileSelection(initialProfile, initialProfile);
                var native = new WindowInteropHelper(guide);
                guide.Dismiss();
                bool cold = native.Handle == IntPtr.Zero;
                var foreground = GetForegroundWindow();
                guide.Present(selection, 0, timed: false);
                Require(cold && guide.IsVisible && native.Handle != IntPtr.Zero && GetForegroundWindow() == foreground,
                    "Первое удержание показывает раскладку без захвата фокуса");
                Require(guide.FindName("GuideKeys") is System.Windows.Controls.Grid { Children.Count: 18 },
                    "Схема отображает все 18 кнопок K20");
                Require(guide.FindName("GuideBody") is System.Windows.Controls.Border { Background: SolidColorBrush guideBrush }
                    && guideBrush.Color == palette.Panel
                    && guide.FindName("GuideWheel") is System.Windows.Controls.TextBlock { Foreground: SolidColorBrush guideAccent }
                    && guideAccent.Color == palette.Accent,
                    "Раскладка при удержании использует общий фон и общий акцент");
                var recolored = new HuionTheme(new K20PickerStyle("#6A332F", AccentColor: "#B6F1DF"));
                recolored.Apply(app.Resources);
                try
                {
                    Require(guide.FindName("GuideBody") is System.Windows.Controls.Border { Background: SolidColorBrush newBackground }
                        && newBackground.Color == recolored.Panel
                        && guide.FindName("GuideWheel") is System.Windows.Controls.TextBlock { Foreground: SolidColorBrush newAccent }
                        && newAccent.Color == recolored.Accent,
                        "Уже открытая раскладка обновляет фон и акцент при смене палитры");
                }
                finally
                {
                    palette.Apply(app.Resources);
                }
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
                guide.Dismiss();
                Require(!guide.IsVisible, "Отпускание центра скрывает раскладку");
                guide.Present(selection, 0, timed: true);
                Require(guide.IsVisible && native.Handle != IntPtr.Zero, "Раскладка открывается повторно после скрытия");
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
                menu.Present(profile, _ => Task.CompletedTask);
                Require(menu.Background is SolidColorBrush menuBrush && menuBrush.Color == palette.Canvas,
                    "Быстрое меню использует общий фон");
                var menuView = (FrameworkElement)menu.Content;
                TextElement.SetForeground(menuView, menu.Foreground);
                CaptureWindowPage(menuView, new Size(menuView.ActualWidth, menuView.ActualHeight),
                    Path.Combine(artifacts, "quick-menu-theme.png"));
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

    private static void TestChannelSlider(MainWindow window, string settingsPath)
    {
        using var audio = StartSilentAudio();
        string host = Environment.ProcessPath!;
        var before = Settings.Load(settingsPath);
        int? initial = null;
        Require(SpinWait.SpinUntil(() => (initial = AudioMixer.Read(host).Maximum).HasValue, TimeSpan.FromSeconds(4)),
            "Сеанс проверки ползунка микшера открыт");
        try
        {
            var control = AudioMixer.Read(before.Profiles[0].Executable);
            window.PresentChannels(AudioMixer.Read(host));
            var mixer = (System.Windows.Controls.StackPanel)window.FindName("MixerRows");
            var channel = mixer.Children.OfType<MixerChannel>().Single(r => r.Executable.Equals(host, StringComparison.OrdinalIgnoreCase));
            int target = initial == 34 ? 71 : 34;
            channel.Level.Value = 11;
            channel.Level.Value = 23;
            channel.Level.Value = target;
            var until = Stopwatch.StartNew();
            while (until.ElapsedMilliseconds < 3000 && AudioMixer.Read(host).Maximum != target)
            {
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(20);
            }
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(AudioMixer.Read(host).Maximum == target && channel.Reading.Text == $"{target}%",
                "Быстрая серия перемещений ползунка устанавливает последний уровень в Windows");
            Require(AudioMixer.Read(before.Profiles[0].Executable).Maximum == control.Maximum &&
                Settings.Load(settingsPath).K20?.PinnedAudioExecutable == before.K20?.PinnedAudioExecutable,
                "Ползунок сохраняет громкость другого приложения и привязку колеса");
            Require(channel.AppIcon.Source != null, "У приложения на ползунке отображается иконка из файла");
        }
        finally
        {
            if (initial.HasValue) AudioMixer.Set(host, initial.Value);
            audio.Stop();
        }
    }

    private static void TestAudioPickerStyle(MainWindow window, string settingsPath, string artifacts)
    {
        var standalone = new K20PickerStyleDialog(K20PickerStyle.Default, _ => "#D7E5F0");
        Click(standalone, "ChooseMenuBackground");
        var preview = (System.Windows.Controls.Border)standalone.FindName("MenuPreview");
        Require(standalone.Selection.BackgroundColor == "#D7E5F0" &&
            preview.Resources["PickerText"] is SolidColorBrush { Color.R: < 40 },
            "Цвет фона применяется к предпросмотру, для светлой темы выбирается тёмный текст");
        Click(standalone, "ChooseMenuAccent");
        Require(standalone.Selection.AccentColor == "#D7E5F0" &&
            preview.Resources["PickerAccent"] is SolidColorBrush { Color.R: < 150 },
            "Акцент можно выбрать отдельно, для светлого фона подбирается читаемый тон");
        var palettes = (System.Windows.Controls.Primitives.UniformGrid)standalone.FindName("Palettes");
        ((System.Windows.Controls.Button)palettes.Children[0]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Require(palettes.Children.Count == 5 && standalone.Selection is { BackgroundColor: "#1B1E23", AccentColor: "#73DDCA" },
            "Палитра «Мята» меняет фон и акцент одновременно");
        var rounding = (System.Windows.Controls.Slider)standalone.FindName("Rounding");
        rounding.Value = 16;
        ((System.Windows.Controls.Slider)standalone.FindName("HudAlpha")).Value = 80;
        Require(standalone.Selection.Radius == 16 && standalone.Selection.OverlayOpacity == 80 &&
            preview.CornerRadius.TopLeft == 16, "Скругления и прозрачность подсказок меняют предпросмотр");
        ((System.Windows.Controls.CheckBox)standalone.FindName("ShowNumbers")).IsChecked = false;
        string preferences = Path.Combine(artifacts, "style-roundtrip.json");
        var savedStyle = standalone.Selection;
        var testSettings = Settings.Load(settingsPath);
        (testSettings with { K20 = K20Preferences.Default with { PickerStyle = savedStyle } }).Save(preferences);
        Require(Settings.Load(preferences).K20?.PickerStyle == savedStyle && !savedStyle.KeyNumbers,
            "Номера клавиш, непрозрачность и скругления сохраняются вместе с цветами");
        Click(standalone, "ResetPickerStyle");
        Require(standalone.Selection == K20PickerStyle.Default, "В редакторе можно вернуть стандартный стиль");
        standalone.Close();

        Exception? error = null;
        window.Dispatcher.BeginInvoke(() =>
        {
            var editor = Application.Current.Windows.OfType<K20PickerStyleDialog>().Single();
            try
            {
                ((System.Windows.Controls.Slider)editor.FindName("MenuOpacity")).Value = 72;
                ((System.Windows.Controls.Slider)editor.FindName("MenuTextSize")).Value = 18;
                var sample = (System.Windows.Controls.Border)editor.FindName("MenuPreview");
                Require(sample.Background is SolidColorBrush { Color.A: 184 } && TextElement.GetFontSize(sample) == 18,
                    "Прозрачность и размер текста меняются в предпросмотре без сохранения");
                var view = (FrameworkElement)editor.Content;
                TextElement.SetForeground(view, editor.Foreground);
                CaptureWindowPage(view, new Size(view.ActualWidth, view.ActualHeight),
                    Path.Combine(artifacts, "audio-picker-style.png"));
                Click(editor, "SavePickerStyle");
            }
            catch (Exception exception)
            {
                error = exception;
                editor.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        Click(window, "EditAudioPickerStyle");
        if (error is not null)
            throw new InvalidOperationException("Ошибка в редакторе оформления.", error);
        Require(Settings.Load(settingsPath).K20?.PickerStyle == new K20PickerStyle("#27365B", 72, 18, "#FFD078"),
            "Параметры сохраняют общий стиль и цвет акцента");

        static void Click(Window target, string name) =>
            ((System.Windows.Controls.Button)target.FindName(name)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    }

    private static void TestAudioPickerRouting(MainWindow window, string settingsPath, string artifacts)
    {
        var openPicker = (System.Windows.Controls.Button)window.FindName("OpenK20AudioPicker");
        openPicker.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var picker = Application.Current.Windows.OfType<K20AudioPicker>().Single();
        const string target = @"D:\Audio\Player.exe";
        var settings = Settings.Load(settingsPath);
        var choices = K20Profiles.AudioChoices(settings, [target]);
        picker.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        picker.UpdateChoices(choices, choices[0]);
        var items = (System.Windows.Controls.ListBox)picker.FindName("Applications");
        items.SelectedIndex =
            Array.FindIndex(choices, choice => choice.Executable == target);
        picker.UpdateVolumes([new(settings.Profiles[0].Executable, 0.72f, false), new(target, 0.85f, false)],
            settings.Profiles[0].Executable);
        picker.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var surface = (System.Windows.Controls.Border)picker.FindName("PickerSurface");
        Require(surface.Background is SolidColorBrush { Color.A: 184, Color.B: 91 }
            && items.ItemContainerGenerator.ContainerFromIndex(0) is System.Windows.Controls.ListBoxItem { FontSize: 18 }
            && picker.Resources["PickerAccent"] is SolidColorBrush { Color.R: 255, Color.G: 208 }
            && !picker.IsHitTestVisible && !picker.ShowActivated,
            "Рабочий оверлей применяет общий фон, непрозрачность и шрифт, сохраняя режим без фокуса");
        var view = (FrameworkElement)picker.Content;
        TextElement.SetForeground(view, picker.Foreground);
        CaptureWindowPage(view, new Size(picker.ActualWidth, picker.ActualHeight), Path.Combine(artifacts, "audio-picker-custom-menu.png"));
        picker.UpdateChoices(choices, choices[0]);
        items.SelectedIndex = Array.FindIndex(choices, choice => choice.Executable == target);
        picker.Confirm();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var after = Settings.Load(settingsPath);
        Require(after.K20?.PinnedAudioExecutable == target && after.ActiveId == settings.ActiveId,
            "Подтверждение в окне обновляет выбор аудио и показывает результат, сохраняя профиль назначений");
    }

    private static void TestK20Dialogs(Settings settings, string artifacts)
    {
        var editor = new K20ChainDialog(null);
        Exception? error = null;
        editor.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                void Click(string name) => ((System.Windows.Controls.Button)editor.FindName(name))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var kind = (System.Windows.Controls.ComboBox)editor.FindName("StepKind");
                var delay = (System.Windows.Controls.TextBox)editor.FindName("StepDelay");
                Click("AddStep");
                kind.SelectedValue = K20ActionKind.PlayPause;
                delay.Text = "150";
                Click("AddStep");
                kind.SelectedValue = K20ActionKind.NextTrack;
                Click("MoveUp");
                Click("AddStep");
                Click("RemoveStep");
                editor.MoveStep(0, 1);
                editor.MoveStep(1, 0);
                editor.UpdateLayout();
                var body = (FrameworkElement)editor.Content;
                TextElement.SetForeground(body, editor.Foreground);
                CaptureWindowPage(body, new Size(body.ActualWidth, body.ActualHeight), Path.Combine(artifacts, "chain.png"));
                Click("DoneStepEditor");
                if (editor.Result is null)
                    throw new InvalidOperationException(((System.Windows.Controls.TextBlock)editor.FindName("ErrorText")).Text);
            }
            catch (Exception exception)
            {
                error = exception;
                editor.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        bool saved = editor.ShowDialog() == true;
        if (error is not null)
            throw new InvalidOperationException("Ошибка в редакторе цепочки.", error);
        Require(saved && editor.Result?.SequenceEqual(
            [new(K20ActionKind.NextTrack), new(K20ActionKind.PlayPause, DelayAfterMs: 150)]) == true,
            "Редактор добавляет, упорядочивает, удаляет и сохраняет шаги с паузой");

        const string discord = @"D:\Audio\Discord.exe";
        const string player = @"D:\Audio\Player.exe";
        string followExecutable = settings.Profiles.Single().Executable;
        var choices = K20Profiles.AudioChoices(settings, [discord, player]);
        var underneath = new Window
        {
            Width = 480, Height = 410, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false, Topmost = true,
            ShowActivated = false, Background = Brushes.DarkSlateGray
        };
        underneath.Show();
        var picker = new K20AudioPicker();
        K20AudioChoice? chosen = null;
        picker.Chosen += choice => chosen = choice;
        picker.UpdateChoices(choices, choices[0]);
        IntPtr foreground = GetForegroundWindow();
        picker.Show();
        picker.MoveSelection(-1);
        picker.UpdateChoices(choices, choices[0]);
        picker.UpdateVolumes([new(followExecutable, 0.68f, false), new(discord, 0.36f, false),
            new(player, 0.80f, false), new(player, 0.94f, false)], followExecutable);
        picker.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var items = (System.Windows.Controls.ListBox)picker.FindName("Applications");
        Require(Enumerable.Range(0, items.Items.Count).Select(index => LevelAt(index)).SequenceEqual(["68%", "68%", "36%", "80–94%"]),
            "Оверлей показывает уровни приложений и диапазон для нескольких сессий");
        picker.UpdateVolumes([new(followExecutable, 0.72f, false), new(player, 0.85f, false)], followExecutable);
        Require(LevelAt(0) == "72%" && LevelAt(2) == "—" && LevelAt(3) == "85%" && items.SelectedIndex == choices.Length - 1,
            "Уровни обновляются в открытом списке, исчезнувшая сессия получает прочерк, выделение сохраняется");
        var pickerHandle = new WindowInteropHelper(picker).Handle;
        const int layeredNoActivateTransparent = 0x08080020;
        var point = items.PointToScreen(new Point(items.ActualWidth / 2, 22));
        Require((GetNativeWindowStyle(pickerHandle, -20) & layeredNoActivateTransparent) == layeredNoActivateTransparent
            && WindowFromPoint(new((int)point.X, (int)point.Y)) == new WindowInteropHelper(underneath).Handle
            && GetForegroundWindow() == foreground,
            "Windows пропускает указатель сквозь список и сохраняет активное окно");
        var view = (FrameworkElement)picker.Content;
        TextElement.SetForeground(view, picker.Foreground);
        CaptureWindowPage(view, new Size(picker.ActualWidth, picker.ActualHeight),
            Path.Combine(artifacts, "audio-picker.png"));
        picker.Confirm();
        underneath.Close();
        Require(chosen == choices[^1] && !picker.IsVisible,
            "Поворот выбирает последний пункт, обновление списка сохраняет позицию, подтверждение закрывает список");

        string? LevelAt(int index)
        {
            var item = items.Items[index];
            return System.ComponentModel.TypeDescriptor.GetProperties(item)["VolumeText"]?.GetValue(item) as string;
        }
    }

    private static void TestMicrophone()
    {
        var choices = MicrophoneAudio.Choices(null);
        Require(choices[0].Id.Length == 0, "Доступен выбор микрофона Windows по умолчанию");
        foreach (var microphone in choices.Skip(1))
        {
            var current = MicrophoneAudio.Read(microphone.Id);
            Require(current.Name == microphone.Name && current.Name != "Микрофон",
                "Windows возвращает название микрофона и фактический флаг отключения");
        }
        Console.WriteLine($"Микрофонов Windows проверено чтением: {choices.Count - 1}.");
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
        K20ChainStep[] steps = [new(K20ActionKind.Key, "Ctrl+Alt+Shift+S", 150), new(K20ActionKind.MicrophoneMute)];
        var chain = new K20Action(K20ActionKind.Chain, Label: "Моя цепочка", Steps: steps);
        var held = new K20Action?[K20Action.PadKeys];
        held[3] = chain;
        (settings with { Profiles = [customized with { HeldBindings = held }] }).Save(path);
        var importedChain = Settings.Load(path).Profiles.Single().HoldActionFor(3);
        Require(chain.IsValid() && importedChain?.Steps?.SequenceEqual(steps) == true && importedChain.Label == chain.Label,
            "Профиль сохраняет порядок шагов, паузу, сочетание и микрофон");
        Require(!(chain with { Steps = [new(K20ActionKind.Chain)] }).IsValid()
            && !(chain with { Steps = [new(K20ActionKind.PlayPause, DelayAfterMs: 10001)] }).IsValid()
            && !(chain with { Steps = [] }).IsValid(),
            "Импорт отклоняет вложенную или пустую цепочку и чрезмерную паузу");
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
            var applications = AudioMixer.ReadApplications().Levels;
            Require(applications.Any(level => AudioMixer.Matches(host, level.Executable))
                && applications.Any(level => AudioMixer.Matches(workerExe, level.Executable)),
                "Список выбора находит оба аудиосеанса по полным путям");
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
            Require(AudioMixer.ReadApplications().Levels.Any(level =>
                AudioMixer.Matches(host, level.Executable) && VolumeResult.ToPercent(level.Level) == 38),
                "Снимок громкости всех приложений возвращает текущее значение целевого процесса");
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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetNativeWindowStyle(IntPtr handle, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);
}
