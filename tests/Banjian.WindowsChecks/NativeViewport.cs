using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

internal static partial class DesktopChecks
{
    private const uint KeepWindowPosition = 0x0002;
    private const uint KeepWindowZOrder = 0x0004;
    private const uint DoNotActivateWindow = 0x0010;
    private const uint SkipWindowPositionChanging = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly PixelSize Size => new(Right - Left, Bottom - Top);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(nint window, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    private static void AllowCloakedViewports(Window window)
    {
        // Avalonia maps finite limits to Win32's maximum tracking size. Preserve room for
        // windowed fixtures, later resizes and fullscreen restore on a smaller CI monitor.
        var screen = window.Screens.ScreenFromWindow(window)?.Bounds.Size ?? default;
        double scale = window.RenderScaling;
        if (double.IsPositiveInfinity(window.MaxWidth))
            window.MaxWidth = Math.Max(1920, screen.Width / scale);
        if (double.IsPositiveInfinity(window.MaxHeight))
            window.MaxHeight = Math.Max(1080, screen.Height / scale);
    }

    private static async Task ResizeTestViewport(Window window, int width, int height, bool cloaked)
    {
        window.Width = width;
        window.Height = height;
        await WaitForLayout();
        if (!cloaked)
            return;

        var expected = new Size(width, height);
        nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        await FitCloakedClientArea(window, handle, expected);
        RequireClientSize(window, expected);
    }

    private static void RequireClientSize(Window window, Size expected)
    {
        if (window.ClientSize != expected)
            throw new InvalidOperationException($"Expected {expected} DIP, got {window.ClientSize} DIP at scale {window.RenderScaling}.");
    }

    private static async Task FitCloakedClientArea(Window window, nint handle, Size target)
    {
        var scale = window.RenderScaling;
        var expected = PixelSize.FromSize(target, scale);
        var client = ReadNativeClientSize(handle);
        if (client == expected)
            return;

        Console.WriteLine($"Cloaked window opened at {client} px ({window.ClientSize} DIP) at scale {scale}. " +
            $"Resizing to {target} DIP. Monitor work area: {window.Screens.ScreenFromWindow(window)?.WorkingArea}.");

        // Win32 can constrain first-show placement to the monitor. A hidden test window can
        // extend beyond the work area while retaining a real HWND and native resize notifications.
        if (!GetWindowRect(handle, out var frame))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        int width = expected.Width + frame.Size.Width - client.Width;
        int height = expected.Height + frame.Size.Height - client.Height;
        const uint flags = KeepWindowPosition | KeepWindowZOrder | DoNotActivateWindow | SkipWindowPositionChanging;
        if (!SetWindowPos(handle, 0, 0, 0, width, height, flags))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        await WaitForLayout();
        client = ReadNativeClientSize(handle);
        if (client != expected)
            throw new InvalidOperationException($"Expected native client {expected} px ({target} DIP), got {client} px " +
                $"({window.ClientSize} DIP) at scale {window.RenderScaling}.");
    }

    private static PixelSize ReadNativeClientSize(nint handle)
    {
        if (!GetClientRect(handle, out var client))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return client.Size;
    }
}
