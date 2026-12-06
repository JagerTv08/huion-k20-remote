using System;

namespace HuionVolume;

internal sealed class K20BrightnessFeedback(TimeProvider clock)
{
    private long? activity;
    private bool mutedPulse;

    internal void ShowVolume(bool muted = false)
    {
        activity = clock.GetTimestamp();
        mutedPulse = muted;
    }
    internal void Clear() => activity = null;

    internal TimeSpan Remaining(K20Preferences settings)
    {
        if (!settings.FollowVolume || activity is not long started)
            return TimeSpan.Zero;
        TimeSpan duration = mutedPulse ? TimeSpan.FromMilliseconds(650) : TimeSpan.FromSeconds(settings.FeedbackSeconds);
        var remaining = duration - clock.GetElapsedTime(started);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal int Level(K20Preferences settings, int? volume) =>
        volume is int percent && Remaining(settings) > TimeSpan.Zero
            ? (mutedPulse ? 0 : K20Preferences.LevelForVolume(percent))
            : settings.Brightness;
}
