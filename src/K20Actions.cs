using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace HuionVolume;

internal enum K20ActionKind
{
    None, Louder, Quieter, NextProfile, Key, Launch,
    LeftClick, RightClick, MiddleClick, ScrollUp, ScrollDown,
    PlayPause, PreviousTrack, NextTrack, ShowWindow, ToggleMute,
    DoubleClick, SystemVolumeUp, SystemVolumeDown, SystemMute,
    LockScreen, SleepComputer, ShutDownComputer, ShowDesktop, TaskView, StartMenu, Calculator,
    ShowGuide, QuickMenu, MicrophoneMute, Chain
}

internal sealed record K20ChainStep(K20ActionKind Kind, string Value = "", int DelayAfterMs = 0)
{
    internal const int MaximumDelay = 10_000;
    internal static bool Supports(K20ActionKind kind) =>
        kind is not (K20ActionKind.None or K20ActionKind.Chain or K20ActionKind.QuickMenu);
    internal K20Action Action => new(Kind, Value);
    internal bool IsValid() => Supports(Kind) && DelayAfterMs is >= 0 and <= MaximumDelay && Action.IsValid();
    public override string ToString() => DelayAfterMs == 0 ? K20Action.Describe(Action)
        : $"{K20Action.Describe(Action)}  ·  пауза {DelayAfterMs} мс";
}

internal sealed record K20Action(K20ActionKind Kind, string Value = "", string Label = "", K20ChainStep[]? Steps = null)
{
    internal const int AssignmentCount = 24;
    internal const int PadKeys = 18;
    internal const int QuickMenuSlots = 6;
    internal const int MaximumChainSteps = 20;
    internal bool IsMouse => Kind is K20ActionKind.LeftClick or K20ActionKind.RightClick
        or K20ActionKind.MiddleClick or K20ActionKind.DoubleClick or K20ActionKind.ScrollUp or K20ActionKind.ScrollDown;
    internal bool NeedsValue => IsMouse || Kind is K20ActionKind.Key or K20ActionKind.Launch;
    internal uint MouseModifiers => string.IsNullOrWhiteSpace(Value) ? 0
        : Hotkey.ParseModifiers(Value.Split('+', StringSplitOptions.TrimEntries), "Допустимы Ctrl, Shift, Alt и Win.");

    internal static K20Action? DefaultFor(int index) => index switch
    {
        PadKeys => new(K20ActionKind.Quieter),
        PadKeys + 1 => new(K20ActionKind.Louder),
        _ => null
    };

    internal static string LabelFor(K20ActionKind kind) => kind switch
    {
        K20ActionKind.Key => "Клавиша или сочетание",
        K20ActionKind.Launch => "Запустить приложение",
        K20ActionKind.Louder => "Громче",
        K20ActionKind.Quieter => "Тише",
        K20ActionKind.NextProfile => "Следующий профиль",
        K20ActionKind.LeftClick => "Левый щелчок",
        K20ActionKind.RightClick => "Правый щелчок",
        K20ActionKind.MiddleClick => "Средний щелчок",
        K20ActionKind.DoubleClick => "Двойной левый щелчок",
        K20ActionKind.ScrollUp => "Прокрутка вверх",
        K20ActionKind.ScrollDown => "Прокрутка вниз",
        K20ActionKind.PlayPause => "Воспроизведение / пауза",
        K20ActionKind.PreviousTrack => "Предыдущий трек",
        K20ActionKind.NextTrack => "Следующий трек",
        K20ActionKind.ShowWindow => "Открыть пульт",
        K20ActionKind.ToggleMute => "Выключить / вернуть звук",
        K20ActionKind.SystemVolumeUp => "Системная громкость +",
        K20ActionKind.SystemVolumeDown => "Системная громкость −",
        K20ActionKind.SystemMute => "Системный звук вкл. / выкл.",
        K20ActionKind.LockScreen => "Заблокировать экран",
        K20ActionKind.SleepComputer => "Сон компьютера",
        K20ActionKind.ShutDownComputer => "Выключить компьютер",
        K20ActionKind.ShowDesktop => "Показать рабочий стол",
        K20ActionKind.TaskView => "Представление задач",
        K20ActionKind.StartMenu => "Меню «Пуск»",
        K20ActionKind.Calculator => "Калькулятор",
        K20ActionKind.ShowGuide => "Схема назначений",
        K20ActionKind.QuickMenu => "Быстрое меню",
        K20ActionKind.MicrophoneMute => "Выключить / включить микрофон",
        K20ActionKind.Chain => "Цепочка действий",
        _ => "Без действия"
    };

    internal static string Describe(K20Action? action) => action switch
    {
        { Label.Length: > 0 } => action.Label,
        null or { Kind: K20ActionKind.None } => "—",
        { Kind: K20ActionKind.Key } => Hotkey.Display(action.Value),
        { Kind: K20ActionKind.Launch } => System.IO.Path.GetFileNameWithoutExtension(action.Value),
        _ => LabelFor(action.Kind)
    };

    internal static bool HasAction(K20Action? action) => action is { Kind: not K20ActionKind.None };

    internal static string DescribePad(Profile profile, int index)
    {
        var tap = profile.ActionFor(index);
        var hold = profile.HoldActionFor(index);
        return HasAction(hold) ? $"{Describe(tap)} · удержание: {Describe(hold)}" : Describe(tap);
    }

    internal bool IsValid()
    {
        if (!Enum.IsDefined(Kind) || Value is null || Value.Length > 512 || Label is null || Label.Length > 55)
            return false;
        if (Kind == K20ActionKind.Chain)
            return Steps is { Length: >= 1 and <= MaximumChainSteps } && Steps.All(step => step?.IsValid() == true);
        if (Steps is not null)
            return false;
        if (Kind == K20ActionKind.Launch)
            return Profile.IsExecutable(Value) && System.IO.Path.IsPathFullyQualified(Value);
        try
        {
            if (Kind == K20ActionKind.Key)
                Hotkey.Parse(Value, global: false);
            if (IsMouse)
                _ = MouseModifiers;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

internal static class K20WindowsActions
{
    private const uint KeyUp = 2;
    private const uint Extended = 1;

    internal static bool SendKeys(Hotkey shortcut) =>
        SendWithModifiers(shortcut.Modifiers,
            [KeyEvent((ushort)shortcut.VirtualKey, false), KeyEvent((ushort)shortcut.VirtualKey, true)]);

    private static bool SendWithModifiers(uint bits, Input[] input)
    {
        var modifiers = new List<ushort>();
        if ((bits & 2) != 0 && !Held(0x11)) modifiers.Add(0xA2);
        if ((bits & 1) != 0 && !Held(0x12)) modifiers.Add(0xA4);
        if ((bits & 4) != 0 && !Held(0x10)) modifiers.Add(0xA0);
        if ((bits & 8) != 0 && !Held(0x5B) && !Held(0x5C)) modifiers.Add(0x5B);
        var events = new List<Input>();
        foreach (ushort key in modifiers)
            events.Add(KeyEvent(key, false));

        events.AddRange(input);
        for (int index = modifiers.Count - 1; index >= 0; index--)
            events.Add(KeyEvent(modifiers[index], true));

        return Send(events.ToArray());
    }

    internal static bool SendMouseOrMedia(K20Action action) => action.Kind switch
    {
        K20ActionKind.LeftClick => SendWithModifiers(action.MouseModifiers, [MouseEvent(2), MouseEvent(4)]),
        K20ActionKind.RightClick => SendWithModifiers(action.MouseModifiers, [MouseEvent(8), MouseEvent(16)]),
        K20ActionKind.MiddleClick => SendWithModifiers(action.MouseModifiers, [MouseEvent(32), MouseEvent(64)]),
        K20ActionKind.DoubleClick => SendWithModifiers(action.MouseModifiers, [MouseEvent(2), MouseEvent(4), MouseEvent(2), MouseEvent(4)]),
        K20ActionKind.ScrollUp => SendWithModifiers(action.MouseModifiers, [MouseEvent(0x800, 120)]),
        K20ActionKind.ScrollDown => SendWithModifiers(action.MouseModifiers, [MouseEvent(0x800, unchecked((uint)-120))]),
        K20ActionKind.PlayPause => SendKeys(new Hotkey(0, 0xB3)),
        K20ActionKind.PreviousTrack => SendKeys(new Hotkey(0, 0xB1)),
        K20ActionKind.NextTrack => SendKeys(new Hotkey(0, 0xB0)),
        K20ActionKind.SystemVolumeUp => SendKeys(new Hotkey(0, 0xAF)),
        K20ActionKind.SystemVolumeDown => SendKeys(new Hotkey(0, 0xAE)),
        K20ActionKind.SystemMute => SendKeys(new Hotkey(0, 0xAD)),
        K20ActionKind.LockScreen => LockWorkStation(),
        K20ActionKind.SleepComputer => System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false),
        K20ActionKind.ShutDownComputer => StartSystemProgram("shutdown.exe", "/s /t 0"),
        K20ActionKind.ShowDesktop => SendKeys(new Hotkey(8, 0x44)),
        K20ActionKind.TaskView => SendKeys(new Hotkey(8, 0x09)),
        K20ActionKind.StartMenu => SendKeys(new Hotkey(2, 0x1B)),
        K20ActionKind.Calculator => StartSystemProgram("calc.exe", ""),
        _ => false
    };

    private static bool StartSystemProgram(string file, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, file), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        return process is not null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    private static bool Send(Input[] events) => SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) == events.Length;

    private static bool Held(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static Input KeyEvent(ushort key, bool release)
    {
        uint flags = release ? KeyUp : 0;
        if (key is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x5B or 0x5C or 0xA3 or 0xA5)
            flags |= Extended;
        return new Input { Type = 1, Event = new InputEvent { Keyboard = new KeyboardEvent { Key = key, Flags = flags } } };
    }

    private static Input MouseEvent(uint flags, uint data = 0) =>
        new() { Type = 0, Event = new InputEvent { Mouse = new PointerEvent { Flags = flags, Data = data } } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint Type; internal InputEvent Event; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputEvent
    {
        [FieldOffset(0)] internal KeyboardEvent Keyboard;
        [FieldOffset(0)] internal PointerEvent Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardEvent
    {
        internal ushort Key, Scan;
        internal uint Flags, Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerEvent
    {
        internal int X, Y;
        internal uint Data, Flags, Time;
        internal nuint ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] events, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
