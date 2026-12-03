using System.IO;
using Microsoft.Win32;

namespace HoverConvert.Conversion;

/// <summary>External programs some conversions need. <see cref="Tool.None"/> means built in.</summary>
public enum Tool { None, LibreOffice, Pandoc, Ffmpeg, Edge }

public static class Tools
{
    private static readonly object Gate = new();
    private static readonly Dictionary<Tool, (string? path, DateTime checkedAt)> Cache = new();
    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(30);

    public static string DisplayName(Tool t) => t switch
    {
        Tool.LibreOffice => "LibreOffice",
        Tool.Pandoc => "Pandoc",
        Tool.Ffmpeg => "FFmpeg",
        Tool.Edge => "Microsoft Edge",
        _ => ""
    };

    public static string InstallCommand(Tool t) => t switch
    {
        Tool.LibreOffice => "winget install -e --id TheDocumentFoundation.LibreOffice",
        Tool.Pandoc => "winget install -e --id JohnMacFarlane.Pandoc",
        Tool.Ffmpeg => "winget install -e --id Gyan.FFmpeg",
        Tool.Edge => "winget install -e --id Microsoft.Edge",
        _ => ""
    };

    public static bool IsAvailable(Tool t) => t == Tool.None || Find(t) != null;

    /// <summary>Path of the tool's executable, or null. Results are cached briefly so the menu opens fast.</summary>
    public static string? Find(Tool t)
    {
        if (t == Tool.None) return null;
        lock (Gate)
        {
            if (Cache.TryGetValue(t, out var c) && DateTime.UtcNow - c.checkedAt < CacheTime && c.path != null)
                return c.path;
            // Missing tools are re-checked every time, so installing one takes effect without a restart.
            if (Cache.TryGetValue(t, out c) && DateTime.UtcNow - c.checkedAt < TimeSpan.FromSeconds(3))
                return c.path;
        }

        string? found = t switch
        {
            Tool.LibreOffice => Search("soffice",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.exe")),
            Tool.Pandoc => Search("pandoc",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pandoc", "pandoc.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Pandoc", "pandoc.exe")),
            Tool.Ffmpeg => Search("ffmpeg"),
            // Part of Windows 10 and 11, but not on the command path.
            Tool.Edge => Search("msedge",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "Application", "msedge.exe")),
            _ => null
        };

        lock (Gate) Cache[t] = (found, DateTime.UtcNow);
        return found;
    }

    public static void ClearCache() { lock (Gate) Cache.Clear(); }

    private static string? Search(string name, params string[] extra)
    {
        string exe = name + ".exe";
        foreach (string dir in SearchDirectories())
        {
            try
            {
                string full = Path.Combine(dir, exe);
                if (File.Exists(full)) return full;
            }
            catch { /* malformed PATH entry */ }
        }
        return extra.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// PATH as it is *now* (read from the registry, not just inherited at startup, so a tool installed
    /// while HoverConvert runs is found), plus common package-manager shim folders.
    /// </summary>
    private static IEnumerable<string> SearchDirectories()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<string?>
        {
            Environment.GetEnvironmentVariable("PATH"),
            Registry.GetValue(@"HKEY_CURRENT_USER\Environment", "Path", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment", "Path", null) as string,
        };
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        sources.Add(Path.Combine(local, "Microsoft", "WinGet", "Links"));
        sources.Add(Path.Combine(home, "scoop", "shims"));
        sources.Add(@"C:\ProgramData\chocolatey\bin");

        foreach (var s in sources)
        {
            if (string.IsNullOrEmpty(s)) continue;
            foreach (var raw in s.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string dir = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                if (dir.Length > 0 && seen.Add(dir)) yield return dir;
            }
        }
    }
}
