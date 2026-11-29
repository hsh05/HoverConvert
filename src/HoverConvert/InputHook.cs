using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace HoverConvert;

/// <summary>
/// Global keyboard + mouse hooks that detect the "hold Ctrl and move the mouse" gesture.
///
/// The hooks live on their own thread with their own message loop. Low-level hook callbacks
/// block every mouse move and key press in the whole system until they return, so they must
/// never wait on the UI thread (which may be busy talking to Explorer). Callbacks only update
/// a few fields and post events to the UI dispatcher.
/// </summary>
public sealed class InputHook : IDisposable
{
    /// <summary>Physical pixels the mouse must travel while Ctrl is held to open the menu.</summary>
    private const double GestureDistance = 14;

    private readonly Dispatcher _ui;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _kbHook, _mouseHook;

    // Keep delegates alive: the native side only holds a function pointer.
    private readonly Native.LowLevelProc _kbProc;
    private readonly Native.LowLevelProc _mouseProc;

    // Gesture state (touched only on the hook thread).
    private bool _ctrlDown;
    private bool _gestureSpoiled;   // another key or a mouse button was used with Ctrl (Ctrl+C, Ctrl+click, Ctrl+drag...)
    private bool _gestureFired;
    private Native.POINT _ctrlDownPos;
    private Native.POINT _lastPos;

    /// <summary>Raised on the UI thread with the cursor position in physical screen pixels.</summary>
    public event Action<int, int>? GestureDetected;
    /// <summary>Raised on the UI thread for any mouse button press, with its position.</summary>
    public event Action<int, int>? MouseButtonDown;
    /// <summary>Raised on the UI thread when Esc is pressed.</summary>
    public event Action? EscapePressed;

    /// <summary>When false, the gesture is ignored (tray "Pause").</summary>
    public volatile bool Enabled = true;

    public InputHook(Dispatcher uiDispatcher)
    {
        _ui = uiDispatcher;
        _kbProc = KeyboardProc;
        _mouseProc = MouseProc;
    }

    public void Start()
    {
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = Native.GetCurrentThreadId();
            IntPtr hMod = Native.GetModuleHandle(null);
            _kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbProc, hMod, 0);
            _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, hMod, 0);
            if (_kbHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
                Log.Error($"Installing input hooks failed (Win32 error {Marshal.GetLastWin32Error()}).");
            else
                Log.Info("Input hooks installed.");
            ready.Set();

            // Hooks are delivered through this thread's message loop.
            while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }

            Native.UnhookWindowsHookEx(_kbHook);
            Native.UnhookWindowsHookEx(_mouseHook);
        })
        {
            IsBackground = true,
            Name = "HoverConvert input hooks",
            Priority = ThreadPriority.AboveNormal
        };
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
    }

    private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var kb = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            int msg = wParam.ToInt32();
            bool down = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
            bool up = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;
            int vk = (int)kb.vkCode;
            bool isCtrl = vk == Native.VK_LCONTROL || vk == Native.VK_RCONTROL || vk == Native.VK_CONTROL;

            if (isCtrl)
            {
                if (down && !_ctrlDown)
                {
                    _ctrlDown = true;
                    _gestureFired = false;
                    _ctrlDownPos = _lastPos;
                    // Ctrl pressed while a mouse button or another modifier is held: not our gesture.
                    _gestureSpoiled = Native.IsDown(Native.VK_LBUTTON) || Native.IsDown(Native.VK_RBUTTON) ||
                                      Native.IsDown(Native.VK_MBUTTON) || Native.IsDown(Native.VK_SHIFT) ||
                                      Native.IsDown(Native.VK_MENU) || Native.IsDown(Native.VK_LWIN) ||
                                      Native.IsDown(Native.VK_RWIN);
                }
                else if (up)
                {
                    _ctrlDown = false;
                }
            }
            else if (down)
            {
                if (_ctrlDown) _gestureSpoiled = true; // Ctrl+<key> shortcut
                if (vk == Native.VK_ESCAPE) Post(() => EscapePressed?.Invoke());
            }
        }
        return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var ms = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);

            if (msg == Native.WM_MOUSEMOVE)
            {
                _lastPos = ms.pt;
                if (_ctrlDown && !_gestureSpoiled && !_gestureFired && Enabled)
                {
                    double dx = ms.pt.X - _ctrlDownPos.X, dy = ms.pt.Y - _ctrlDownPos.Y;
                    if (dx * dx + dy * dy > GestureDistance * GestureDistance)
                    {
                        _gestureFired = true;
                        int x = ms.pt.X, y = ms.pt.Y;
                        Post(() => GestureDetected?.Invoke(x, y));
                    }
                }
            }
            else if (msg is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN)
            {
                if (_ctrlDown) _gestureSpoiled = true; // Ctrl+click / Ctrl+drag in Explorer
                int x = ms.pt.X, y = ms.pt.Y;
                Post(() => MouseButtonDown?.Invoke(x, y));
            }
            else if (msg == Native.WM_MOUSEWHEEL && _ctrlDown)
            {
                _gestureSpoiled = true; // Ctrl+wheel = zoom
            }
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void Post(Action a) => _ui.BeginInvoke(a, DispatcherPriority.Input);

    public void Dispose()
    {
        if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(1000);
    }
}
