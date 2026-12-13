using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace HuionVolume;

public partial class K20QuickMenu : Window
{
    private const int ExtendedStyle = -20;
    private const int NoActivate = 0x08000000;
    private readonly Button[] slots = new Button[K20Action.QuickMenuSlots];
    private Func<K20Action, Task>? execute;

    public K20QuickMenu()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            MainWindow.ApplyWindowFrame(this);
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, ExtendedStyle, GetWindowLong(handle, ExtendedStyle) | NoActivate);
        };
        for (int index = 0; index < slots.Length; index++)
        {
            var button = new Button { Margin = new Thickness(3), Focusable = false,
                Content = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center } };
            button.Click += async (_, _) =>
            {
                if (button.Tag is not K20Action action || execute is null)
                    return;
                if (Pin.IsChecked != true)
                    Hide();
                await execute(action);
            };
            slots[index] = button;
            QuickSlots.Children.Add(button);
        }
    }

    internal void Present(Profile profile, Func<K20Action, Task> invoke)
    {
        execute = invoke;
        UpdateSlots(profile);
        Show();
    }

    internal void UpdateSlots(Profile profile)
    {
        bool anyAvailable = false;
        for (int index = 0; index < slots.Length; index++)
        {
            var action = profile.ActionFor(K20Action.AssignmentCount + index);
            bool enabled = action is { Kind: not K20ActionKind.None };
            ((TextBlock)slots[index].Content).Text = enabled ? K20Action.Describe(action) : "—";
            slots[index].Tag = action;
            slots[index].IsEnabled = enabled;
            anyAvailable |= enabled;
        }
        EmptyMessage.Visibility = anyAvailable ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Hide_Click(object sender, RoutedEventArgs args) => Hide();

    protected override void OnClosing(CancelEventArgs args)
    {
        if (execute is not null)
        {
            args.Cancel = true;
            Hide();
        }
        base.OnClosing(args);
    }

    internal void ShutDown()
    {
        execute = null;
        Close();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", ExactSpelling = true)]
    private static extern int SetWindowLong(IntPtr window, int index, int style);
}
