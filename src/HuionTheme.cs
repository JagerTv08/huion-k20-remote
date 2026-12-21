using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace HuionVolume;

internal sealed class HuionTheme
{
    internal Color Canvas { get; }
    internal Color Panel { get; }
    internal Color Control { get; }
    internal Color Outline { get; }
    internal Color Text { get; }
    internal Color Muted { get; }
    internal Color Accent { get; }
    internal Color Selection { get; }
    internal bool IsLight { get; }
    private readonly Color ink;
    private readonly Color accentOutline;
    private readonly Color thumb;
    private readonly K20PickerStyle style;

    internal HuionTheme(K20PickerStyle style)
    {
        this.style = style;
        Canvas = Read(style.BackgroundColor);
        IsLight = BestInk(Canvas) == Colors.Black;
        ink = IsLight ? Colors.Black : Colors.White;
        Panel = Blend(Canvas, ink, .055);
        Control = Blend(Canvas, ink, .11);
        Outline = Blend(Canvas, ink, .25);
        Text = MatchContrast(Read(IsLight ? "#141D26" : "#ECF1F6"), Control);
        Muted = MatchContrast(Blend(Text, Control, .26), Control);
        Accent = LegibleColor(style.AccentColor ?? (IsLight ? "#175B75" : "#9BDFF0"));
        Selection = Blend(Panel, Accent, .22);
        accentOutline = Blend(Outline, Accent, .43);
        thumb = Blend(Canvas, ink, .44);
    }

    internal Color LegibleColor(string color) => MatchContrast(Read(color), Control);

    internal void Apply(ResourceDictionary surface)
    {
        surface["Canvas"] = Brush(Canvas);
        surface["Panel"] = Brush(Panel);
        surface["Control"] = Brush(Control);
        surface["Inset"] = Brush(Blend(Canvas, IsLight ? Colors.White : Colors.Black, .12));
        surface["Outline"] = Brush(Outline);
        surface["Text"] = Brush(Text);
        surface["Muted"] = Brush(Muted);
        surface["Accent"] = Brush(Accent);
        surface["OnAccent"] = Brush(BestInk(Accent));
        surface["Selection"] = Brush(Selection);
        surface["SelectionOutline"] = Brush(accentOutline);
        surface["ScrollThumb"] = Brush(thumb);
        surface["Assigned"] = Brush(Blend(Control, Accent, .28));
        surface["DangerText"] = Brush(LegibleColor(IsLight ? "#861C42" : "#FFB5C9"));
        surface["Radius"] = new CornerRadius(style.Radius);
        surface["SmallRadius"] = new CornerRadius(Math.Round(style.Radius * .70));
        surface["KeyNumberVisibility"] = style.KeyNumbers ? Visibility.Visible : Visibility.Hidden;
        surface["HudOpacity"] = style.OverlayOpacity / 100d;
        surface["Stage"] = Brush(Blend(Canvas, IsLight ? Colors.White : Colors.Black, .26));
        surface["Dots"] = WithAlpha(ink, 28);
        surface["Shell"] = Brush(Blend(Canvas, Read("#25282E"), .85));
        surface["KeyIdle"] = Brush(Blend(Canvas, Read("#333841"), .90));
        surface["KeyAssigned"] = Brush(Blend(Read("#343B45"), Accent, .22));
        surface["KeyLegend"] = Brush(Read("#F5F7FA"));
        surface["KeyActive"] = Brush(MatchContrast(Accent, Read("#343B45")));
        surface["DialLight"] = Blend(Read("#5F666F"), Accent, .1);
        surface["DialMid"] = Read("#353A42");
        surface["DialDark"] = Read("#23262D");
    }

    internal void ApplyPicker(FrameworkElement element, K20PickerStyle style)
    {
        var surface = element.Resources;
        surface["Radius"] = new CornerRadius(style.Radius);
        surface["SmallRadius"] = new CornerRadius(Math.Round(style.Radius * .70));
        surface["PickerBackground"] = WithAlpha(Canvas, (byte)Math.Round(style.OpacityPercent * 255 / 100.0));
        surface["PickerOutline"] = WithAlpha(ink, 46);
        surface["PickerRow"] = WithAlpha(ink, 13);
        surface["PickerRowOutline"] = WithAlpha(ink, 20);
        surface["PickerSelection"] = WithAlpha(Accent, 47);
        surface["PickerSelectionOutline"] = WithAlpha(Accent, 148);
        surface["PickerIconBackground"] = WithAlpha(Colors.Black, IsLight ? (byte)19 : (byte)49);
        surface["PickerText"] = Brush(Text);
        surface["PickerMuted"] = Brush(Muted);
        surface["PickerAccent"] = Brush(Accent);
        surface["PickerScrollThumb"] = Brush(thumb);
        TextElement.SetFontSize(element, style.TextSize);
    }

    private static Color Read(string color) => (Color)ColorConverter.ConvertFromString(color);
    private static SolidColorBrush Brush(Color color) => new(color);
    private static SolidColorBrush WithAlpha(Color color, byte alpha) =>
        new(Color.FromArgb(alpha, color.R, color.G, color.B));

    private static Color Blend(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    private static Color MatchContrast(Color color, Color background)
    {
        var target = BestInk(background);
        for (int step = 0; step < 8; step++)
        {
            if (Contrast(color, background) >= 4.5)
                return color;
            color = Blend(color, target, .22);
        }
        return target;
    }

    private static Color BestInk(Color background) => Luminance(background) >= .179 ? Colors.Black : Colors.White;

    private static double Contrast(Color left, Color right)
    {
        double l = Luminance(left);
        double r = Luminance(right);
        return (Math.Max(l, r) + .05) / (Math.Min(l, r) + .05);
    }

    private static double Luminance(Color color) => .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;
}
