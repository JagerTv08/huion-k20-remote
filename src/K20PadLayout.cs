using System.Windows;
using System.Windows.Controls;

namespace HuionVolume;

internal static class K20PadLayout
{
    internal static void Place(FrameworkElement cell, int index)
    {
        Grid.SetRow(cell, index < 16 ? index / 4 : 4);
        Grid.SetColumn(cell, index < 16 ? index % 4 : (index - 16) * 2);
        Grid.SetRowSpan(cell, index == 15 ? 2 : 1);
        Grid.SetColumnSpan(cell, index == 16 ? 2 : 1);
    }
}
