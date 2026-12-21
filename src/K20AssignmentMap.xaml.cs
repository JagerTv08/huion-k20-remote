using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HuionVolume;

public partial class K20AssignmentMap : UserControl
{
    private readonly Border[] padFaces = new Border[K20Action.PadKeys];
    private readonly Button[] padButtons = new Button[K20Action.PadKeys];

    private readonly TextBlock[] icons = new TextBlock[K20Action.PadKeys];
    private readonly TextBlock[] keyLabels = new TextBlock[K20Action.PadKeys];
    private readonly Ellipse[] holds = new Ellipse[K20Action.PadKeys];
    private uint pressed;
    private static readonly FontFamily Symbols = new("Segoe MDL2 Assets");
    internal event Action<int, K20ActionKind>? ActionDropped;
    internal event Action<int>? PadSelected;
    internal event Action? DialSelected;

    public K20AssignmentMap()
    {
        InitializeComponent();
        for (int index = 0; index < padButtons.Length; index++)
        {
            var face = new Border
            {
                BorderThickness = new Thickness(1, 1, 1, 2),
                BorderBrush = new SolidColorBrush(Color.FromArgb(95, 10, 12, 16)),
                Margin = new Thickness(0, 0, 5, 5)
            };
            face.SetResourceReference(Border.CornerRadiusProperty, "Radius");
            var inner = new Grid();
            icons[index] = new TextBlock { FontFamily = Symbols, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
            holds[index] = new Ellipse { Width = 5, Height = 5, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0) };
            holds[index].SetResourceReference(Shape.FillProperty, "KeyActive");
            keyLabels[index] = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(3, 0, 3, 2),
                TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            inner.Children.Add(keyLabels[index]);
            inner.Children.Add(icons[index]);
            inner.Children.Add(holds[index]);
            face.Child = inner;
            face.Tag = "KeyIdle";
            K20PadLayout.Place(face, index);
            Pads.Children.Add(face);
            padFaces[index] = face;

            var number = new TextBlock { Text = (index + 1).ToString(), Foreground = Brushes.Gainsboro, FontSize = 10 };
            number.SetResourceReference(VisibilityProperty, "KeyNumberVisibility");
            var button = new Button
            {
                Tag = index, Content = number, AllowDrop = true, FontSize = 10, FontWeight = FontWeights.SemiBold,
                Style = (Style)FindResource("PadButton"), Margin = new Thickness(0, 0, 5, 5)
            };
            AutomationProperties.SetName(button, $"Кнопка {index + 1}");
            button.Click += (_, _) => PadSelected?.Invoke((int)button.Tag);
            button.DragOver += OnDrag;
            button.DragLeave += (_, _) => button.ClearValue(BackgroundProperty);
            button.Drop += OnDrop;
            K20PadLayout.Place(button, index);
            Pads.Children.Add(button);
            padButtons[index] = button;
        }
        Dial.AllowDrop = true;
        Dial.DragOver += OnDrag;
        Dial.Drop += OnDrop;
    }

    private K20ActionKind? dragging;
    internal void DragFrom(Button source, K20ActionKind kind)
    {
        dragging = kind;
        try { DragDrop.DoDragDrop(source, new DataObject("HuionVolume.K20Action", kind.ToString()), DragDropEffects.Copy); }
        finally { dragging = null; }
    }

    private void OnDrag(object sender, DragEventArgs e)
    {
        bool supported = dragging.HasValue;
        e.Effects = supported ? DragDropEffects.Copy : DragDropEffects.None;
        if (supported && sender is Button { Tag: int } button)
            button.SetResourceReference(BackgroundProperty, "Selection");
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (sender is Button { Tag: int } button)
            button.ClearValue(BackgroundProperty);
        if (dragging is K20ActionKind kind)
            ActionDropped?.Invoke(((Button)sender).Tag is int key ? key : K20Action.PadKeys, kind);
        e.Handled = true;
    }

    internal void ShowPressed(uint buttons)
    {
        uint changed = pressed ^ buttons;
        pressed = buttons;
        for (int i = 0; i < padFaces.Length; i++)
        {
            if ((changed & (1u << i)) == 0) continue;
            bool down = (buttons & (1u << i)) != 0;
            padFaces[i].SetResourceReference(Border.BorderBrushProperty, down ? "KeyActive" : "Shell");
            padFaces[i].BorderThickness = down ? new Thickness(3) : new Thickness(1, 1, 1, 2);
            padFaces[i].SetResourceReference(Border.BackgroundProperty, down ? "KeyActive" : (string)padFaces[i].Tag);
            icons[i].SetResourceReference(TextBlock.ForegroundProperty, down ? "Shell" : "KeyLegend");
            keyLabels[i].SetResourceReference(TextBlock.ForegroundProperty, down ? "Shell" : "KeyLegend");
        }
        DialIcon.Text = (buttons & (1u << K20Action.PadKeys)) != 0 ? "\uE915" : "\uE767";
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
            face.Tag = assigned ? "KeyAssigned" : "KeyIdle";
            bool down = (pressed & (1u << index)) != 0;
            face.SetResourceReference(Border.BackgroundProperty, down ? "KeyActive" : (string)face.Tag);
            var primary = K20Action.HasAction(action) ? action : hold;
            icons[index].Text = K20Symbols.Glyph(primary?.Kind ?? K20ActionKind.None);
            string key = primary switch
            {
                { Label.Length: > 0 } => primary.Label,
                { Kind: K20ActionKind.Key } => Hotkey.Display(primary.Value).Replace("Insert", "Ins"),
                { Kind: K20ActionKind.Launch } => K20Action.Describe(primary),
                _ => ""
            };
            keyLabels[index].Text = key;
            keyLabels[index].SetResourceReference(TextBlock.ForegroundProperty, down ? "Shell" : "KeyLegend");
            icons[index].Margin = key.Length > 0 ? new Thickness(0, 0, 0, 4) : new Thickness(0, 5, 0, 0);
            icons[index].FontSize = !assigned ? 12 : key.Length > 0 ? 16 : 19;
            icons[index].Opacity = assigned ? 1 : .48;
            icons[index].SetResourceReference(TextBlock.ForegroundProperty, down ? "Shell" : "KeyLegend");
            holds[index].Visibility = K20Action.HasAction(hold) ? Visibility.Visible : Visibility.Collapsed;
            string description = assigned || action is { Label.Length: > 0 }
                ? K20Action.DescribePad(profile, index) : "Без действия";
            button.ToolTip = $"Кнопка {index + 1} · {description}";
            AutomationProperties.SetHelpText(button, description);
            if (index == selected)
                button.SetResourceReference(BorderBrushProperty, "KeyActive");
            else
                button.BorderBrush = Brushes.Transparent;
        }
        bool dialSelected = selected is >= K20Action.PadKeys and < K20Action.AssignmentCount;
        if (dialSelected)
        {
            Dial.Background = Brushes.Transparent;
            Dial.SetResourceReference(BorderBrushProperty, "KeyActive");
        }
        else
        {
            Dial.Background = Brushes.Transparent;
            Dial.BorderBrush = Brushes.Transparent;
        }
    }

    private void Dial_Click(object sender, RoutedEventArgs args) => DialSelected?.Invoke();
}
