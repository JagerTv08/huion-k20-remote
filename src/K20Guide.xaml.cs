using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace HuionVolume;

public partial class K20Guide : Window
{
    private readonly TextBlock[] shortcuts = new TextBlock[K20Action.PadKeys];
    private readonly DispatcherTimer preview = new() { Interval = TimeSpan.FromSeconds(8) };

    public K20Guide()
    {
        InitializeComponent();
        preview.Tick += (_, _) => Dismiss();
        Closed += (_, _) => preview.Stop();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20;
            const int transparentAndNoActivate = 0x08000020;
            SetWindowLong(handle, extendedStyle, GetWindowLong(handle, extendedStyle) | transparentAndNoActivate);
        };

        for (int index = 0; index < shortcuts.Length; index++)
        {
            var label = new TextBlock
            {
                FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxHeight = 32,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            shortcuts[index] = label;
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = (index + 1).ToString(), Foreground = (System.Windows.Media.Brush)FindResource("Muted"),
                FontSize = 11, Margin = new Thickness(0, 0, 0, 4)
            });
            content.Children.Add(label);
            var cell = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("Control"),
                CornerRadius = new CornerRadius(5), Margin = new Thickness(2),
                Padding = new Thickness(7, 5, 7, 5), MinHeight = 49, Child = content
            };
            K20PadLayout.Place(cell, index);
            GuideKeys.Children.Add(cell);
        }
    }

    internal void Populate(K20ProfileSelection selection, int mode)
    {
        GuideProfile.Text = $"Кнопки · {selection.Buttons.Name}    Звук · {selection.Audio.Name}";
        var left = selection.Audio.ActionFor(K20Action.PadKeys + 2 * mode);
        var right = selection.Audio.ActionFor(K20Action.PadKeys + 2 * mode + 1);
        GuideWheel.Text = $"Колесо {mode + 1}   ← {K20Action.Describe(left)}   → {K20Action.Describe(right)}";
        for (int index = 0; index < shortcuts.Length; index++)
        {
            var label = K20Action.Describe(selection.Buttons.ActionFor(index));
            shortcuts[index].Text = label;
            shortcuts[index].ToolTip = label;
        }
    }

    internal void Present(K20ProfileSelection selection, int mode, bool timed)
    {
        Populate(selection, mode);
        Rect area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        Measure(new Size(Width, double.PositiveInfinity));
        Top = area.Top + Math.Max(0, (area.Height - DesiredSize.Height) / 2);
        Show();
        preview.Stop();
        if (timed)
            preview.Start();
    }

    internal void Dismiss()
    {
        preview.Stop();
        Hide();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr handle, int index, int value);
}
