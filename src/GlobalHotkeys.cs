using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace HuionVolume;

internal enum DialAction
{
    Louder = 1,
    Quieter = 2,
    NextProfile = 3,
    ShowWindow = 4
}

internal readonly record struct Hotkey(uint Modifiers, uint VirtualKey)
{
    internal static Hotkey Parse(string? value, bool global = true)
    {
        string hint = global ? "Введите сочетание с Ctrl или Alt, например Ctrl+Alt+Shift+PageUp."
            : "Введите клавишу или сочетание, например F6 или Ctrl+Shift+S.";
        string[] parts = (value ?? "").Split('+', StringSplitOptions.TrimEntries);
        uint modifiers = ParseModifiers(parts[..^1], hint);
        if (!Enum.TryParse(parts[^1], true, out Key key))
            throw new FormatException(hint);
        uint virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (!IsAssignableKey(virtualKey) || (global && ((modifiers & 3) == 0 || virtualKey == 0x7B)))
            throw new FormatException(hint);

        return new(modifiers, virtualKey);
    }

    internal static string? FormatRecorded(Key key, ModifierKeys modifiers) =>
        IsAssignableKey((uint)KeyInterop.VirtualKeyFromKey(key)) ? FormatModifiers(modifiers) + key : null;

    internal static string FormatModifiers(ModifierKeys modifiers)
    {
        string prefix = "";
        if (modifiers.HasFlag(ModifierKeys.Control)) prefix += "Ctrl+";
        if (modifiers.HasFlag(ModifierKeys.Alt)) prefix += "Alt+";
        if (modifiers.HasFlag(ModifierKeys.Shift)) prefix += "Shift+";
        if (modifiers.HasFlag(ModifierKeys.Windows)) prefix += "Win+";
        return prefix;
    }

    internal static string Display(string shortcut)
    {
        int keyStart = shortcut.LastIndexOf('+') + 1;
        return shortcut[keyStart..].Equals(nameof(Key.OemMinus), StringComparison.OrdinalIgnoreCase)
            ? shortcut[..keyStart] + "−" : shortcut;
    }

    private static bool IsAssignableKey(uint virtualKey) =>
        virtualKey is not (0 or 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5);

    internal static uint ParseModifiers(string[] parts, string hint)
    {
        uint modifiers = 0;
        foreach (string part in parts)
        {
            uint bit = part.ToUpperInvariant() switch
            {
                "ALT" => 1,
                "CTRL" or "CONTROL" => 2,
                "SHIFT" => 4,
                "WIN" or "WINDOWS" => 8,
                _ => 0
            };
            if (bit == 0 || (modifiers & bit) != 0)
                throw new FormatException(hint);
            modifiers |= bit;
        }
        return modifiers;
    }
}

internal sealed class GlobalHotkeys(HwndSource source, Action<DialAction> invoke) : IDisposable
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private Dictionary<DialAction, Hotkey> registered = new();

    internal bool IsRegistered => registered.Count == 3;

    internal static Dictionary<DialAction, Hotkey> ParseBindings(KeyBindings bindings)
    {
        var result = new Dictionary<DialAction, Hotkey>
        {
            [DialAction.Louder] = Hotkey.Parse(bindings.Up),
            [DialAction.Quieter] = Hotkey.Parse(bindings.Down),
            [DialAction.NextProfile] = Hotkey.Parse(bindings.Next)
        };
        if (result.Values.Distinct().Count() != result.Count)
            throw new FormatException("Назначьте каждому действию отдельное сочетание.");
        return result;
    }

    internal void Attach() => source.AddHook(Receive);

    internal void Apply(KeyBindings bindings) => Apply(ParseBindings(bindings));

    internal void ApplyWindowShortcut(string? shortcut)
    {
        var proposed = new Dictionary<DialAction, Hotkey>();
        if (!string.IsNullOrWhiteSpace(shortcut))
            proposed.Add(DialAction.ShowWindow, Hotkey.Parse(shortcut));
        Apply(proposed);
    }

    private void Apply(Dictionary<DialAction, Hotkey> proposed)
    {
        var previous = new Dictionary<DialAction, Hotkey>(registered);
        Clear();
        try
        {
            Register(proposed);
        }
        catch (Win32Exception)
        {
            Clear();
            try
            {
                Register(previous);
            }
            catch (Win32Exception)
            {
                Clear();
            }
            throw;
        }
    }

    private void Register(Dictionary<DialAction, Hotkey> bindings)
    {
        foreach (var (action, key) in bindings)
        {
            if (!RegisterHotKey(source.Handle, (int)action, key.Modifiers | NoRepeat, key.VirtualKey))
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                    $"Windows не приняла сочетание для действия «{ActionName(action)}». Проверьте, не занято ли оно.");
            registered.Add(action, key);
        }
    }

    private void Clear()
    {
        foreach (var action in registered.Keys)
            UnregisterHotKey(source.Handle, (int)action);
        registered.Clear();
    }

    public void Dispose()
    {
        Clear();
        source.RemoveHook(Receive);
    }

    private IntPtr Receive(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != HotkeyMessage)
            return IntPtr.Zero;

        var action = (DialAction)wParam.ToInt32();
        if (registered.TryGetValue(action, out var key))
        {
            long payload = lParam.ToInt64();
            if ((payload & 0xF) == key.Modifiers && ((payload >> 16) & 0xFFFF) == key.VirtualKey)
                invoke(action);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static string ActionName(DialAction action) => action switch
    {
        DialAction.Louder => "Громче",
        DialAction.Quieter => "Тише",
        DialAction.ShowWindow => "Открыть пульт",
        _ => "Следующий профиль"
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr handle, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr handle, int id);
}
