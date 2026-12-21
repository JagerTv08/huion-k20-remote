namespace HuionVolume;

internal static class K20Symbols
{
    internal static string Glyph(K20ActionKind kind) => kind switch
    {
        K20ActionKind.Key => "\uE765",
        K20ActionKind.MicrophoneMute => "\uE720",
        K20ActionKind.Chain => "\uE8FD",
        K20ActionKind.Launch => "\uE8A7",
        K20ActionKind.NextProfile => "\uE8AB",
        K20ActionKind.Louder => "\uE995",
        K20ActionKind.Quieter => "\uE993",
        K20ActionKind.ToggleMute => "\uE74F",
        K20ActionKind.PlayPause => "\uE768",
        K20ActionKind.PreviousTrack => "\uE892",
        K20ActionKind.NextTrack => "\uE893",
        K20ActionKind.LeftClick or K20ActionKind.RightClick or K20ActionKind.MiddleClick
            or K20ActionKind.DoubleClick => "\uE962",
        K20ActionKind.ScrollUp => "\uE74A",
        K20ActionKind.ScrollDown => "\uE74B",
        K20ActionKind.SystemMute => "\uE74F",
        K20ActionKind.SystemVolumeUp => "\uE767",
        K20ActionKind.SystemVolumeDown => "\uE994",
        K20ActionKind.LockScreen => "\uE72E",
        K20ActionKind.SleepComputer => "\uE708",
        K20ActionKind.ShutDownComputer => "\uE7E8",
        K20ActionKind.ShowDesktop => "\uE7F4",
        K20ActionKind.TaskView => "\uE7C4",
        K20ActionKind.StartMenu => "\uE782",
        K20ActionKind.Calculator => "\uE8EF",
        K20ActionKind.ShowGuide => "\uECA5",
        K20ActionKind.QuickMenu => "\uE80A",
        K20ActionKind.ShowWindow => "\uE8B2",
        _ => "\uE710"
    };

    internal static string Hint(K20ActionKind kind) => kind switch
    {
        K20ActionKind.MicrophoneMute => "Микрофон",
        K20ActionKind.Key => "Сочетание клавиш",
        K20ActionKind.PlayPause => "Пуск / пауза",
        K20ActionKind.ToggleMute => "Без звука",
        K20ActionKind.Launch => "Приложение",
        K20ActionKind.Chain => "Цепочка",
        K20ActionKind.SystemMute => "Звук Windows",
        K20ActionKind.SystemVolumeUp => "Windows громче",
        K20ActionKind.SystemVolumeDown => "Windows тише",
        _ => K20Action.LabelFor(kind)
    };
}
