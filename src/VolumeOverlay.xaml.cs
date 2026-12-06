using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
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
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20;
            const int transparentAndNoActivate = 0x08000020;
            SetWindowLong(handle, extendedStyle, GetWindowLong(handle, extendedStyle) | transparentAndNoActivate);
        };
        Closed += (_, _) => timer.Stop();
    }

    internal void Present(string name, string color, string reading, int percent)
    {
        AppName.Text = name;
        Reading.Text = reading;
        Level.Value = percent;
        Level.Foreground = BrushFor(color);


        Rect area = SystemParameters.WorkArea;
        Left = area.Right - Width - 20;
        Measure(new Size(Width, double.PositiveInfinity));
        Top = area.Bottom - DesiredSize.Height - 20;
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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr handle, int index, int value);
}
