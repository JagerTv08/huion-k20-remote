using System;
using System.Windows;
using System.Windows.Media;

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
        LoadStyle(style);
    }

    internal K20PickerStyle Selection => new(background, (int)MenuOpacity.Value, (int)MenuTextSize.Value, accent);

    private void LoadStyle(K20PickerStyle style)
    {
        background = style.BackgroundColor;
        accent = style.AccentColor;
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
