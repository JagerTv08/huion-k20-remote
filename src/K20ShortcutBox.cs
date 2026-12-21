using System.Windows.Controls;
using System.Windows.Input;

namespace HuionVolume;

public sealed class K20ShortcutBox : Button
{
    private string shortcut = "";
    private bool recording;
    internal event System.Action? Recorded;

    public K20ShortcutBox()
    {
        Click += (_, _) =>
        {
            Focus();
            recording = !recording;
            RefreshLabel(Keyboard.Modifiers);
        };
        LostKeyboardFocus += (_, _) => Shortcut = shortcut;
        PreviewKeyDown += RecordKey;
        PreviewKeyUp += (_, args) =>
        {
            if (recording)
                RefreshLabel(args.KeyboardDevice.Modifiers);
        };
        RefreshLabel(ModifierKeys.None);
    }

    internal string Shortcut
    {
        get => shortcut;
        set
        {
            shortcut = value;
            recording = false;
            RefreshLabel(ModifierKeys.None);
        }
    }

    private void RefreshLabel(ModifierKeys modifiers)
    {
        if (recording)
        {
            Content = modifiers == ModifierKeys.None ? "Нажмите клавишу…" : Hotkey.FormatModifiers(modifiers) + "…";
            return;
        }
        Content = shortcut.Length == 0 ? "Записать сочетание" : Hotkey.Display(shortcut);
    }

    private void RecordKey(object sender, KeyEventArgs args)
    {
        if (!recording && !args.IsRepeat)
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
        if (Hotkey.FormatRecorded(key, modifiers) is string captured)
        {
            Shortcut = captured;
            Recorded?.Invoke();
        }
        else
            RefreshLabel(modifiers);
    }
}
