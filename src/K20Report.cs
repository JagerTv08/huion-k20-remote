using System;

namespace HuionVolume;

// The Linux K20 HID driver documents the USB report layout. The app reads
// this vendor collection exclusively and never subscribes to general keyboard input.
internal readonly record struct K20Report(int Direction, uint? ButtonState)
{
    internal const int Length = 12;
    internal const int ButtonCount = 19;
    private const uint ButtonMask = (1u << ButtonCount) - 1;

    internal static K20Report? Decode(ReadOnlySpan<byte> report)
    {
        if (report.Length != Length || report[0] != 8)
            return null;

        if (report[1] == 0xF1)
            return report[5] switch
            {
                1 => new K20Report(1, null),
                2 => new K20Report(-1, null),
                _ => null
            };

        return new K20Report(0, ((uint)report[4] | ((uint)report[5] << 8) | ((uint)report[6] << 16)) & ButtonMask);
    }
}
