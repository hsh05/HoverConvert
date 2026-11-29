using System.Diagnostics;
using System.IO;

namespace HoverConvert;

/// <summary>Tiny file logger: %LOCALAPPDATA%\HoverConvert\HoverConvert.log (trimmed when it grows past 1 MB).</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static string Directory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HoverConvert");

    public static string FilePath { get; } = Path.Combine(Directory, "HoverConvert.log");

    public static void Info(string message) => Write("INFO ", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}";
        Debug.WriteLine(line);
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1_000_000)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch { /* logging must never crash the app */ }
    }
}
