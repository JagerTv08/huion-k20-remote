using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Automation;

namespace HuionVolume;

public partial class K20PickerStyleDialog : Window
{
    private readonly Func<string, string?> chooseColor;
    private string background = K20PickerStyle.Default.BackgroundColor;
    private string? accent;

    internal K20PickerStyleDialog(K20PickerStyle style, Func<string, string?> chooseColor)
    {
        this.chooseColor = chooseColor;
        InitializeComponent();
        AddPalette("Мята", "#1B1E23", "#73DDCA");
        AddPalette("Синий", "#181D2C", "#9DB6FF");
        AddPalette("Вишня", "#351E2B", "#FF91AD");
        AddPalette("Янтарь", "#272522", "#FFC96D");
        AddPalette("Светлая", "#F5F7FA", "#175B75");
        LoadStyle(style);
    }

    private void AddPalette(string name, string canvas, string highlight)
    {
        var swatch = new Button
        {
            ToolTip = name, Padding = new Thickness(6), Margin = new Thickness(0, 0, 6, 0),
            Background = VolumeOverlay.BrushFor(canvas),
            Content = new Border { Background = VolumeOverlay.BrushFor(highlight), Width = 16, Height = 16,
                CornerRadius = new CornerRadius(8) }
        };
        AutomationProperties.SetName(swatch, name);
        swatch.Click += (_, _) => { background = canvas; accent = highlight; UpdatePreview(); };
        Palettes.Children.Add(swatch);
    }

    private void Numbers_Click(object sender, RoutedEventArgs args) => UpdatePreview();

    internal K20PickerStyle Selection => new(background, (int)MenuOpacity.Value, (int)MenuTextSize.Value, accent,
        (int)Rounding.Value, (int)HudAlpha.Value, ShowNumbers.IsChecked == true);

    private void LoadStyle(K20PickerStyle style)
    {
        background = style.BackgroundColor;
        accent = style.AccentColor;
        ShowNumbers.IsChecked = style.KeyNumbers;
        Rounding.Value = style.Radius;
        HudAlpha.Value = style.OverlayOpacity;
        MenuOpacity.Value = style.OpacityPercent;
        MenuTextSize.Value = style.TextSize;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (MenuPreview is null)
            return;
        BackgroundSwatch.Background = VolumeOverlay.BrushFor(background);
        BackgroundHex.Text = background;
        var theme = new HuionTheme(Selection);
        AccentSwatch.Background = accent is null ? new SolidColorBrush(theme.Accent) : VolumeOverlay.BrushFor(accent);
        AccentHex.Text = accent ?? "Авто";
        theme.Apply(StylePreview.Resources);
        theme.Apply(MenuPreview.Resources);
        theme.ApplyPicker(MenuPreview, Selection);
    }

    private void ChooseAccent_Click(object sender, RoutedEventArgs args)
    {
        var suggested = new HuionTheme(Selection).Accent;
        if (chooseColor(accent ?? $"#{suggested.R:X2}{suggested.G:X2}{suggested.B:X2}") is { } color)
        {
            accent = color;
            UpdatePreview();
        }
    }

    private void ChooseBackground_Click(object sender, RoutedEventArgs args)
    {
        if (chooseColor(background) is { } color)
        {
            background = color;
            UpdatePreview();
        }
    }

    private void StyleInput_Changed(object sender, RoutedPropertyChangedEventArgs<double> args) => UpdatePreview();
    private void Reset_Click(object sender, RoutedEventArgs args) => LoadStyle(K20PickerStyle.Default);
    private void Save_Click(object sender, RoutedEventArgs args) => DialogResult = true;
}
