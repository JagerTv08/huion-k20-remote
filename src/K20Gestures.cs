using System;

namespace HuionVolume;

internal enum K20CenterAction { None, Single, Double, ShowGuide, HideGuide }

internal sealed class K20CenterGesture(TimeProvider clock)
{
    internal static readonly TimeSpan DoubleGap = TimeSpan.FromMilliseconds(280);
    internal static readonly TimeSpan HoldDelay = TimeSpan.FromMilliseconds(520);
    private long? pressedAt;
    private long? releasedAt;
    private bool secondPress;
    private bool showingGuide;

    internal bool NeedsTicks => releasedAt.HasValue || (pressedAt.HasValue && !showingGuide);

    internal K20CenterAction SetPressed(bool pressed)
    {
        if (pressed == pressedAt.HasValue)
            return K20CenterAction.None;

        if (pressed)
        {
            var scheduled = Tick();
            secondPress = releasedAt.HasValue;
            releasedAt = null;
            pressedAt = clock.GetTimestamp();
            return scheduled;
        }

        TimeSpan duration = clock.GetElapsedTime(pressedAt!.Value);
        pressedAt = null;
        if (showingGuide)
        {
            showingGuide = false;
            return K20CenterAction.HideGuide;
        }

        if (duration >= HoldDelay)
            return K20CenterAction.None;

        if (secondPress)
            return K20CenterAction.Double;

        releasedAt = clock.GetTimestamp();
        return K20CenterAction.None;
    }

    internal K20CenterAction Tick()
    {
        if (pressedAt is long press && !showingGuide && clock.GetElapsedTime(press) >= HoldDelay)
        {
            showingGuide = true;
            return K20CenterAction.ShowGuide;
        }
        if (releasedAt is long release && clock.GetElapsedTime(release) >= DoubleGap)
        {
            releasedAt = null;
            return K20CenterAction.Single;
        }
        return K20CenterAction.None;
    }

    internal void Reset()
    {
        pressedAt = null;
        releasedAt = null;
        secondPress = false;
        showingGuide = false;
    }
}

internal sealed class K20WheelSpeed(TimeProvider clock)
{
    private static readonly int[] FastGaps = [65, 105, 145, 190, 240];
    private long? previousTick;
    private int previousDirection;

    internal int Step(int direction, int slow, int fast, int sensitivity = 3)
    {
        bool quick = previousTick is long timestamp && direction == previousDirection &&
            clock.GetElapsedTime(timestamp).TotalMilliseconds <= FastGaps[sensitivity - 1];
        previousTick = clock.GetTimestamp();
        previousDirection = direction;
        return quick ? fast : slow;
    }

    internal void Reset() => previousTick = null;
}
