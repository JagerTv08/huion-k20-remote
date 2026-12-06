using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace HuionVolume;

public partial class K20AssignmentMap : UserControl
{
    private static readonly Brush SelectionFill = new SolidColorBrush(Color.FromArgb(78, 111, 208, 235));
    private static readonly Brush KeyFace = new SolidColorBrush(Color.FromRgb(60, 71, 82));
    private static readonly Brush KeyRim = new SolidColorBrush(Color.FromRgb(99, 114, 128));
    private static readonly Brush AssignedFace = new SolidColorBrush(Color.FromRgb(45, 109, 98));
    private static readonly Brush AssignedMark = new SolidColorBrush(Color.FromRgb(159, 203, 192));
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
                Background = KeyFace, BorderBrush = KeyRim, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 6, 6)
            };
            string mark = index switch
            {
                5 => "▲", 8 => "◀", 10 => "▶", 13 => "▼", 15 or 16 => "•", _ => ""
            };
            if (mark.Length != 0)
                face.Child = new TextBlock { Text = mark, FontSize = 11, Foreground = KeyRim,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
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
        var accent = (Brush)FindResource("KeyAccent");
        for (int index = 0; index < padButtons.Length; index++)
        {
            var button = padButtons[index];
            var action = profile.ActionFor(index);
            bool assigned = action is { Kind: not K20ActionKind.None };
            var face = padFaces[index];
            face.Background = assigned ? AssignedFace : KeyFace;
            if (face.Child is TextBlock mark)
                mark.Foreground = assigned ? AssignedMark : KeyRim;
            string description = assigned || action is { Label.Length: > 0 }
                ? K20Action.Describe(action) : "Без действия";
            button.ToolTip = $"Кнопка {index + 1} · {description}";
            AutomationProperties.SetHelpText(button, description);
            button.BorderBrush = index == selected ? accent : Brushes.Transparent;
        }
        bool dialSelected = selected is >= K20Action.PadKeys and < K20Action.AssignmentCount;
        Dial.Background = dialSelected ? SelectionFill : Brushes.Transparent;
        Dial.BorderBrush = dialSelected ? accent : Brushes.Transparent;
    }

    private void Dial_Click(object sender, RoutedEventArgs args) => DialSelected?.Invoke();
}
