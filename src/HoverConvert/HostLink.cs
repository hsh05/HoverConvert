using System.IO;

namespace HoverConvert;

/// <summary>
/// The connection to an app that runs HoverConvert as one of its features (<c>HoverConvert.exe --hosted</c>).
/// The host keeps our standard input open and writes one command per line. When it closes the pipe,
/// or quits or crashes (Windows then closes it), HoverConvert stops too, so it can never be left behind.
/// </summary>
public sealed class HostLink
{
    public const string Argument = "--hosted";

    /// <summary>Exit code of a hosted start when another HoverConvert is already running.</summary>
    public const int AlreadyRunningExitCode = 3;

    public static bool IsRequested(IEnumerable<string> args) =>
        args.Contains(Argument, StringComparer.OrdinalIgnoreCase);

    private readonly TextReader _input;
    private readonly Action<string> _onCommand;
    private readonly Action _onClosed;

    /// <summary>Both callbacks are called on the reading thread.</summary>
    public HostLink(TextReader input, Action<string> onCommand, Action onClosed)
    {
        _input = input;
        _onCommand = onCommand;
        _onClosed = onClosed;
    }

    public void Start() =>
        new Thread(Run) { IsBackground = true, Name = "HoverConvert host link" }.Start();

    /// <summary>Reads commands until the host closes the pipe.</summary>
    public void Run()
    {
        try
        {
            while (_input.ReadLine() is { } line)
            {
                string command = line.Trim().ToLowerInvariant();
                if (command.Length > 0) _onCommand(command);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Log.Error("Reading from the host failed", ex);
        }
        _onClosed();
    }
}
