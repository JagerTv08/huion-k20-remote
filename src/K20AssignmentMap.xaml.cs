using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace HuionVolume;

public partial class K20AssignmentMap : UserControl
{
    private readonly Border[] padFaces = new Border[K20Action.PadKeys];
    private readonly Button[] padButtons = new Button[K20Action.PadKeys];

    internal event Action<int>? PadSelected;
    internal event Action? DialSelected;

    public K20AssignmentMap()
    {
        InitializeComponent();
        for (int index = 0; index < padButtons.Length; index++)
        {
            var face = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 6, 6)
            };
            face.SetResourceReference(Border.BackgroundProperty, "Control");
            face.SetResourceReference(Border.BorderBrushProperty, "Outline");
            string mark = index switch
            {
                5 => "▲", 8 => "◀", 10 => "▶", 13 => "▼", 15 or 16 => "•", _ => ""
            };
            if (mark.Length != 0)
            {
                var symbol = new TextBlock { Text = mark, FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                symbol.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                face.Child = symbol;
            }
            K20PadLayout.Place(face, index);
            Pads.Children.Add(face);
            padFaces[index] = face;

            var button = new Button
            {
                Tag = index, Content = (index + 1).ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold,
                Style = (Style)FindResource("PadButton"), Margin = new Thickness(0, 0, 6, 6)
            };
            AutomationProperties.SetName(button, $"Кнопка {index + 1}");
            button.Click += (_, _) => PadSelected?.Invoke((int)button.Tag);
            K20PadLayout.Place(button, index);
            Pads.Children.Add(button);
            padButtons[index] = button;
        }
    }

    internal void Present(Profile profile, int selected)
    {
        for (int index = 0; index < padButtons.Length; index++)
        {
            var button = padButtons[index];
            var action = profile.ActionFor(index);
            var hold = profile.HoldActionFor(index);
            bool assigned = K20Action.HasAction(action) || K20Action.HasAction(hold);
            var face = padFaces[index];
            face.SetResourceReference(Border.BackgroundProperty, assigned ? "Assigned" : "Control");
            string description = assigned || action is { Label.Length: > 0 }
                ? K20Action.DescribePad(profile, index) : "Без действия";
            button.ToolTip = $"Кнопка {index + 1} · {description}";
            AutomationProperties.SetHelpText(button, description);
            if (index == selected)
                button.SetResourceReference(BorderBrushProperty, "Accent");
            else
                button.BorderBrush = Brushes.Transparent;
        }
        bool dialSelected = selected is >= K20Action.PadKeys and < K20Action.AssignmentCount;
        if (dialSelected)
        {
            Dial.SetResourceReference(BackgroundProperty, "Selection");
            Dial.SetResourceReference(BorderBrushProperty, "Accent");
        }
        else
        {
            Dial.Background = Brushes.Transparent;
            Dial.BorderBrush = Brushes.Transparent;
        }
    }

    private void Dial_Click(object sender, RoutedEventArgs args) => DialSelected?.Invoke();
}
