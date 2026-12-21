using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace HuionVolume;

public partial class MixerChannel : UserControl
{
    internal string Executable { get; }
    internal event Action<int>? Adjusted;
    internal event Action? Pinned;
    private bool updating;

    internal MixerChannel(string path)
    {
        InitializeComponent();
        Executable = path;
        Label.ToolTip = path;
        PinChannel.Click += (_, _) => Pinned?.Invoke();
        Level.ValueChanged += (_, e) =>
        {
            if (updating) return;
            Reading.Text = $"{e.NewValue:0}%";
            Adjusted?.Invoke((int)Math.Round(e.NewValue));
        };
        _ = LoadIcon();
    }

    private async Task LoadIcon()
    {
        var image = await Task.Run(() => K20AudioPicker.ReadIcon(Executable));
        if (image is null) return;
        AppIcon.Source = image;
        Fallback.Visibility = Visibility.Collapsed;
    }

    internal void Present(string name, bool chosen, VolumeResult state, bool pending)
    {
        Label.Text = name;
        AutomationProperties.SetName(Level, "Громкость · " + name);
        AutomationProperties.SetName(PinChannel, "Закрепить за колесом · " + name);
        PinChannel.ToolTip = chosen ? "Колесо управляет этим приложением" : "Закрепить за колесом";
        PinGlyph.Text = chosen ? "\uE73E" : "\uE718";
        PinGlyph.SetResourceReference(ForegroundProperty, chosen ? "OnAccent" : "Muted");
        PinChannel.SetResourceReference(BackgroundProperty, chosen ? "Accent" : "Control");
        Surface.SetResourceReference(Border.BackgroundProperty, chosen ? "Selection" : "Panel");
        Surface.SetResourceReference(Border.BorderBrushProperty, chosen ? "SelectionOutline" : "Panel");
        if (!pending) UpdateLevel(state);
    }

    internal void UpdateLevel(VolumeResult state)
    {
        if (Level.IsMouseCaptureWithin || state.Maximum is not int value) return;
        updating = true;
        try
        {
            Reading.Text = (state.IsMuted ? "Без звука · " : "") + state.Display;
            Level.Value = value;
        }
        finally { updating = false; }
    }
}
