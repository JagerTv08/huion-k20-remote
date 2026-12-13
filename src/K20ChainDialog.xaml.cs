using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace HuionVolume;

public partial class K20ChainDialog : Window
{
    private sealed record KindChoice(K20ActionKind Kind, string Label);

    private sealed class StepRow(K20ChainStep step) : INotifyPropertyChanged
    {
        internal K20ChainStep Step { get; private set; } = step;
        public string Label => Step.ToString();
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Save(K20ChainStep value)
        {
            Step = value;
            PropertyChanged?.Invoke(this, new(nameof(Label)));
        }
    }

    private readonly ObservableCollection<StepRow> rows;
    private StepRow? editing;
    internal K20ChainStep[]? Result { get; private set; }

    internal K20ChainDialog(K20ChainStep[]? steps)
    {
        rows = new((steps ?? []).Select(step => new StepRow(step)));
        InitializeComponent();
        StepKind.ItemsSource = Enum.GetValues<K20ActionKind>().Where(K20ChainStep.Supports)
            .Select(kind => new KindChoice(kind, K20Action.LabelFor(kind))).ToArray();
        StepsList.ItemsSource = rows;
        StepsList.SelectedIndex = rows.Count == 0 ? -1 : 0;
        RefreshControls();
    }

    private void StoreStep()
    {
        if (editing is null || StepKind.SelectedValue is not K20ActionKind kind)
            return;
        string value = kind switch
        {
            K20ActionKind.Key => StepShortcut.Shortcut,
            K20ActionKind.MicrophoneMute => StepMicrophone.SelectedValue as string ?? "",
            _ => StepValue.Visibility == Visibility.Visible ? StepValue.Text.Trim() : ""
        };
        int delay = int.TryParse(StepDelay.Text, out int ms) ? ms : -1;
        editing.Save(new(kind, value, delay));
    }

    private void StepSelection_Changed(object sender, SelectionChangedEventArgs args)
    {
        StoreStep();
        editing = StepsList.SelectedItem as StepRow;
        if (editing is { Step: var step })
        {
            StepKind.SelectedValue = step.Kind;
            StepShortcut.Shortcut = step.Kind == K20ActionKind.Key ? step.Value : "";
            StepValue.Text = step.Kind != K20ActionKind.Key ? step.Value : "";
            if (step.Kind == K20ActionKind.MicrophoneMute)
                LoadMicrophones(step.Value);
            StepDelay.Text = step.DelayAfterMs.ToString();
        }
        ErrorText.Text = "";
        RefreshControls();
    }

    private void StepKind_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (StepValue is null || StepKind.SelectedValue is not K20ActionKind kind)
            return;
        StepValue.Clear();
        StepShortcut.Shortcut = "";
        var action = new K20Action(kind);
        bool textValue = action.IsMouse || kind == K20ActionKind.Launch;
        StepShortcut.Visibility = kind == K20ActionKind.Key ? Visibility.Visible : Visibility.Collapsed;
        StepValue.Visibility = ValueLabel.Visibility = textValue ? Visibility.Visible : Visibility.Collapsed;
        BrowseStep.Visibility = kind == K20ActionKind.Launch ? Visibility.Visible : Visibility.Collapsed;
        ValueLabel.Text = action.IsMouse ? "Модификаторы мыши, например Ctrl+Shift" : "Путь к .exe";
        StepMicrophone.Visibility = kind == K20ActionKind.MicrophoneMute ? Visibility.Visible : Visibility.Collapsed;
        if (kind == K20ActionKind.MicrophoneMute)
            LoadMicrophones("");
    }

    private void LoadMicrophones(string id)
    {
        StepMicrophone.ItemsSource = MicrophoneAudio.Choices(id);
        StepMicrophone.SelectedValue = id;
    }

    private void RefreshControls()
    {
        int index = StepsList.SelectedIndex;
        StepEditor.IsEnabled = RemoveStep.IsEnabled = index >= 0;
        MoveUp.IsEnabled = index > 0;
        MoveDown.IsEnabled = index >= 0 && index < rows.Count - 1;
        AddStep.IsEnabled = rows.Count < K20Action.MaximumChainSteps;
    }

    private void Add_Click(object sender, RoutedEventArgs args)
    {
        var row = new StepRow(new(K20ActionKind.Key));
        rows.Add(row);
        StepsList.SelectedItem = row;
        StepsList.ScrollIntoView(row);
    }

    private void Remove_Click(object sender, RoutedEventArgs args)
    {
        if (editing is null)
            return;
        int index = StepsList.SelectedIndex;
        editing = null;
        rows.RemoveAt(index);
        StepsList.SelectedIndex = Math.Min(index, rows.Count - 1);
        RefreshControls();
    }

    private void Move_Click(object sender, RoutedEventArgs args)
    {
        StoreStep();
        int index = StepsList.SelectedIndex;
        int target = index + int.Parse((string)((Button)sender).Tag);
        if (index >= 0 && target >= 0 && target < rows.Count)
        {
            rows.Move(index, target);
            StepsList.SelectedIndex = target;
            StepsList.ScrollIntoView(rows[target]);
        }
        RefreshControls();
    }

    private void Browse_Click(object sender, RoutedEventArgs args)
    {
        var picker = new OpenFileDialog { Filter = "Исполняемые файлы (*.exe)|*.exe" };
        if (picker.ShowDialog(this) == true)
            StepValue.Text = picker.FileName;
    }

    private void Done_Click(object sender, RoutedEventArgs args)
    {
        StoreStep();
        if (rows.Count == 0)
        {
            ErrorText.Text = "Добавьте хотя бы один шаг.";
            return;
        }
        var invalid = rows.FirstOrDefault(row => !row.Step.IsValid());
        if (invalid is not null)
        {
            StepsList.SelectedItem = invalid;
            ErrorText.Text = $"Проверьте действие в шаге {StepsList.SelectedIndex + 1} и паузу от 0 до {K20ChainStep.MaximumDelay} мс.";
            return;
        }
        Result = rows.Select(row => row.Step).ToArray();
        DialogResult = true;
    }
}
