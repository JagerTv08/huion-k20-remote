using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace HuionVolume;

public partial class K20ChainDialog : Window
{
    private sealed record KindChoice(K20ActionKind Kind, string Label);

    private sealed class StepRow(K20ChainStep step) : INotifyPropertyChanged
    {
        internal K20ChainStep Step { get; private set; } = step;
        public string Label => Step.Kind == K20ActionKind.Key && Step.Value.Length == 0 ? "Сочетание клавиш"
            : K20Action.Describe(Step.Action);
        public string Symbol => K20Symbols.Glyph(Step.Kind);
        public string Timing => Step.DelayAfterMs switch
        {
            0 => "Без паузы",
            < 0 or > K20ChainStep.MaximumDelay => "Проверьте паузу",
            _ => $"Пауза {Step.DelayAfterMs} мс"
        };
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Save(K20ChainStep value)
        {
            Step = value;
            PropertyChanged?.Invoke(this, new(null));
        }
    }

    private readonly ObservableCollection<StepRow> rows;
    private StepRow? editing;
    private StepRow? dragged;
    private Point dragOrigin;
    private int dragIndex = -1;
    private bool loading;
    internal K20ChainStep[]? Result { get; private set; }

    internal K20ChainDialog(K20ChainStep[]? steps)
    {
        rows = new((steps ?? []).Select(step => new StepRow(step)));
        InitializeComponent();
        StepShortcut.Recorded += StoreStep;
        StepValue.TextChanged += (_, _) => { if (!loading) StoreStep(); };
        StepKind.ItemsSource = Enum.GetValues<K20ActionKind>().Where(K20ChainStep.Supports)
            .Select(kind => new KindChoice(kind, K20Action.LabelFor(kind))).ToArray();
        StepsList.ItemsSource = rows;
        StepsList.SelectedIndex = rows.Count == 0 ? -1 : 0;
        RefreshControls();
    }

    private void StoreStep()
    {
        if (loading || editing is null || StepKind.SelectedValue is not K20ActionKind kind)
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
            loading = true;
            StepKind.SelectedValue = step.Kind;
            StepShortcut.Shortcut = step.Kind == K20ActionKind.Key ? step.Value : "";
            StepValue.Text = step.Kind != K20ActionKind.Key ? step.Value : "";
            if (step.Kind == K20ActionKind.MicrophoneMute)
                LoadMicrophones(step.Value);
            StepDelay.Text = step.DelayAfterMs.ToString();
            loading = false;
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
        if (!loading) StoreStep();
    }

    private void StepDelay_Changed(object sender, TextChangedEventArgs args)
    {
        if (!loading) StoreStep();
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        dragOrigin = e.GetPosition(StepsList);
        dragIndex = IndexAt(e.OriginalSource);
    }

    private int IndexAt(object source) =>
        source is DependencyObject child && ItemsControl.ContainerFromElement(StepsList, child) is ListBoxItem row
            ? StepsList.ItemContainerGenerator.IndexFromContainer(row) : -1;

    private void DragStep(object sender, MouseEventArgs e)
    {
        if (dragged != null || e.LeftButton != MouseButtonState.Pressed || dragIndex < 0 || dragIndex >= rows.Count ||
            (e.GetPosition(StepsList) - dragOrigin).Length < SystemParameters.MinimumVerticalDragDistance) return;
        StoreStep();
        dragged = rows[dragIndex];
        StepsList.ReleaseMouseCapture();
        try { DragDrop.DoDragDrop(StepsList, new DataObject("HuionVolume.K20Step", "step"), DragDropEffects.Move); }
        finally { dragged = null; dragIndex = -1; }
    }

    private void OverStep(object sender, DragEventArgs e)
    {
        e.Effects = dragged is null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    private void DropStep(object sender, DragEventArgs e)
    {
        if (dragged is null) return;
        int target = IndexAt(e.OriginalSource);
        MoveStep(rows.IndexOf(dragged), target < 0 ? rows.Count - 1 : target);
        e.Handled = true;
    }

    private void LoadMicrophones(string id)
    {
        StepMicrophone.ItemsSource = MicrophoneAudio.Choices(id);
        StepMicrophone.SelectedValue = id;
    }

    private void RefreshControls()
    {
        int index = StepsList.SelectedIndex;
        CurrentStep.Text = index < 0 ? "Добавьте первый шаг" : $"Шаг {index + 1} из {rows.Count}";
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
        int index = StepsList.SelectedIndex;
        int target = index + int.Parse((string)((Button)sender).Tag);
        MoveStep(index, target);
    }

    internal void MoveStep(int index, int target)
    {
        if (index >= 0 && index < rows.Count && target >= 0 && target < rows.Count)
        {
            StoreStep();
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
