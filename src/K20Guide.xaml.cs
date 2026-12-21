using System;
using System.Windows;
using System.Windows.Controls;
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
        SourceInitialized += (_, _) => OverlayInput.PassThrough(this);

        for (int index = 0; index < shortcuts.Length; index++)
        {
            var label = new TextBlock
            {
                FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxHeight = 32,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            shortcuts[index] = label;
            var content = new StackPanel();
            var number = new TextBlock
            {
                Text = (index + 1).ToString(),
                FontSize = 11, Margin = new Thickness(0, 0, 0, 4)
            };
            number.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            content.Children.Add(number);
            content.Children.Add(label);
            var cell = new Border
            {
                Margin = new Thickness(2),
                Padding = new Thickness(7, 5, 7, 5), MinHeight = 49, Child = content
            };
            cell.SetResourceReference(Border.CornerRadiusProperty, "SmallRadius");
            cell.SetResourceReference(Border.BackgroundProperty, "Control");
            K20PadLayout.Place(cell, index);
            GuideKeys.Children.Add(cell);
        }
    }

    internal void ShowPressed(uint buttons)
    {
        if (!IsVisible) return;
        for (int i = 0; i < GuideKeys.Children.Count; i++)
            ((Border)GuideKeys.Children[i]).SetResourceReference(Border.BackgroundProperty,
                (buttons & (1u << i)) != 0 ? "Selection" : "Control");
    }

    internal void Populate(K20ProfileSelection selection, int mode)
    {
        GuideProfile.Text = $"Кнопки · {selection.Buttons.Name}    Звук · {selection.Audio.Name}";
        var left = selection.Audio.ActionFor(K20Action.PadKeys + 2 * mode);
        var right = selection.Audio.ActionFor(K20Action.PadKeys + 2 * mode + 1);
        GuideWheel.Text = $"Колесо {mode + 1}   ← {K20Action.Describe(left)}   → {K20Action.Describe(right)}";
        for (int index = 0; index < shortcuts.Length; index++)
        {
            var label = K20Action.DescribePad(selection.Buttons, index);
            shortcuts[index].Text = label;
            shortcuts[index].ToolTip = label;
        }
    }

    internal void Present(K20ProfileSelection selection, int mode, bool timed)
    {
        Populate(selection, mode);
        foreach (Border key in GuideKeys.Children) key.SetResourceReference(Border.BackgroundProperty, "Control");
        Rect area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        GuideBody.Measure(new Size(Width, double.PositiveInfinity));
        Top = area.Top + Math.Max(0, (area.Height - GuideBody.DesiredSize.Height) / 2);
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

}
