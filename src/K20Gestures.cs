using System;
using System.Collections.Generic;
using System.Linq;

namespace HuionVolume;

internal enum K20CenterAction { None, Single, Double, Triple, ShowGuide, HideGuide }

internal sealed class K20CenterGesture(TimeProvider clock)
{
    internal static readonly TimeSpan DoubleGap = TimeSpan.FromMilliseconds(280);
    internal static readonly TimeSpan HoldDelay = TimeSpan.FromMilliseconds(520);
    private long? pressedAt;
    private long? releasedAt;
    private int clicks;
    private bool showingGuide;

    internal bool NeedsTicks => releasedAt.HasValue || (pressedAt.HasValue && !showingGuide);

    internal K20CenterAction SetPressed(bool pressed)
    {
        if (pressed == pressedAt.HasValue)
            return K20CenterAction.None;

        if (pressed)
        {
            var scheduled = Tick();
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
        {
            clicks = 0;
            return K20CenterAction.None;
        }

        if (++clicks == 3)
        {
            clicks = 0;
            return K20CenterAction.Triple;
        }

        releasedAt = clock.GetTimestamp();
        return K20CenterAction.None;
    }

    internal K20CenterAction Tick()
    {
        if (pressedAt is long press && !showingGuide && clock.GetElapsedTime(press) >= HoldDelay)
        {
            clicks = 0;
            showingGuide = true;
            return K20CenterAction.ShowGuide;
        }
        if (releasedAt is long release && clock.GetElapsedTime(release) >= DoubleGap)
        {
            releasedAt = null;
            var action = clicks == 2 ? K20CenterAction.Double : K20CenterAction.Single;
            clicks = 0;
            return action;
        }
        return K20CenterAction.None;
    }

    internal void Reset()
    {
        pressedAt = null;
        releasedAt = null;
        clicks = 0;
        showingGuide = false;
    }
}

internal sealed class K20PadGestures(TimeProvider clock)
{
    private sealed record HeldPad(long StartedAt, K20Action? Tap, K20Action Hold);
    private readonly Dictionary<int, HeldPad> pending = new();

    internal bool NeedsTicks => pending.Count != 0;

    internal List<K20Action> Update(uint previous, uint current, Profile profile)
    {
        var actions = new List<K20Action>();
        for (int index = 0; index < K20Action.PadKeys; index++)
        {
            uint bit = 1u << index;
            if (((previous ^ current) & bit) == 0)
                continue;

            if ((current & bit) == 0)
            {
                if (pending.Remove(index, out var saved))
                {
                    var completed = IsLong(saved) ? saved.Hold : saved.Tap;
                    if (completed is not null)
                        actions.Add(completed);
                }
                continue;
            }

            var tap = profile.ActionFor(index);
            if (profile.HoldActionFor(index) is { Kind: not K20ActionKind.None } hold)
                pending.Add(index, new(clock.GetTimestamp(), tap, hold));
            else if (tap is not null)
                actions.Add(tap);
        }
        return actions;
    }

    internal List<K20Action> Tick()
    {
        var ready = pending.Where(item => IsLong(item.Value)).ToArray();
        foreach (var item in ready)
            pending.Remove(item.Key);
        return ready.Select(item => item.Value.Hold).ToList();
    }

    internal void Reset() => pending.Clear();

    private bool IsLong(HeldPad pad) => clock.GetElapsedTime(pad.StartedAt) >= K20CenterGesture.HoldDelay;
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
