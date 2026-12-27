using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace HuionVolume;

public partial class VolumeOverlay : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1.45) };

    public VolumeOverlay()
    {
        InitializeComponent();
        timer.Tick += (_, _) => Dismiss();
        SourceInitialized += (_, _) => OverlayInput.PassThrough(this);
        Closed += (_, _) => timer.Stop();
    }

    internal void Present(string name, Color color, string reading, int percent, int? batteryPercent = null)
    {
        LevelTrack.Visibility = Visibility.Visible;
        AppName.Text = name;
        Reading.Text = reading;
        Reading.ClearValue(System.Windows.Controls.TextBlock.ForegroundProperty);
        Level.Value = percent;
        Level.Foreground = new SolidColorBrush(color);
        SetBatteryReading(batteryPercent);
        ShowOverlay();
    }

    internal void PresentStatus(string name, string reading, Color color)
    {
        LevelTrack.Visibility = Visibility.Collapsed;
        AppName.Text = name;
        Reading.Text = reading;
        Reading.Foreground = new SolidColorBrush(color);
        SetBatteryReading(null);
        ShowOverlay();
    }

    private void SetBatteryReading(int? percent)
    {
        BatteryReading.Text = percent is >= 0 and <= 100 ? $"Заряд K20 {percent}%" : "";
        BatteryReading.Visibility = BatteryReading.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowOverlay()
    {
        Rect area = SystemParameters.WorkArea;
        Left = area.Right - Width - 20;
        // The content can be measured before the window has created its native handle.
        OverlayBody.Measure(new Size(Width, double.PositiveInfinity));
        Top = area.Bottom - OverlayBody.DesiredSize.Height - 20;
        Show();
        timer.Stop();
        timer.Start();
    }

    internal void Dismiss()
    {
        timer.Stop();
        Hide();
    }

    internal static SolidColorBrush BrushFor(string color) => new((Color)ColorConverter.ConvertFromString(color));
}
