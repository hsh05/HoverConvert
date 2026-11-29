using System.Windows.Media;
using HoverConvert.UI;

namespace HoverConvert.Tests;

public class ThemeTests
{
    [Theory]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#0078D4")]
    [InlineData("#FFFF00")]
    [InlineData("#0000FF")]
    [InlineData("#808080")]
    public void Any_accent_stays_readable(string hex)
    {
        var accent = (Color)ColorConverter.ConvertFromString(hex);
        foreach (bool dark in new[] { true, false })
        {
            var (onSurface, fill) = Theme.AccentColors(accent, dark);
            Assert.True(Theme.Contrast(onSurface, Theme.SurfaceWorstCase(dark)) >= 4.5, $"{onSurface}, dark={dark}");
            Assert.True(Theme.Contrast(fill, Colors.White) >= 3, $"fill {fill}");
        }
    }

    [Fact]
    public void Already_readable_accent_is_unchanged()
    {
        var blue = Color.FromRgb(0x00, 0x50, 0xA0);
        Assert.Equal((blue, blue), Theme.AccentColors(blue, dark: false));
    }
}
