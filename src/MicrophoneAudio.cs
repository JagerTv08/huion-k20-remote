using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace HuionVolume;

internal sealed record MicrophoneChoice(string Id, string Name);
internal sealed record MicrophoneState(string Name, bool Muted);

internal static class MicrophoneAudio
{
    private const int Capture = 1;
    private const uint Active = 1;
    private static readonly AudioPropertyKey FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly object ToggleLock = new();

    internal static IReadOnlyList<MicrophoneChoice> Choices(string? selected)
    {
        var choices = new List<MicrophoneChoice> { new("", "Микрофон Windows по умолчанию") };
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(Capture, Active, out var devices));
                try
                {
                    Marshal.ThrowExceptionForHR(devices.GetCount(out uint count));
                    for (uint index = 0; index < count; index++)
                    {
                        if (devices.Item(index, out var device) < 0)
                            continue;
                        try
                        {
                            if (device.GetId(out string id) >= 0)
                                choices.Add(new(id, DeviceName(device)));
                        }
                        finally { Marshal.ReleaseComObject(device); }
                    }
                }
                finally { Marshal.ReleaseComObject(devices); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (COMException) { }

        if (!string.IsNullOrEmpty(selected) && !choices.Exists(choice => choice.Id == selected))
            choices.Add(new(selected, "Сохранённый микрофон недоступен"));
        return choices;
    }

    internal static MicrophoneState Read(string id) => Access(id, toggle: false);

    internal static MicrophoneState Toggle(string id)
    {
        lock (ToggleLock)
            return Access(id, toggle: true);
    }

    private static MicrophoneState Access(string id, bool toggle)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            int hr = id.Length == 0 ? enumerator.GetDefaultAudioEndpoint(Capture, 0, out var device)
                : enumerator.GetDevice(id, out device);
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                var endpoint = (IMMEndpoint)device;
                Marshal.ThrowExceptionForHR(endpoint.GetDataFlow(out int flow));
                Marshal.ThrowExceptionForHR(device.GetState(out uint state));
                if (flow != Capture || state != Active)
                    throw new COMException("Микрофон недоступен.");

                Marshal.ThrowExceptionForHR(device.Activate(typeof(IAudioEndpointVolume).GUID, 23, IntPtr.Zero, out var volumeObject));
                try
                {
                    var volume = (IAudioEndpointVolume)volumeObject;
                    Marshal.ThrowExceptionForHR(volume.GetMute(out bool muted));
                    if (toggle)
                    {
                        Marshal.ThrowExceptionForHR(volume.SetMute(!muted, Guid.Empty));
                        Marshal.ThrowExceptionForHR(volume.GetMute(out muted));
                    }
                    return new(DeviceName(device), muted);
                }
                finally { Marshal.ReleaseComObject(volumeObject); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private static string DeviceName(IMMDevice device)
    {
        const string fallback = "Микрофон";
        if (device.OpenPropertyStore(0, out var properties) < 0)
            return fallback;
        try
        {
            if (properties.GetValue(FriendlyName, out var value) < 0)
                return fallback;
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Value) ?? fallback : fallback; }
            finally { PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(properties); }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref AudioPropertyValue value);
}
