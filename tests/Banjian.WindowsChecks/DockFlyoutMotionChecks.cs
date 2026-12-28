using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Banjian;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed record DockFrame(double Milliseconds, bool DisplayOpen, bool ToolsOpen,
        DockVisual? Display, DockVisual? Tools);
    private sealed record DockVisual(double Opacity, bool Animating, PixelPoint Origin, Size Size);

    [SupportedOSPlatform("windows")]
    private static int CheckDockFlyoutMotion(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, $"profile-{Guid.NewGuid():N}");
        bool desktopCapture = Environment.GetEnvironmentVariable("BANJIAN_MOTION_DESKTOP_CAPTURE") == "1";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var checks = new List<string>();
        var sizes = new List<object>();
        var traces = new Dictionary<string, List<DockFrame>>();
        var captureEvents = new Dictionary<string, DateTimeOffset>();
        MainWindow? current = null;
        string? error = "The dock motion checks did not finish.";
        AppBuilder.Configure(() => new Banjian.App { Profile = profile }).UseBoardDesktop().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                Require(!CloakWindows && InitializeTouchInjection(1, 3),
                    "Win32 touch input is available in an interactive session", checks);
                foreach ((int width, int height) in new[] { (840, 600), (1280, 720) })
                {
                    string size = $"{width}x{height}";
                    var (window, model) = await Open(Path.Combine(profile, size), width, height, BoardPresentation.Spread);
                    current = window;
                    window.AnimationPreference = () => true;
                    window.Topmost = true;
                    window.Activate();
                    await Until(() => IsForeground(window), "test window takes foreground");
                    await KeepClientOnScreen(window, size);
                    // Leave any dock tooltip from an earlier touch before targeting a menu.
                    PixelPoint neutral = window.PointToScreen(new Point(12, 100));
                    if (!SetDockTestCursorPosition(neutral.X, neutral.Y))
                        throw new InvalidOperationException("The test could not clear the previous pointer position.");
                    await WaitForLayout();
                    sizes.Add(WindowSize(window));

                    var displayButton = Named<Button>(window, "DockDisplay");
                    var toolsButton = Named<Button>(window, "DockTools");
                    var display = (DockFlyout)displayButton.Flyout!;
                    var tools = (DockFlyout)toolsButton.Flyout!;
                    var displayContent = (Control)display.Content!;
                    var toolsContent = (Control)tools.Content!;

                    var displayFrames = await Capture("display", async () =>
                    {
                        await Tap(displayButton);
                        await Until(() => Display() is { Opacity: >= .999 }, "display reaches full opacity");
                        await Task.Delay(60, stop.Token);
                        Escape();
                        await Until(() => !display.IsOpen && Display() is null && displayButton.IsFocused,
                            "Escape dismisses display and returns focus");
                        await Task.Delay(35, stop.Token);
                    });
                    CheckEntrance(displayFrames.Select(frame => frame.Display), displayButton, "display");
                    Require(displayFrames.Last() is { DisplayOpen: false, Display: null },
                        $"{size}: Escape removes the display popup and returns to its dock button", checks);

                    var toolsFrames = await Capture("tools", async () =>
                    {
                        await Tap(toolsButton);
                        await Until(() => Tools() is { Opacity: >= .999 }, "tools reaches full opacity");
                        await Task.Delay(60, stop.Token);
                        await Tap(window, new Point(12, 100));
                        await Until(() => !tools.IsOpen && Tools() is null, "outside touch dismisses tools");
                        await Task.Delay(35, stop.Token);
                    });
                    CheckEntrance(toolsFrames.Select(frame => frame.Tools), toolsButton, "tools");
                    Require(toolsFrames.Last() is { ToolsOpen: false, Tools: null } && !model.NoticeCenterOpen,
                        $"{size}: touching the board outside tools never activates a menu row", checks);

                    var school = toolsContent.GetVisualDescendants().OfType<Button>()
                        .Single(button => AutomationProperties.GetAutomationId(button) == "DockSchoolConnection");
                    var largeText = displayContent.GetVisualDescendants().OfType<Button>()
                        .Single(button => AutomationProperties.GetAutomationId(button) == "DockDistanceTextLarge");
                    var fullscreen = displayContent.GetVisualDescendants().OfType<Button>()
                        .Single(button => AutomationProperties.GetAutomationId(button) == "FullScreenToggle");
                    int schoolClicks = 0;
                    school.Click += (_, _) => schoolClicks++;
                    var rapidFrames = await Capture("interrupt-to-tools", async () =>
                    {
                        await Tap(displayButton);
                        await Until(() => Display() is { Animating: true, Opacity: < .999 }, "display is still entering");
                        Escape();
                        await Until(() => !display.IsOpen && Display() is null, "cancel removes the entering display");
                        await Tap(toolsButton);
                        await Until(() => Tools() is { Animating: true }, "tools opens immediately after canceled display");
                        // Leave the settled menu on screen for the recording. The ordinary run taps it during entry.
                        if (desktopCapture)
                        {
                            await Until(() => Tools() is { Animating: false, Opacity: >= .999 }, "tools finishes on camera");
                            await Task.Delay(120, stop.Token);
                        }
                        await Tap(school);
                        await Until(() => !tools.IsOpen && Tools() is null && model.NoticeConnectionOpen,
                            "touching school opens its form with the popup gone");
                        await Task.Delay(75, stop.Token);
                    });
                    Require(rapidFrames.Any(frame => frame.ToolsOpen) &&
                        rapidFrames.All(frame => !frame.DisplayOpen || !frame.ToolsOpen) &&
                        rapidFrames.Last() is { DisplayOpen: false, ToolsOpen: false, Display: null, Tools: null } &&
                        !display.IsEntranceAnimating && !tools.IsEntranceAnimating && schoolClicks == 1,
                        $"{size}: interrupting display to open tools leaves no stale popup and school opens once", checks);
                    Escape();
                    await Until(() => !model.NoticeConnectionOpen && !model.NoticeCenterOpen && toolsButton.IsFocused,
                        "Escape closes school settings and returns directly to the tools button");

                    await Capture("queued-close-reopen", async () =>
                    {
                        await Tap(displayButton);
                        await Until(() => Display() is not null, "display opens before its deferred close");
                        display.HideAfterCommand();
                        display.Hide();
                        display.ShowAt(displayButton);
                        await Until(() => Display() is { Opacity: >= .999 }, "reopened display settles");
                        Require(display.IsOpen, $"{size}: a deferred close cannot close a later opening", checks);
                        Escape();
                        await Until(() => !display.IsOpen && Display() is null, "Escape dismisses reopened display");
                    });

                    window.AnimationPreference = () => false;
                    var reducedFrames = await Capture("reduce-motion", async () =>
                    {
                        await Tap(displayButton);
                        await Until(() => Display() is not null, "display opens with reduced motion");
                        await Task.Delay(45, stop.Token);
                        await Tap(largeText);
                        await Until(() => model.BoardDistanceLargeActive && display.IsOpen && Display() is not null,
                            "the larger distance text activates without dismissing display");
                        Require(model.BoardOnePageActive, $"{size}: changing distance text leaves the active board mode in place", checks);
                        var windowedSize = window.ClientSize;
                        await Tap(fullscreen);
                        await Until(() => !display.IsOpen && Display() is null && window.WindowState == WindowState.FullScreen,
                            "fullscreen activates and dismisses display");
                        Escape();
                        await Until(() => window.WindowState != WindowState.FullScreen &&
                            Math.Abs(window.ClientSize.Width - windowedSize.Width) < 2 &&
                            Math.Abs(window.ClientSize.Height - windowedSize.Height) < 2,
                            "Escape restores the window and its client area after fullscreen");
                        await WaitForLayout();
                        await Tap(toolsButton);
                        await Until(() => Tools() is not null, "tools opens with reduced motion");
                        await Task.Delay(45, stop.Token);
                        Escape();
                        await Until(() => !tools.IsOpen && Tools() is null && toolsButton.IsFocused,
                            "Escape dismisses reduced-motion tools");
                        await Task.Delay(35, stop.Token);
                    });
                    Require(reducedFrames.Any(frame => frame.Display is not null) && reducedFrames.Any(frame => frame.Tools is not null) &&
                        reducedFrames.SelectMany(frame => new[] { frame.Display, frame.Tools })
                            .All(visual => visual is null or { Opacity: >= .999, Animating: false }),
                        $"{size}: both reduced-motion menus appear fully opaque and options still work", checks);

                    if (desktopCapture)
                    {
                        File.WriteAllText(Path.Combine(output, $"capture-done-{size}.ok"), "");
                        await WaitForNotice(() => File.Exists(Path.Combine(output, $"capture-ended-{size}.ok")), timeoutSeconds: 12);
                    }
                    window.Close();
                    current = null;

                    DockVisual? Display() => Observe(display, displayContent);
                    DockVisual? Tools() => Observe(tools, toolsContent);

                    async Task Tap(Control target, Point? local = null)
                    {
                        if (!IsForeground(window))
                            throw new InvalidOperationException("The dock motion test lost foreground input.");
                        PixelPoint pixel = target.PointToScreen(local ?? new Point(target.Bounds.Width / 2, target.Bounds.Height / 2));
                        var point = new TouchPoint { X = pixel.X, Y = pixel.Y };
                        nint expected = TopLevel.GetTopLevel(target)?.TryGetPlatformHandle()?.Handle ?? 0;
                        nint actual = WindowFromPoint(point);
                        if (expected == 0 || actual != expected)
                            throw new InvalidOperationException(
                                $"The touch point {pixel} for {AutomationProperties.GetAutomationId(target)} " +
                                $"hits window 0x{actual:X} instead of 0x{expected:X}.");
                        SendTouch(PressTouchDown, point);
                        try { await Task.Delay(target == displayButton || target == toolsButton ? 45 : 30, stop.Token); }
                        finally { SendTouch(PressTouchUp, point); }
                    }

                    void Escape()
                    {
                        if (!IsForeground(window))
                            throw new InvalidOperationException("The dock motion test lost foreground keyboard input.");
                        keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                        keybd_event(0x1B, 0, 2, UIntPtr.Zero);
                    }

                    async Task<List<DockFrame>> Capture(string scenario, Func<Task> action)
                    {
                        var frames = new List<DockFrame>();
                        traces.Add($"{size}/{scenario}", frames);
                        captureEvents.Add($"{size}/{scenario}", DateTimeOffset.UtcNow);
                        var clock = Stopwatch.StartNew();
                        bool recording = true;
                        window.RequestAnimationFrame(Frame);
                        try { await action(); }
                        finally { recording = false; }
                        if (desktopCapture) await Task.Delay(180, stop.Token);
                        return frames;

                        void Frame(TimeSpan _)
                        {
                            if (!recording) return;
                            frames.Add(new(clock.Elapsed.TotalMilliseconds, display.IsOpen, tools.IsOpen, Display(), Tools()));
                            window.RequestAnimationFrame(Frame);
                        }
                    }

                    void CheckEntrance(IEnumerable<DockVisual?> frames, Button opener, string menu)
                    {
                        var visuals = frames.OfType<DockVisual>().ToArray();
                        Require(visuals.Any(visual => visual.Opacity is > .1 and < .999) &&
                            visuals.LastOrDefault() is { Opacity: >= .999 },
                            $"{size}: {menu} presents intermediate opacity and settles", checks);
                        var settled = visuals.Last();
                        PixelPoint anchor = opener.PointToScreen(default);
                        Require(visuals.All(visual => visual.Origin == settled.Origin && visual.Size == settled.Size) &&
                            settled.Origin.Y + settled.Size.Height * window.RenderScaling <= anchor.Y + 2,
                            $"{size}: {menu} keeps its menu rectangle stationary above the dock", checks);
                    }
                }
                error = null;
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                current?.Close();
                var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
                File.WriteAllText(Path.Combine(output, "dock-frames.json"), JsonSerializer.Serialize(traces, json));
                if (desktopCapture)
                    File.WriteAllText(Path.Combine(output, "capture-events.json"), JsonSerializer.Serialize(captureEvents, json));
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", os = Environment.OSVersion.VersionString,
                    sizes, checks, error, input = "Win32 touch injection and Escape keyboard input"
                }, json));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task Until(Func<bool> ready, string description)
        {
            var clock = Stopwatch.StartNew();
            while (!ready())
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(3)) throw new TimeoutException(description);
                await Task.Delay(8, stop.Token);
            }
        }

        async Task KeepClientOnScreen(Window window, string size)
        {
            PixelRect screen = window.Screens.ScreenFromWindow(window)?.Bounds ??
                throw new InvalidOperationException("The dock motion test window has no desktop screen.");
            PixelPoint origin = window.PointToScreen(default);
            Point clientEnd = new(window.ClientSize.Width, window.ClientSize.Height);
            PixelPoint edge = window.PointToScreen(clientEnd);
            int width = edge.X - origin.X, height = edge.Y - origin.Y;
            if (width > screen.Width || height > screen.Height)
                throw new InvalidOperationException($"The {size} dock motion test window does not fit its screen.");
            var within = new PixelPoint(Math.Clamp(origin.X, screen.X, screen.Right - width),
                Math.Clamp(origin.Y, screen.Y, screen.Bottom - height));
            if (within != origin)
                window.Position = new(window.Position.X + within.X - origin.X, window.Position.Y + within.Y - origin.Y);
            await WaitForLayout();
            if (!desktopCapture) return;
            origin = window.PointToScreen(default);
            edge = window.PointToScreen(clientEnd);
            File.WriteAllText(Path.Combine(output, $"capture-ready-{size}.json"), JsonSerializer.Serialize(new
            {
                x = origin.X, y = origin.Y, width = edge.X - origin.X, height = edge.Y - origin.Y,
                pid = Environment.ProcessId, scale = window.RenderScaling
            }));
            await WaitForNotice(() => File.Exists(Path.Combine(output, $"capture-start-{size}.ok")), timeoutSeconds: 12);
        }

        static bool IsForeground(Window window) =>
            window.TryGetPlatformHandle() is { Handle: var handle } && handle != 0 && GetForegroundWindow() == handle;

        static DockVisual? Observe(DockFlyout flyout, Control content)
        {
            var presenter = content.GetVisualAncestors().OfType<FlyoutPresenter>().FirstOrDefault();
            if (!flyout.IsOpen || presenter is null || presenter.Bounds.Width <= 0 ||
                TopLevel.GetTopLevel(presenter) is null) return null;
            return new(presenter.Opacity, flyout.IsEntranceAnimating, presenter.PointToScreen(default), presenter.Bounds.Size);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDockTestCursorPosition(int x, int y);
}
