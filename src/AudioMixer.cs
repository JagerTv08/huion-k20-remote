using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HuionVolume;

internal record SessionLevel(string Executable, float Level, bool Muted);

internal record VolumeResult(IReadOnlyList<SessionLevel> Levels, int Errors)
{
    internal int? Minimum => Levels.Count == 0 ? null : ToPercent(Levels.Min(item => item.Level));
    internal int? Maximum => Levels.Count == 0 ? null : ToPercent(Levels.Max(item => item.Level));
    internal bool IsMuted => Levels.Count > 0 && Levels.All(item => item.Muted);
    internal string Display => Minimum == Maximum ? $"{Minimum}%" : $"{Minimum}–{Maximum}%";

    internal static int ToPercent(float level) => (int)Math.Round(level * 100, MidpointRounding.AwayFromZero);
}

internal sealed class AudioMuteToggle
{
    // Remember only sessions this toggle muted, so a session that was already
    // muted in Windows keeps that setting when the pult restores sound.
    internal Dictionary<string, HashSet<string>> MutedSessions { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal VolumeResult Toggle(string executable) => AudioMixer.ToggleMute(executable, MutedSessions);
}

internal sealed class WheelVolumeSteps
{
    private int minimum;
    private int maximum = 100;
    private int offset;

    internal void Add(int points)
    {
        // Preserve clamping at each end stop even if the next detent reverses direction.
        minimum = Math.Clamp(minimum + points, 0, 100);
        maximum = Math.Clamp(maximum + points, 0, 100);
        offset = minimum == maximum ? 0 : offset + points;
    }

    internal float Apply(float current) =>
        Math.Clamp(current + offset / 100f, minimum / 100f, maximum / 100f);
}

internal static class AudioMixer
{
    private const int Render = 0;
    private const uint ActiveDevice = 1;
    private const uint AllComContexts = 23;
    private const int ExpiredSession = 2;
    private const uint QueryLimitedProcessInformation = 0x1000;
    private const int InsufficientBuffer = 122;
    private const int LongPathCapacity = 32_768;
    private static readonly Guid EventContext = new("A898349D-1290-41CC-B51D-B442634AFCA2");

    private sealed record AudioSession(IAudioSessionControl Control, ISimpleAudioVolume Volume,
        string Path, float Initial, bool Muted, string? Instance);

    internal static VolumeResult Read(string executable) => Visit(executable, null);
    internal static VolumeResult ReadApplications() => Visit(null, null);
    internal static VolumeResult Adjust(string executable, int points) =>
        Visit(executable, current => Math.Clamp(current + points / 100f, 0, 1));
    internal static VolumeResult Adjust(string executable, WheelVolumeSteps steps) =>
        Visit(executable, steps.Apply);
    internal static VolumeResult Set(string executable, int percent) =>
        Visit(executable, _ => Math.Clamp(percent, 0, 100) / 100f);
    internal static VolumeResult ToggleMute(string executable, Dictionary<string, HashSet<string>> memory) =>
        Visit(executable, null, memory);

    internal static bool Matches(string target, string actual) =>
        string.Equals(Path.IsPathFullyQualified(target) ? actual : Path.GetFileName(actual),
            target, StringComparison.OrdinalIgnoreCase);

    internal static string? ReadExecutable(int pid)
    {
        using var process = OpenProcess(QueryLimitedProcessInformation, false, pid);
        if (process.IsInvalid)
            return null;

        // Query the executable directly instead of enumerating loaded modules for each audio session.
        var path = new StringBuilder(260);
        int size = path.Capacity;
        if (QueryFullProcessImageName(process, 0, path, ref size))
            return path.ToString();
        if (Marshal.GetLastWin32Error() != InsufficientBuffer)
            return null;

        path.EnsureCapacity(LongPathCapacity);
        size = path.Capacity;
        return QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags,
        [Out] StringBuilder path, ref int size);

    private static VolumeResult Visit(string? target, Func<float, float>? change,
        Dictionary<string, HashSet<string>>? muteMemory = null)
    {
        var levels = new List<SessionLevel>();
        var processes = new Dictionary<uint, string?>();
        var selected = new List<AudioSession>();
        int errors = 0;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(Render, ActiveDevice, out var devices));
            try
            {
                Marshal.ThrowExceptionForHR(devices.GetCount(out uint count));
                for (uint index = 0; index < count; index++)
                {
                    if (devices.Item(index, out var device) < 0)
                    {
                        errors++;
                        continue;
                    }
                    try
                    {
                        ReadEndpoint(device, target, processes, selected, muteMemory is not null, ref errors);
                    }
                    catch (COMException)
                    {
                        errors++;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(devices);
            }

            // Snapshot every level before writing. Multiple streams can share the same control.
            if (muteMemory is not null && target is not null)
                ApplyMute(target, selected, muteMemory, ref errors);

            foreach (var item in selected)
            {
                float requested = change?.Invoke(item.Initial) ?? item.Initial;
                if (requested != item.Initial && item.Volume.SetMasterVolume(requested, EventContext) < 0)
                {
                    errors++;
                    continue;
                }

                float actual = item.Initial;
                bool muted = item.Muted;
                if ((change is not null && item.Volume.GetMasterVolume(out actual) < 0) ||
                    (muteMemory is not null && item.Volume.GetMute(out muted) < 0))
                {
                    errors++;
                    continue;
                }
                levels.Add(new SessionLevel(item.Path, actual, muted));
            }
        }
        finally
        {
            foreach (var item in selected)
                Marshal.ReleaseComObject(item.Control);
            Marshal.ReleaseComObject(enumerator);
        }
        return new VolumeResult(levels, errors);
    }

    private static void ApplyMute(string target, List<AudioSession> sessions,
        Dictionary<string, HashSet<string>> memory, ref int errors)
    {
        if (sessions.Count == 0)
            return;
        memory.TryGetValue(target, out var previous);
        bool restore = previous is not null && sessions.Any(item =>
            item.Muted && item.Instance is string id && previous.Contains(id));

        bool mute = !restore && sessions.Any(item => !item.Muted);
        var remembered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in sessions)
        {
            if (item.Muted == mute ||
                (restore && (item.Instance is not string id || !previous!.Contains(id))))
                continue;

            if (item.Volume.SetMute(mute, EventContext) < 0)
            {
                if (restore && item.Instance is string unchanged)
                    remembered.Add(unchanged);
                errors++;
                continue;
            }

            if (mute && item.Instance is string instance)
                remembered.Add(instance);
        }

        if (remembered.Count > 0)
            memory[target] = remembered;
        else
            memory.Remove(target);
    }

    private static void ReadEndpoint(IMMDevice device, string? target,
        Dictionary<uint, string?> processes, List<AudioSession> selected, bool needIdentity, ref int errors)
    {
        var managerId = typeof(IAudioSessionManager2).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(managerId, AllComContexts, IntPtr.Zero, out var managerObject));
        try
        {
            var manager = (IAudioSessionManager2)managerObject;
            Marshal.ThrowExceptionForHR(manager.GetSessionEnumerator(out var sessions));
            try
            {
                ReadSessions(sessions, target, processes, selected, needIdentity, ref errors);
            }
            finally
            {
                Marshal.ReleaseComObject(sessions);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(managerObject);
        }
    }

    private static void ReadSessions(IAudioSessionEnumerator sessions, string? target,
        Dictionary<uint, string?> processes, List<AudioSession> selected, bool needIdentity, ref int errors)
    {
        Marshal.ThrowExceptionForHR(sessions.GetCount(out int count));
        for (int index = 0; index < count; index++)
        {
            if (sessions.GetSession(index, out var session) < 0)
            {
                errors++;
                continue;
            }

            bool keepSession = false;
            try
            {
                // A successful single-process identity excludes system and shared sessions.
                if (session is not IAudioSessionControl2 control || control.GetState(out int state) != 0 ||
                    state == ExpiredSession || control.IsSystemSoundsSession() != 1 ||
                    control.GetProcessId(out uint pid) != 0 || pid == 0)
                    continue;

                if (!processes.TryGetValue(pid, out string? path))
                {
                    path = ReadExecutable((int)pid);
                    processes.Add(pid, path);
                }

                if (path is null || (target is not null && !Matches(target, path)))
                    continue;

                if (session is not ISimpleAudioVolume volume || volume.GetMasterVolume(out float initial) < 0 ||
                    volume.GetMute(out bool muted) < 0)
                {
                    errors++;
                    continue;
                }

                string? identity = needIdentity ? ReadIdentity(control) : null;
                if (needIdentity && string.IsNullOrEmpty(identity))
                {
                    errors++;
                    continue;
                }
                selected.Add(new AudioSession(session, volume, path, initial, muted, identity));
                keepSession = true;
            }
            finally
            {
                if (!keepSession)
                    Marshal.ReleaseComObject(session);
            }
        }
    }

    private static string? ReadIdentity(IAudioSessionControl2 control)
    {
        if (control.GetSessionInstanceIdentifier(out IntPtr pointer) < 0 || pointer == IntPtr.Zero)
            return null;
        try
        {
            return Marshal.PtrToStringUni(pointer);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }
}
