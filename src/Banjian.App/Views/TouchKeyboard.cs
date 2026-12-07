using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Controls.Platform;

namespace Banjian.Views;

internal static class TouchKeyboard
{
    internal const int FocusAutoShowWindowMilliseconds = 600;
    internal const int LaunchThrottleMilliseconds = 600;
    internal const int InputPaneShowWaitMilliseconds = 300;
    internal const int TipToggleWaitMilliseconds = 1500;
    internal const int InputPaneHideWaitMilliseconds = 600;
    internal const int TipHideWaitMilliseconds = 1000;
    internal const int TabTipLaunchWaitMilliseconds = 600;
    internal const string InputPaneRuntimeClassName = "Windows.UI.ViewManagement.InputPane";
    internal const string TabTipWindowClassName = "IPTip_Main_Window";

    internal static readonly Guid IID_IInputPaneInterop = new("75CF2C57-9195-4931-8332-F0B409E916AF");
    internal static readonly Guid IID_IInputPane2 = new("8A6B3F26-7090-4793-944C-C3F2CDE26276");
    internal static readonly Guid CLSID_UIHostNoLaunch = new("4CE576FA-83DC-4F88-951C-9D0782B4E376");
    internal static readonly Guid IID_ITipInvocation = new("37C994E7-432B-4834-A2F7-DCE1F13B834B");

    private static int _inFlight;
    private static long _lastLaunchTicks;

    internal static bool HasVisibleInputPane(InputPaneState? state, double width, double height) =>
        state == InputPaneState.Open && width > 0 && height > 0;

    internal static bool ShouldAutoShowOnFocus(long lastTouchPointerTicks, long nowTicks) =>
        lastTouchPointerTicks != 0 && nowTicks >= lastTouchPointerTicks &&
        nowTicks - lastTouchPointerTicks <= FocusAutoShowWindowMilliseconds;

    [SupportedOSPlatform("windows")]
    public static Task<bool> ShowAsync(TopLevel topLevel)
    {
        if (!OperatingSystem.IsWindows()) return Task.FromResult(false);
        return RunExclusiveAsync(() => ShowCoreAsync(topLevel));
    }

    [SupportedOSPlatform("windows")]
    public static Task<bool> HideAsync(TopLevel topLevel)
    {
        if (!OperatingSystem.IsWindows()) return Task.FromResult(false);
        return RunExclusiveAsync(() => HideCoreAsync(topLevel));
    }

    [SupportedOSPlatform("windows")]
    public static Task<bool> ToggleAsync(TopLevel topLevel)
    {
        if (!OperatingSystem.IsWindows()) return Task.FromResult(false);
        return RunExclusiveAsync(() =>
        {
            bool open = IsModernTouchKeyboardOpen(topLevel);
            Trace($"ToggleAsync open={open} paneState={topLevel.InputPane?.State} paneRect={topLevel.InputPane?.OccludedRect}");
            return open ? HideCoreAsync(topLevel) : ShowCoreAsync(topLevel);
        });
    }

    private static async Task<bool> RunExclusiveAsync(Func<Task<bool>> action)
    {
        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return false;
        try
        {
            return await action();
        }
        finally
        {
            Volatile.Write(ref _inFlight, 0);
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<bool> ShowCoreAsync(TopLevel topLevel)
    {
        if (IsModernTouchKeyboardOpen(topLevel))
        {
            Trace("ShowCoreAsync already open");
            return true;
        }

        if (TryGetWindowHandle(topLevel, out nint hwnd))
        {
            try
            {
                bool tried = TryShowWithInputPane(hwnd);
                Trace($"ShowCoreAsync InputPane.TryShow={tried}");
                if (tried && await WaitUntilAsync(() => IsModernTouchKeyboardOpen(topLevel), InputPaneShowWaitMilliseconds, 50))
                {
                    Trace("ShowCoreAsync opened via InputPane");
                    return true;
                }
            }
            catch (Exception error) when (IsExpected(error))
            {
                Trace($"ShowCoreAsync InputPane ex={error.GetType().Name}: {error.Message}");
            }
        }

        try
        {
            bool toggled = TryToggleWithTip();
            Trace($"ShowCoreAsync ITipInvocation.Toggle={toggled}");
            if (toggled && await WaitUntilAsync(() => IsModernTouchKeyboardOpen(topLevel), TipToggleWaitMilliseconds, 50))
            {
                Trace("ShowCoreAsync opened via ITipInvocation");
                return true;
            }
        }
        catch (Exception error) when (IsExpected(error))
        {
            Trace($"ShowCoreAsync ITipInvocation ex={error.GetType().Name}: {error.Message}");
        }

        return await LaunchTabTipFallbackAsync(topLevel);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<bool> LaunchTabTipFallbackAsync(TopLevel topLevel)
    {
        if (IsModernTouchKeyboardOpen(topLevel)) return true;

        long now = Environment.TickCount64;
        if (now - _lastLaunchTicks < LaunchThrottleMilliseconds)
        {
            Trace($"LaunchTabTipFallbackAsync throttled delta={now - _lastLaunchTicks}");
            return false;
        }
        _lastLaunchTicks = now;

        bool tabTipRunning = IsProcessRunning("TabTip");
        string tabTipPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            "microsoft shared", "ink", "TabTip.exe");
        Trace($"LaunchTabTipFallbackAsync tabTipRunning={tabTipRunning} tabTipExists={File.Exists(tabTipPath)}");
        if (!tabTipRunning && File.Exists(tabTipPath))
        {
            try
            {
                using Process? process = Process.Start(new ProcessStartInfo(tabTipPath) { UseShellExecute = true });
            }
            catch (Exception error) when (IsExpected(error))
            {
                Trace($"LaunchTabTipFallbackAsync TabTip start ex={error.GetType().Name}: {error.Message}");
                return false;
            }

            if (await WaitUntilAsync(() => IsModernTouchKeyboardOpen(topLevel), TabTipLaunchWaitMilliseconds, 50))
            {
                Trace("LaunchTabTipFallbackAsync opened via TabTip start");
                return true;
            }

            try
            {
                if (TryToggleWithTip() &&
                    await WaitUntilAsync(() => IsModernTouchKeyboardOpen(topLevel), TipToggleWaitMilliseconds, 50))
                {
                    Trace("LaunchTabTipFallbackAsync opened via TabTip retry Toggle");
                    return true;
                }
            }
            catch (Exception error) when (IsExpected(error))
            {
                Trace($"LaunchTabTipFallbackAsync TabTip retry Toggle ex={error.GetType().Name}: {error.Message}");
            }
        }

        return IsModernTouchKeyboardOpen(topLevel);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<bool> HideCoreAsync(TopLevel topLevel)
    {
        if (!IsModernTouchKeyboardOpen(topLevel)) return false;

        if (TryGetWindowHandle(topLevel, out nint hwnd))
        {
            try
            {
                TryHideWithInputPane(hwnd);
            }
            catch (Exception error) when (IsExpected(error))
            {
                Trace($"HideCoreAsync InputPane.TryHide ex={error.GetType().Name}: {error.Message}");
            }

            if (await WaitUntilAsync(() => !IsModernTouchKeyboardOpen(topLevel), InputPaneHideWaitMilliseconds, 50))
            {
                Trace("HideCoreAsync closed via InputPane.TryHide");
                return true;
            }
        }

        if (IsModernTouchKeyboardOpen(topLevel))
        {
            try
            {
                TryToggleWithTip();
            }
            catch (Exception error) when (IsExpected(error))
            {
                Trace($"HideCoreAsync ITipInvocation ex={error.GetType().Name}: {error.Message}");
            }

            await WaitUntilAsync(() => !IsModernTouchKeyboardOpen(topLevel), TipHideWaitMilliseconds, 50);
        }

        bool closed = !IsModernTouchKeyboardOpen(topLevel);
        Trace($"HideCoreAsync closed={closed}");
        return closed;
    }

    [SupportedOSPlatform("windows")]
    private static bool IsTabTipWindowVisible()
    {
        nint hwnd = FindWindow(TabTipWindowClassName, null);
        return hwnd != 0 && IsWindowVisible(hwnd) && GetWindowRect(hwnd, out RECT rect) &&
            rect.Right > rect.Left && rect.Bottom > rect.Top;
    }

    [SupportedOSPlatform("windows")]
    private static bool IsModernTouchKeyboardOpen(TopLevel topLevel) =>
        (topLevel.InputPane is { } pane && HasVisibleInputPane(pane.State, pane.OccludedRect.Width, pane.OccludedRect.Height)) ||
        IsTabTipWindowVisible();

    [SupportedOSPlatform("windows")]
    private static bool IsProcessRunning(string processName)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(processName);
        }
        catch (Exception error) when (IsExpected(error))
        {
            return false;
        }

        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (Process process in processes) process.Dispose();
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollIntervalMs = 50)
    {
        if (condition()) return true;
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            await Task.Delay(pollIntervalMs);
            if (condition()) return true;
        }
        return false;
    }

    private static bool TryGetWindowHandle(TopLevel topLevel, out nint handle)
    {
        handle = topLevel.TryGetPlatformHandle()?.Handle ?? 0;
        return handle != 0;
    }

    [SupportedOSPlatform("windows")]
    private static bool TryShowWithInputPane(nint hwnd)
    {
        if (!TryGetInputPane2(hwnd, out IInputPane2? pane, out nint panePointer)) return false;
        try
        {
            return pane!.TryShow(out bool shown) >= 0 && shown;
        }
        finally
        {
            Marshal.Release(panePointer);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryHideWithInputPane(nint hwnd)
    {
        if (!TryGetInputPane2(hwnd, out IInputPane2? pane, out nint panePointer)) return false;
        try
        {
            return pane!.TryHide(out bool hidden) >= 0 && hidden;
        }
        finally
        {
            Marshal.Release(panePointer);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryGetInputPane2(nint hwnd, out IInputPane2? pane, out nint panePointer)
    {
        pane = null;
        panePointer = 0;
        nint runtimeName = 0;
        nint factoryPointer = 0;
        nint paneAddress = 0;
        try
        {
            int hr = WindowsCreateString(InputPaneRuntimeClassName,
                (uint)InputPaneRuntimeClassName.Length, out runtimeName);
            if (hr < 0 || runtimeName == 0) return false;

            Guid factoryIid = IID_IInputPaneInterop;
            hr = RoGetActivationFactory(runtimeName, ref factoryIid, out factoryPointer);
            if (hr < 0 || factoryPointer == 0) return false;

            var factory = (IInputPaneInterop)Marshal.GetObjectForIUnknown(factoryPointer);
            Guid paneIid = IID_IInputPane2;
            hr = factory.GetForWindow(hwnd, ref paneIid, out paneAddress);
            if (hr < 0 || paneAddress == 0) return false;

            pane = (IInputPane2)Marshal.GetObjectForIUnknown(paneAddress);
            panePointer = paneAddress;
            paneAddress = 0;
            return true;
        }
        finally
        {
            if (paneAddress != 0) Marshal.Release(paneAddress);
            if (factoryPointer != 0) Marshal.Release(factoryPointer);
            if (runtimeName != 0) WindowsDeleteString(runtimeName);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryToggleWithTip()
    {
        object? host = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(CLSID_UIHostNoLaunch);
            if (type is null) return false;
            host = Activator.CreateInstance(type);
            return host is ITipInvocation invocation && invocation.Toggle(GetDesktopWindow()) >= 0;
        }
        finally
        {
            if (host is not null && Marshal.IsComObject(host)) Marshal.ReleaseComObject(host);
        }
    }

    private static void Trace(string message)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("BANJIAN_TOUCH_KB_TRACE"), "1", StringComparison.Ordinal))
            Console.Error.WriteLine("[TouchKeyboard] " + message);
    }

    private static bool IsExpected(Exception error) => error is
        ExternalException or UnauthorizedAccessException or InvalidOperationException or
        IOException or InvalidCastException or NotSupportedException or
        TypeLoadException or MarshalDirectiveException or ArgumentException;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
        uint length,
        out nint hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);

    [DllImport("user32.dll")]
    private static extern nint GetDesktopWindow();

    // WinRT interfaces inherit IInspectable. The three IInspectable slots are declared
    // explicitly so the managed vtable lines up with the native TryShow/TryHide slots.
    [ComImport]
    [Guid("75CF2C57-9195-4931-8332-F0B409E916AF")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInputPaneInterop
    {
        [PreserveSig] int GetIids(out uint iidCount, out nint iids);
        [PreserveSig] int GetRuntimeClassName(out nint className);
        [PreserveSig] int GetTrustLevel(out int trustLevel);
        [PreserveSig] int GetForWindow(nint appWindow, ref Guid riid, out nint inputPane);
    }

    [ComImport]
    [Guid("8A6B3F26-7090-4793-944C-C3F2CDE26276")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInputPane2
    {
        [PreserveSig] int GetIids(out uint iidCount, out nint iids);
        [PreserveSig] int GetRuntimeClassName(out nint className);
        [PreserveSig] int GetTrustLevel(out int trustLevel);
        [PreserveSig] int TryShow([MarshalAs(UnmanagedType.U1)] out bool result);
        [PreserveSig] int TryHide([MarshalAs(UnmanagedType.U1)] out bool result);
    }

    [ComImport]
    [Guid("37C994E7-432B-4834-A2F7-DCE1F13B834B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITipInvocation
    {
        [PreserveSig] int Toggle(nint hwnd);
    }
}
