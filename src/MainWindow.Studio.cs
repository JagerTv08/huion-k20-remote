using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HuionVolume;

public partial class MainWindow
{
    private static readonly FontFamily Symbols = new("Segoe MDL2 Assets");
    private static readonly K20ActionKind[] Favorites =
    [
        K20ActionKind.MicrophoneMute, K20ActionKind.ToggleMute, K20ActionKind.Key,
        K20ActionKind.PlayPause, K20ActionKind.Chain, K20ActionKind.Launch
    ];

    private void SetUpStudio()
    {
        StudioStage.Visibility = StudioMixer.Visibility = Visibility.Visible;
        StageWidth.Width = new GridLength(.72, GridUnitType.Star);
        StageWidth.MaxWidth = 470;
        Navigation.SizeChanged += (_, e) =>
        {
            Visibility icons = e.NewSize.Width < 423 ? Visibility.Collapsed : Visibility.Visible;
            if (!Equals(Resources["NavigationIconVisibility"], icons)) Resources["NavigationIconVisibility"] = icons;
        };
        mixerWriteTimer.Tick += FlushMixerWrites;
        K20DeviceMap.PadSelected += OpenKey;
        K20DeviceMap.DialSelected += () => OpenKey(CurrentWheelKey);
        K20DeviceMap.ActionDropped += ChooseCommand;
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = RefreshMixer(); };
        Navigation.SelectionChanged += (_, _) =>
        {
            if (!NavAssignments.IsSelected) learnK20Button = false;
            K20DeviceMap.Present(Active, NavAssignments.IsSelected ? k20BindingIndex : -1);
            if (NavVolume.IsSelected) _ = RefreshMixer();
        };
        BuildLibrary();
    }

    private int CurrentWheelKey => IsEditingK20Wheel ? k20BindingIndex : K20Action.PadKeys + 2 * k20WheelMode;

    private void OpenKey(int index)
    {
        NavAssignments.IsSelected = true;
        AssignmentsPage.ScrollToTop();
        SelectK20Binding(index);
    }

    private void WheelLink_Click(object sender, RoutedEventArgs e)
    {
        NavVolume.IsSelected = true;
        VolumePage.ScrollToTop();
    }

    private void CommandSearch_Changed(object sender, TextChangedEventArgs e) => BuildLibrary();

    private void BuildLibrary()
    {
        if (CommandLibrary is null) return;
        string search = CommandSearch.Text.Trim();
        CommandLibrary.Children.Clear();
        var choices = k20BindingIndex >= K20Action.AssignmentCount ? K20QuickChoices : K20Choices;
        foreach (var choice in choices.Where(c => c.Kind != K20ActionKind.None)
            .OrderBy(c => Favorites.Contains(c.Kind) ? Array.IndexOf(Favorites, c.Kind) : Favorites.Length))
        {
            var kind = choice.Kind;
            string name = K20Symbols.Hint(kind);
            if (!($"{name} {choice.Label} {kind}").Contains(search, StringComparison.CurrentCultureIgnoreCase))
                continue;
            var content = new DockPanel { LastChildFill = true };
            var glyph = new TextBlock { Text = K20Symbols.Glyph(kind), FontFamily = Symbols, FontSize = 17,
                Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(ForegroundProperty, "Accent");
            content.Children.Add(glyph);
            content.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = content, Tag = kind, Height = 36, Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(0, 0, 6, 5), ToolTip = choice.Label + " · Можно перетащить на клавишу", HorizontalContentAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(button, choice.Label);
            button.SetResourceReference(BackgroundProperty, "Panel");
            button.Click += (_, _) => ChooseCommand(k20BindingIndex, kind);
            Point origin = default;
            button.PreviewMouseLeftButtonDown += (_, e) => origin = e.GetPosition(button);
            button.PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || !button.IsMouseCaptured) return;
                Vector delta = e.GetPosition(button) - origin;
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                button.ReleaseMouseCapture();
                K20DeviceMap.DragFrom(button, kind);
            };
            CommandLibrary.Children.Add(button);
        }
        CommandsScroll.ScrollToTop();
        CommandEmpty.Visibility = CommandLibrary.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ChooseCommand(int index, K20ActionKind kind)
    {
        if (index == K20Action.PadKeys && IsEditingK20Wheel) index = CurrentWheelKey;
        if (index >= K20Action.AssignmentCount && kind == K20ActionKind.QuickMenu) return;
        OpenKey(index);
        K20BindingAction.SelectedValue = kind;
        Report($"{K20SelectedLabel.Text} · {K20Action.LabelFor(kind)}. Для применения нажмите «Сохранить».");
    }

    private void UpdateGestureCards()
    {
        if (!IsEditingK20Pad) return;
        K20PadTap.Content = Summary("Нажатие", Active.ActionFor(k20BindingIndex));
        K20PadHold.Content = Summary("Удержание", Active.HoldActionFor(k20BindingIndex));

        static StackPanel Summary(string caption, K20Action? action)
        {
            var panel = new StackPanel();
            var title = new TextBlock { Text = caption, FontSize = 12 };
            title.SetResourceReference(ForegroundProperty, "Muted");
            panel.Children.Add(title);
            string label = action switch
            {
                null or { Kind: K20ActionKind.None } => "Не назначено",
                { Label.Length: > 0 } or { Kind: K20ActionKind.Key or K20ActionKind.Launch } => K20Action.Describe(action),
                _ => K20Symbols.Hint(action.Kind)
            };
            panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0),
                ToolTip = label, TextTrimming = TextTrimming.CharacterEllipsis });
            return panel;
        }
    }
}
