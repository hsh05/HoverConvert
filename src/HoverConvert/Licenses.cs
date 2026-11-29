using System.Diagnostics;
using System.IO;
using HoverConvert.UI;

namespace HoverConvert;

/// <summary>License texts of the bundled components, embedded so the single exe always carries them.</summary>
public static class Licenses
{
    private const string FileName = "THIRD-PARTY-NOTICES.txt";

    public static Stream OpenNotices() =>
        typeof(Licenses).Assembly.GetManifestResourceStream(FileName)
        ?? throw new InvalidOperationException("The license notices are missing from this build.");

    /// <summary>Writes the notices next to the log and opens them in the default text editor.</summary>
    public static void Show()
    {
        try
        {
            Directory.CreateDirectory(Log.Directory);
            string path = Path.Combine(Log.Directory, FileName);
            using (var source = OpenNotices())
            using (var file = File.Create(path))
                source.CopyTo(file);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Opening the licenses failed", ex);
            Toasts.Show(ToastKind.Error, "Couldn't open the licenses", ex.Message);
        }
    }
}
