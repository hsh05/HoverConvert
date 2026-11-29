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
        r["AccentBrush"] = Frozen(Accent);
        r["SuccessBrush"] = Frozen(Color.FromRgb(0x10, 0xB9, 0x81));
        r["ErrorBrush"] = Frozen(Color.FromRgb(0xEF, 0x44, 0x44));
        r["TrackBrush"] = Frozen(dark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
    }

    public static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
