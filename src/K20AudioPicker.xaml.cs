using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace HuionVolume;

public partial class K20AudioPicker : Window
{
    private sealed class Entry(K20AudioChoice choice) : INotifyPropertyChanged
    {
        public K20AudioChoice Choice { get; } = choice;
        public string? Executable => Choice.Executable ?? Choice.ProfileExecutable;
        public string FallbackIcon => Choice is { ProfileId: null, Executable: null } ? "\uE80F" : "\uE8A7";
        public BitmapSource? Icon { get; private set; }
        public string VolumeText { get; private set; } = "—";
        public bool IsMuted { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void SetIcon(BitmapSource icon)
        {
            Icon = icon;
            PropertyChanged?.Invoke(this, new(nameof(Icon)));
        }

        internal void SetVolume(VolumeResult volume)
        {
            string text = volume.Levels.Count == 0 ? "—" : volume.Display;
            if (VolumeText != text)
            {
                VolumeText = text;
                PropertyChanged?.Invoke(this, new(nameof(VolumeText)));
            }
            if (IsMuted != volume.IsMuted)
            {
                IsMuted = volume.IsMuted;
                PropertyChanged?.Invoke(this, new(nameof(IsMuted)));
            }
        }
    }

    private readonly DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(15) };
    internal event Action<K20AudioChoice>? Chosen;

    public K20AudioPicker()
        : this(K20PickerStyle.Default) { }

    internal K20AudioPicker(K20PickerStyle style)
    {
        InitializeComponent();
        new HuionTheme(style).ApplyPicker(this, style);
        Width += Math.Max(0, style.TextSize - K20PickerStyle.Default.TextSize) * 13;
        PickerShadow.Visibility = style.OpacityPercent == 100 ? Visibility.Visible : Visibility.Collapsed;
        SourceInitialized += (_, _) => OverlayInput.PassThrough(this);
        Loaded += (_, _) => RefreshTimeout();
        timeout.Tick += (_, _) => Close();
        Closed += (_, _) => timeout.Stop();
    }

    internal void UpdateChoices(K20AudioChoice[] choices, K20AudioChoice suggested)
    {
        var previous = (Applications.SelectedItem as Entry)?.Choice;
        var entries = choices.Select(choice => new Entry(choice)).ToArray();
        Applications.ItemsSource = entries;
        Applications.SelectedItem = entries.FirstOrDefault(entry => entry.Choice == previous)
            ?? entries.FirstOrDefault(entry => entry.Choice == suggested);
        _ = LoadIcons(entries);
    }

    internal void UpdateVolumes(IReadOnlyList<SessionLevel> levels, string followExecutable)
    {
        foreach (var entry in Applications.Items.OfType<Entry>())
        {
            string executable = entry.Executable ?? followExecutable;
            var matches = levels.Where(session => AudioMixer.Matches(executable, session.Executable)).ToArray();
            entry.SetVolume(new VolumeResult(matches, 0));
        }
    }

    private async Task LoadIcons(Entry[] entries)
    {
        var icons = await Task.Run(() => entries.Select(entry => (Entry: entry, Image: ReadIcon(entry.Executable))).ToArray());
        if (!IsVisible || !ReferenceEquals(Applications.ItemsSource, entries))
            return;
        foreach (var (entry, icon) in icons)
        {
            if (icon is not null)
                entry.SetIcon(icon);
        }
    }

    internal static BitmapSource? ReadIcon(string? executable)
    {
        if (executable is null || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            return null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(executable);
            if (icon is null)
                return null;
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(24, 24));
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or ExternalException or InvalidOperationException or NotSupportedException or Win32Exception)
        {
            return null;
        }
    }

    internal void MoveSelection(int direction)
    {
        int count = Applications.Items.Count;
        if (count != 0)
            Applications.SelectedIndex = (Applications.SelectedIndex + Math.Sign(direction) + count) % count;
        RefreshTimeout();
    }

    internal void Confirm()
    {
        if (Applications.SelectedItem is not Entry entry)
            return;
        Close();
        Chosen?.Invoke(entry.Choice);
    }

    private void List_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (Applications.SelectedItem is { } item)
            Applications.ScrollIntoView(item);
    }

    private void RefreshTimeout()
    {
        timeout.Stop();
        timeout.Start();
    }
}
