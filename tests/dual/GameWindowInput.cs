using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class GameWindowInput
{
    // Raised only by checks that run before the first keyboard or mouse edge.
    public sealed class InputNotSentException : InvalidOperationException
    {
        public InputNotSentException(string message) : base(message) { }
    }

    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Mouse
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public IntPtr Extra;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Keyboard
    {
        public ushort VirtualKey, ScanCode;
        public uint Flags, Time;
        public IntPtr Extra;
    }
    [StructLayout(LayoutKind.Explicit)] private struct Payload
    {
        [FieldOffset(0)] public Mouse Mouse;
        [FieldOffset(0)] public Keyboard Key;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Input
    {
        public uint Type;
        public Payload Payload;
    }
    private delegate bool WindowVisitor(IntPtr hwnd, IntPtr data);
    [DllImport("user32")] private static extern bool EnumWindows(WindowVisitor visit, IntPtr data);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int length);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32")] private static extern IntPtr SetActiveWindow(IntPtr hwnd);
    [DllImport("user32")] private static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32")] private static extern void SwitchToThisWindow(IntPtr hwnd, bool altTab);
    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int field);
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32")] private static extern bool ShowWindowAsync(IntPtr hwnd, int state);
    [DllImport("user32")] private static extern bool AttachThreadInput(uint source, uint target, bool attach);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
    [DllImport("user32")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")] private static extern bool GetClipCursor(out Rect rect);
    [DllImport("user32")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] private static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);

    public static IntPtr Find(int processId)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr window, IntPtr data) {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != processId) return true;
            var name = new StringBuilder(96);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "UnityWndClass") return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static bool Focus(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (IsIconic(hwnd) || !IsWindowVisible(hwnd)) ShowWindowAsync(hwnd, 9);
        if (GetForegroundWindow() == hwnd) return true;
        SetForegroundWindow(hwnd);
        if (GetForegroundWindow() == hwnd) return true;
        uint ignored, thread = GetCurrentThreadId();
        uint foreground = GetWindowThreadProcessId(GetForegroundWindow(), out ignored);
        bool attached = foreground != 0 && thread != foreground && AttachThreadInput(thread, foreground, true);
        uint target = GetWindowThreadProcessId(hwnd, out ignored);
        bool withTarget = target != 0 && target != thread && target != foreground && AttachThreadInput(thread, target, true);
        try { BringWindowToTop(hwnd); SetActiveWindow(hwnd); SetForegroundWindow(hwnd); SetFocus(hwnd); }
        finally
        {
            if (withTarget) AttachThreadInput(thread, target, false);
            if (attached) AttachThreadInput(thread, foreground, false);
        }
        return GetForegroundWindow() == hwnd;
    }

    public static string FocusGame(IntPtr hwnd)
    {
        if (Focus(hwnd)) return "foreground activation";
        for (int i = 0; i < 8; ++i)
        {
            Thread.Sleep(80);
            if (GetForegroundWindow() == hwnd) return "foreground activation";
        }
        SwitchToThisWindow(hwnd, true);
        for (int i = 0; i < 9; ++i)
        {
            Thread.Sleep(80);
            if (GetForegroundWindow() == hwnd) return "Windows task switch";
        }
        // Windows can reject foreground requests from a background test runner. Put only
        // this game's window under the cursor and use a verified normal activation click.
        bool wasTopmost = (GetWindowLong(hwnd, -20) & 8) != 0;
        const uint keepBounds = 0x13; // SWP_NOACTIVATE | SWP_NOSIZE | SWP_NOMOVE
        try
        {
            if (!SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, keepBounds))
                throw new InvalidOperationException("Windows could not raise the game for its activation click.");
            Thread.Sleep(180);
            var origin = new Point();
            Rect outer;
            if (!ClientToScreen(hwnd, ref origin) || !GetWindowRect(hwnd, out outer))
                throw new InvalidOperationException("Could not measure the game window.");
            var point = new Point { X = origin.X + 64, Y = origin.Y - 12 };
            if (point.Y <= outer.Top) { point.X = origin.X + 5; point.Y = origin.Y + 5; }
            if (!SetCursorPos(point.X, point.Y))
                throw new InvalidOperationException("Could not position the activation click.");
            Point actual;
            uint expected, underPointer;
            GetCursorPos(out actual);
            GetWindowThreadProcessId(hwnd, out expected);
            GetWindowThreadProcessId(WindowFromPoint(actual), out underPointer);
            if (expected != underPointer || Math.Abs(actual.X - point.X) > 3 || Math.Abs(actual.Y - point.Y) > 3)
            {
                // A game may confine the pointer to its previous center. Move the target
                // title bar under that pointer, then validate its exact HWND before input.
                if (origin.Y - outer.Top >= 16)
                {
                    int left = outer.Left + actual.X - point.X, top = outer.Top + actual.Y - point.Y;
                    SetWindowPos(hwnd, new IntPtr(-1), left, top, 0, 0, 0x11);
                    Thread.Sleep(120);
                    var topClient = new Point();
                    if (!ClientToScreen(hwnd, ref topClient)) throw new InvalidOperationException("Lost game window.");
                    point = new Point { X = topClient.X + 64, Y = topClient.Y - 12 };
                    GetCursorPos(out actual);
                    GetWindowThreadProcessId(WindowFromPoint(actual), out underPointer);
            for (int attempt = 0; attempt < 12 && (expected != underPointer ||
                Math.Abs(actual.X - point.X) > 3 || Math.Abs(actual.Y - point.Y) > 3); ++attempt)
            {
                Thread.Sleep(30);
                SetCursorPos(point.X, point.Y);
                GetCursorPos(out actual);
                GetWindowThreadProcessId(WindowFromPoint(actual), out underPointer);
            }
                }
                if (expected != underPointer || Math.Abs(actual.X - point.X) > 3 || Math.Abs(actual.Y - point.Y) > 3)
                    throw new InvalidOperationException("Could not verify activation click: " + Describe(hwnd, point, actual));
            }
            var click = new Input();
            click.Payload.Mouse.Flags = 2;
            Send(click);
            try { Thread.Sleep(80); }
            finally { click.Payload.Mouse.Flags = 4; Send(click); }
            for (int i = 0; i < 12; ++i)
            {
                if (GetForegroundWindow() == hwnd) return "targeted activation click";
                Thread.Sleep(75);
            }
            throw new InvalidOperationException("Windows did not activate the game after its activation click.");
        }
        finally
        {
            if (!wasTopmost) SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, keepBounds);
        }
    }

    public static void Tile(IntPtr first, IntPtr second)
    {
        Rect a, b;
        int width = GetSystemMetrics(0);
        if (!GetWindowRect(first, out a) || !GetWindowRect(second, out b)) return;
        int w1 = a.Right - a.Left, w2 = b.Right - b.Left;
        if (w1 + w2 + 8 > width) return;
        int margin = (width - w1 - w2) / 3;
        SetWindowPos(first, IntPtr.Zero, margin, 75, 0, 0, 0x15);
        SetWindowPos(second, IntPtr.Zero, margin * 2 + w1, 75, 0, 0, 0x15);
    }

    private static string Describe(IntPtr hwnd, Point requested, Point actual)
    {
        uint pid, under, front;
        GetWindowThreadProcessId(hwnd, out pid);
        IntPtr covering = WindowFromPoint(actual), foreground = GetForegroundWindow();
        GetWindowThreadProcessId(covering, out under);
        GetWindowThreadProcessId(foreground, out front);
        var overClass = new StringBuilder(100);
        var frontClass = new StringBuilder(100);
        GetClassName(covering, overClass, 100);
        GetClassName(foreground, frontClass, 100);
        Rect clip;
        GetClipCursor(out clip);
        return String.Format("expected PID {0}, point {1},{2}, actual {3},{4}, under PID {5}/{6}, foreground PID {7}/{8}, clip {9},{10}..{11},{12}",
            pid, requested.X, requested.Y, actual.X, actual.Y, under, overClass, front, frontClass, clip.Left, clip.Top, clip.Right, clip.Bottom);
    }

    private static void Send(Input input)
    {
        if (SendInput(1, new[] { input }, Marshal.SizeOf(typeof(Input))) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows SendInput failed.");
    }

    private static void Verify(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || GetForegroundWindow() != hwnd)
            throw new InputNotSentException("The game lost foreground focus before the input.");
    }

    private static void PressKey(IntPtr hwnd, uint virtualKey, int durationMs)
    {
        Verify(hwnd);
        SendKey(virtualKey, false);
        try { Thread.Sleep(durationMs); }
        finally { SendKey(virtualKey, true); }
    }

    private static void SendKey(uint virtualKey, bool up)
    {
        var key = new Input { Type = 1 };
        key.Payload.Key.ScanCode = (ushort)MapVirtualKey(virtualKey, 0);
        key.Payload.Key.Flags = up ? 10u : 8u; // KEYEVENTF_SCANCODE, optionally KEYEVENTF_KEYUP
        Send(key);
    }

    public static void F8(IntPtr hwnd) { PressKey(hwnd, 0x77, 210); }
    public static void SpaceDown(IntPtr hwnd) { Verify(hwnd); SendKey(0x20, false); }
    public static void SpaceUp() { SendKey(0x20, true); }

    public static void LookControl(IntPtr hwnd, string name, bool down)
    {
        if (down) Verify(hwnd);
        if (name == "MouseRight" || name == "MouseMiddle")
        {
            var mouse = new Input();
            mouse.Payload.Mouse.Flags = name == "MouseRight" ? (down ? 8u : 16u) : (down ? 32u : 64u);
            Send(mouse);
            return;
        }
        uint key;
        if (name != null && name.Length == 7 && name.StartsWith("Keypad", StringComparison.Ordinal) &&
            name[6] >= '0' && name[6] <= '9') key = (uint)(0x60 + name[6] - '0');
        else if (name == "Space") key = 0x20;
        else if (name == "LeftAlt") key = 0xA4;
        else if (name == "RightAlt") key = 0xA5;
        else if (name == "LeftShift") key = 0xA0;
        else if (name == "RightShift") key = 0xA1;
        else throw new ArgumentException("Unsupported stock camera binding: " + name);
        SendKey(key, !down);
    }

    public static void LookKeyPulse(IntPtr hwnd, string name, int milliseconds)
    {
        LookControl(hwnd, name, true);
        try { Thread.Sleep(Math.Min(Math.Max(50, milliseconds), 500)); }
        finally { LookControl(hwnd, name, false); }
    }

    public static void LookMouse(IntPtr hwnd, int x, int y)
    {
        Verify(hwnd);
        var mouse = new Input();
        mouse.Payload.Mouse.Flags = 1; // Relative movement consumed by the game's active mouse axes.
        mouse.Payload.Mouse.X = x;
        mouse.Payload.Mouse.Y = y;
        Send(mouse);
    }

    public static void Click(IntPtr hwnd, double x, double y, int width, int height)
    {
        Verify(hwnd);
        Rect client;
        if (!GetClientRect(hwnd, out client) || width <= 0 || height <= 0 ||
            x < 0 || y < 0 || x >= width || y >= height) throw new ArgumentException("Invalid Unity control coordinates.");
        var point = new Point { X = (int)Math.Round(x * client.Right / width), Y = (int)Math.Round(y * client.Bottom / height) };
        if (!ClientToScreen(hwnd, ref point)) throw new InvalidOperationException("Could not measure game control.");
        uint expected, underPointer;
        GetWindowThreadProcessId(hwnd, out expected);
        GetWindowThreadProcessId(WindowFromPoint(point), out underPointer);
        Rect clip;
        GetClipCursor(out clip);
        if (expected != underPointer || point.X < clip.Left || point.X >= clip.Right || point.Y < clip.Top || point.Y >= clip.Bottom)
        {
            Point actual;
            GetCursorPos(out actual);
            throw new InputNotSentException("The game control is obscured or the cursor is locked: " + Describe(hwnd, point, actual));
        }
        Verify(hwnd);
        // Include the destination in the same Windows input as each button edge.
        // Separately moving, waiting and pressing can race another source of cursor movement.
        var mouse = new Input();
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        mouse.Payload.Mouse.X = (int)Math.Floor((point.X - left + 0.5) * 65536 / vw);
        mouse.Payload.Mouse.Y = (int)Math.Floor((point.Y - top + 0.5) * 65536 / vh);
        const uint absolute = 0xC001; // MOVE | VIRTUALDESK | ABSOLUTE
        mouse.Payload.Mouse.Flags = absolute | 2;
        Send(mouse);
        try { Thread.Sleep(100); }
        finally
        {
            mouse.Payload.Mouse.Flags = GetForegroundWindow() == hwnd ? absolute | 4 : 4;
            Send(mouse);
        }
    }
}
