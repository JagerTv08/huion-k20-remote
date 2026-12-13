using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace HuionVolume;

internal static class OverlayInput
{
    internal static void PassThrough(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        const int extendedStyle = -20;
        const int transparentAndNoActivate = 0x08000020;
        SetWindowLong(handle, extendedStyle, GetWindowLong(handle, extendedStyle) | transparentAndNoActivate);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", ExactSpelling = true)]
    private static extern int SetWindowLong(IntPtr handle, int index, int value);
}
