using System;

namespace HuionVolume;

internal readonly record struct K20Report(int Direction, uint? ButtonState)
{
    internal const int Length = 12;
    internal const int ButtonCount = 19;
    private const uint ButtonMask = (1u << ButtonCount) - 1;

    internal static K20Report? Decode(ReadOnlySpan<byte> report) =>
        report.Length == Length && report[0] == 8 ? DecodePayload(report[1..]) : null;

    internal static K20Report? DecodeBluetooth(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != Length + 2 || frame[0] != 0x55 || frame[1] != 0x54 ||
            frame[2] is not (0xf1 or 0xe0))
            return null;

        var payload = frame[2..^1];
        int sum = 0;
        foreach (byte value in payload)
            sum += value;
        return unchecked((byte)sum) == frame[^1] ? DecodePayload(payload) : null;
    }

    private static K20Report? DecodePayload(ReadOnlySpan<byte> data)
    {
        if (data[0] == 0xf1)
            return data[4] switch
            {
                1 => new K20Report(1, null),
                2 => new K20Report(-1, null),
                _ => null
            };
        return new K20Report(0, ((uint)data[3] | ((uint)data[4] << 8) | ((uint)data[5] << 16)) & ButtonMask);
    }
}
