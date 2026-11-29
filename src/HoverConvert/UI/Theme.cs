using System.Windows;
using System.Windows.Media;
using HoverConvert.Conversion;
using Microsoft.Win32;

namespace HoverConvert.UI;

/// <summary>Colors that follow the Windows light/dark setting and accent color.</summary>
public static class Theme
{
    public static bool IsDark
    {
        get
        {
            try
            {
                return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                                         "AppsUseLightTheme", 1) is int v && v == 0;
            }
            catch { return false; }
        }
    }

    public static Color Accent
    {
        get
        {
            try
            {
                // DWM stores the accent as 0xAABBGGRR.
                if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
                    return Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
            }
            catch { }
            return Color.FromRgb(0x00, 0x78, 0xD4);
        }
    }

    public static Color CategoryColor(Category c) => c switch
    {
        Category.Document => Color.FromRgb(0x3B, 0x82, 0xF6),
        Category.Image => Color.FromRgb(0x10, 0xB9, 0x81),
        Category.Audio => Color.FromRgb(0xF5, 0x9E, 0x0B),
        Category.Video => Color.FromRgb(0xEF, 0x44, 0x5F),
        _ => Accent
    };

    /// <summary>Puts the theme brushes into a window's resources (used via DynamicResource in XAML).</summary>
    public static void Apply(ResourceDictionary r)
    {
        bool dark = IsDark;
        r["SurfaceBrush"] = Frozen(dark ? Color.FromArgb(0xF2, 0x20, 0x20, 0x24) : Color.FromArgb(0xF7, 0xFB, 0xFB, 0xFC));
        r["SurfaceAltBrush"] = Frozen(dark ? Color.FromArgb(0xFF, 0x2C, 0x2C, 0x32) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        r["BackdropBrush"] = Frozen(dark ? Color.FromArgb(0xB8, 0x18, 0x18, 0x1C) : Color.FromArgb(0xC8, 0xF3, 0xF3, 0xF6));
        r["StrokeBrush"] = Frozen(dark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x26, 0x00, 0x00, 0x00));
        r["TextBrush"] = Frozen(dark ? Color.FromRgb(0xF3, 0xF3, 0xF5) : Color.FromRgb(0x1B, 0x1B, 0x1F));
        r["SubtleTextBrush"] = Frozen(dark ? Color.FromRgb(0xA8, 0xA8, 0xB2) : Color.FromRgb(0x5F, 0x5F, 0x6B));
        var (accent, fill) = AccentColors(Accent, dark);
        r["AccentBrush"] = Frozen(accent);
        r["AccentFillBrush"] = Frozen(fill);
        r["SuccessBrush"] = Frozen(Color.FromRgb(0x10, 0xB9, 0x81));
        r["ErrorBrush"] = Frozen(Color.FromRgb(0xEF, 0x44, 0x44));
        r["TrackBrush"] = Frozen(dark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
    }

    /// <summary>
    /// The user's accent can be any color, even black or white. Returns a variant readable on the toast surface
    /// (links, spinner, progress) and one dark enough to sit behind a white icon.
    /// </summary>
    public static (Color OnSurface, Color Fill) AccentColors(Color accent, bool dark) =>
        (EnsureContrast(accent, SurfaceWorstCase(dark), 4.5), EnsureContrast(accent, Colors.White, 3));

    /// <summary>The slightly translucent surface at its least favorable: dark over white, or light over black.</summary>
    public static Color SurfaceWorstCase(bool dark) =>
        dark ? Color.FromRgb(0x2C, 0x2C, 0x30) : Color.FromRgb(0xF3, 0xF3, 0xF4);

    /// <summary>WCAG contrast ratio, from 1 (identical) to 21 (black on white).</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Lin(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    /// <summary>Blends toward white (on dark) or black (on light) only as far as needed to reach the ratio.</summary>
    private static Color EnsureContrast(Color color, Color background, double ratio)
    {
        byte target = Contrast(Colors.White, background) >= Contrast(Colors.Black, background) ? (byte)255 : (byte)0;
        var result = color;
        for (int i = 1; i <= 20 && Contrast(result, background) < ratio; i++)
        {
            byte Mix(byte v) => (byte)Math.Round(v + (target - v) * i / 20.0);
            result = Color.FromRgb(Mix(color.R), Mix(color.G), Mix(color.B));
        }
        return result;
    }

    public static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
