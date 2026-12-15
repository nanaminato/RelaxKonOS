using System.Runtime.InteropServices;
using Avalonia;

// XTest generates display-wide events. Only opt into it inside a private Xvfb session.
internal static class X11PreviewInput
{
    public static bool Enabled => OperatingSystem.IsLinux() &&
        Environment.GetEnvironmentVariable("RK_PRIVATE_XVFB") == "1";

    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern int XSetInputFocus(nint display, nint window, int revert, nuint time);
    [DllImport("libX11.so.6")] private static extern int XGetInputFocus(nint display, out nint focus, out int revert);
    [DllImport("libX11.so.6")] private static extern byte XKeysymToKeycode(nint display, nuint symbol);
    [DllImport("libXtst.so.6")] private static extern int XTestFakeKeyEvent(nint display, uint key, int down, nuint delay);
    [DllImport("libXtst.so.6")] private static extern int XTestFakeMotionEvent(nint display, int screen, int x, int y, nuint delay);
    [DllImport("libXtst.so.6")] private static extern int XTestFakeButtonEvent(nint display, uint button, int down, nuint delay);

    private static void Send(nint window, Func<nint, bool> send, bool activate = false)
    {
        if (!Enabled) throw new InvalidOperationException("An isolated Xvfb session is required.");
        var display = XOpenDisplay(0);
        if (display == 0) throw new InvalidOperationException("Cannot open the X11 display.");
        try
        {
            if (activate && window != 0) XSetInputFocus(display, window, 2, 0);
            XGetInputFocus(display, out var focused, out _);
            if (focused != window || window == 0) throw new InvalidOperationException($"Expected X11 focus on {window}, found {focused}.");
            if (!send(display)) throw new InvalidOperationException("XTest rejected the input.");
        }
        finally { XCloseDisplay(display); }
    }

    public static void Activate(nint window) => Send(window, _ => true, activate: true);

    // Do not let the virtual cursor hover over a tile during the keyboard-only checks.
    public static void ParkPointer(nint window) =>
        Send(window, display => XTestFakeMotionEvent(display, -1, 0, 0, 0) != 0);

    public static void Press(nint window, uint key) => Send(window, display =>
    {
        var code = XKeysymToKeycode(display, key switch
        {
            0x0d => 0xff0d, 0x1b => 0xff1b, 0x09 => 0xff09, 0x20 => 0x20,
            0x26 => 0xff52, 0x28 => 0xff54, 0x75 => 0xffc3,
            0x24 => 0xff50, 0x25 => 0xff51, 0x27 => 0xff53, 0x23 => 0xff57,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        });
        return code != 0 && XTestFakeKeyEvent(display, code, 1, 0) != 0 && XTestFakeKeyEvent(display, code, 0, 0) != 0;
    });

    // The private Openbox configuration maps Alt+Shift+F4 to WM_DELETE_WINDOW.
    public static void RequestHostClose(nint window) => Send(window, display =>
    {
        var keys = new nuint[] { 0xffe9, 0xffe1, 0xffc1 }.Select(symbol => XKeysymToKeycode(display, symbol)).ToArray();
        return keys.All(code => code != 0) &&
            keys.All(code => XTestFakeKeyEvent(display, code, 1, 0) != 0) &&
            keys.Reverse().All(code => XTestFakeKeyEvent(display, code, 0, 0) != 0);
    });

    public static void AltF4(nint window, bool release) => Send(window, display =>
    {
        var alt = XKeysymToKeycode(display, 0xffe9);
        var f4 = XKeysymToKeycode(display, 0xffc1);
        return alt != 0 && f4 != 0 &&
            XTestFakeKeyEvent(display, release ? f4 : alt, release ? 0 : 1, 0) != 0 &&
            XTestFakeKeyEvent(display, release ? alt : f4, release ? 0 : 1, 0) != 0;
    });

    public static void Move(nint window, PixelPoint point) =>
        Send(window, display => XTestFakeMotionEvent(display, -1, point.X, point.Y, 0) != 0);

    public static void LeftButton(nint window, bool down) =>
        Send(window, display => XTestFakeButtonEvent(display, 1, down ? 1 : 0, 0) != 0);

    public static async Task ClickAsync(nint window, PixelPoint point, bool right)
    {
        var button = right ? 3u : 1u;
        Send(window, display => XTestFakeMotionEvent(display, -1, point.X, point.Y, 0) != 0);
        await Task.Delay(60);
        Send(window, display => XTestFakeButtonEvent(display, button, 1, 0) != 0 &&
            XTestFakeButtonEvent(display, button, 0, 0) != 0);
        await Task.Delay(100);
    }
}
