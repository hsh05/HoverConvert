using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SkiaSharp;

namespace HoverConvert.Conversion;

/// <summary>Finds the installed font that fits a PDF font name, and how to space it so that lines keep their width.</summary>
internal sealed class FontMatcher : IDisposable
{
    private static readonly HashSet<string> Installed = new(SKFontManager.Default.FontFamilies, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Faces = ReadFaces();
    private readonly Dictionary<(string, bool, bool), (string, bool, bool)> _names = [];
    private readonly Dictionary<(string, bool, bool), SKFont> _fonts = [];

    public (string Family, bool Bold, bool Italic) Match(string? pdfName, bool isBold, bool isItalic)
    {
        var key = (pdfName ?? "", isBold, isItalic);
        if (!_names.TryGetValue(key, out var result)) _names[key] = result = Find(key.Item1, isBold, isItalic);
        return result;
    }

    private static (string, bool, bool) Find(string name, bool bold, bool italic)
    {
        name = Regex.Replace(name, "^[A-Z]{6}\\+", "");
        string low = name.ToLowerInvariant();
        bold |= Regex.IsMatch(low, "bold|black|heavy|demi|[-,]bd|^cmb|^cmssbx|-medi");
        italic |= Regex.IsMatch(low, "italic|oblique|[-,]it$|^cmti|^cmmi|^cmsl|ital$|-slant");

        // Word lists faces such as "Calibri Light" and "Arial Black" as fonts of their own.
        string face = Regex.Replace(Regex.Replace(name, "[-,]", " "), "(?<=[a-z])(?=[A-Z])", " ");
        face = Regex.Replace(face, "( MT| Italic| Oblique| Regular)+$", "");
        if (Faces.ContainsKey(face)) return (face, false, italic);

        string stem = Regex.Replace(name, "[-,].*$", "");
        stem = Regex.Replace(stem, "(PSMT|PS|MT|Std|Pro|LT)$", "");
        stem = Regex.Replace(stem, "(Bold|Italic|Oblique|Regular|Roman)+$", "", RegexOptions.IgnoreCase);
        string spaced = Regex.Replace(stem, "(?<=[a-z])(?=[A-Z])", " ");
        foreach (string c in new[] { name, stem, spaced, spaced + " Pro" })
            if (c.Length > 1 && Installed.TryGetValue(c, out string? family)) return (family, bold, italic);

        string pick =
            Has("courier|mono|consol|^(cm|sf|lm|ec)[a-z]*tt|typewriter|menlo|nimbusmon|code") ? "Courier New" :
            Has("cmmi|cmsy|cmex|msam|msbm|math") ? "Cambria Math" :
            Has("sans") ? "Arial" :
            Has("^(cm|sf|lm|ec)[a-z]+[0-9]+|times|nimbusrom|termes|cmr|cmbx|cmti|cmsl|sfrm|lmroman|minion|garamond|georgia|serif|palatino|bookantiqua|utopia|charter|caslon|baskerville|roman") ? "Times New Roman" :
            Has("calibri|carlito") ? "Calibri" :
            Has("cambria|caladea") ? "Cambria" : "Arial";
        return (pick, bold, italic);

        bool Has(string pattern) => Regex.IsMatch(low, pattern);
    }

    /// <summary>Installed faces that are neither regular, bold nor italic, with their files.</summary>
    private static Dictionary<string, string> ReadFaces()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            foreach (string entry in key?.GetValueNames() ?? [])
            {
                string name = Regex.Replace(entry, @" \((TrueType|OpenType)\)$", "");
                if (Regex.IsMatch(name, " (Light|Semilight|Semibold|Black|Medium|Thin|Narrow)$") && key!.GetValue(entry) is string file)
                    result[name] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);
            }
        }
        catch { }
        return result;
    }

    /// <summary>The font at a size of 1000.</summary>
    public SKFont Font(RunStyle style)
    {
        var key = (style.Font, style.Bold, style.Italic);
        if (_fonts.TryGetValue(key, out var font)) return font;
        var typeface = Faces.TryGetValue(style.Font, out string? file) ? SKTypeface.FromFile(file) : null;
        typeface ??= SKTypeface.FromFamilyName(style.Font, style.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal, style.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        return _fonts[key] = new SKFont(typeface, 1000) { Subpixel = true };
    }

    public double Width(RunStyle style, string text) =>
        Font(style).MeasureText(text) * style.Size / 1000 * (style.VertAlign != 0 ? 0.6 : 1);

    /// <summary>Extra points per character that make these words as wide as they are in the PDF.</summary>
    public double Spacing(RunStyle style, IEnumerable<(string Text, double Width)> words)
    {
        if (style.VertAlign != 0) return 0;
        var font = Font(style);
        double pdf = 0, own = 0;
        int chars = 0;
        foreach (var (text, width) in words)
        {
            if (!font.ContainsGlyphs(text)) continue;
            pdf += width;
            own += Width(style, text);
            chars += text.Length;
        }
        if (chars == 0) return 0;
        return Math.Round(Math.Clamp((pdf - own) / chars, -0.12 * style.Size, 0.25 * style.Size) * 20) / 20;
    }

    public void Dispose()
    {
        foreach (var f in _fonts.Values) f.Dispose();
    }
}
