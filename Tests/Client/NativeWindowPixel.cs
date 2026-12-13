using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

internal static class NativeWindowPixel
{
    internal static uint? SampleWindow(Window window, PixelPoint point)
    {
        if (GetAncestor(WindowFromPoint(point), 2) != window.TryGetPlatformHandle()!.Handle) return null;
        var dc = GetDC(0);
        try { return GetPixel(dc, point.X, point.Y); }
        finally { ReleaseDC(0, dc); }
    }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(PixelPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
}
