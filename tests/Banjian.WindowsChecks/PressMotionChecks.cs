using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Banjian;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private const uint PressTouchDown = 0x10006;
    private const uint PressTouchMove = 0x20006;
    private const uint PressTouchUp = 0x40000;

    private sealed record PressFrame(double Milliseconds, bool Pressed, bool HitTargetUnchanged, PressVisual Visual);
    private sealed record PressVisual(string? Fill, string? Outline, double ScaleX, double ScaleY);

    [SupportedOSPlatform("windows")]
    private static int CheckPressMotion(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, $"profile-{Guid.NewGuid():N}");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var checks = new List<string>();
        var sizes = new List<object>();
        var traces = new Dictionary<string, List<PressFrame>>();
        MainWindow? current = null;
        string? error = "The press check did not finish.";
        AppBuilder.Configure(() => new Banjian.App { Profile = profile }).UseBoardDesktop().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                Require(!CloakWindows && InitializeTouchInjection(1, 3),
                    "Interactive test window can receive Win32 touch input", checks);
                foreach ((int width, int height) in new[] { (840, 600), (1280, 720) })
                {
                    string size = $"{width}x{height}";
                    var (window, model) = await Open(Path.Combine(profile, size), width, height, BoardPresentation.Spread);
                    current = window;
                    window.AnimationPreference = () => true;
                    window.Topmost = true;
                    window.Activate();
                    nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
                    await WaitForNotice(() => handle != 0 && GetForegroundWindow() == handle);
                    await KeepClientOnScreen(window);
                    sizes.Add(WindowSize(window));
                    bool sampledIntermediate = false;

                    var distance = Named<Button>(window, "BoardModeDistance");
                    var onePage = Named<Button>(window, "BoardModeOnePage");
                    var dockNotices = Named<Button>(window, "DockNotices");
                    var dockEntry = Named<Button>(window, "OpenEntry");
                    var display = Named<Button>(window, "DockDisplay");

                    await PressAndRelease(distance, "mode switch", () => model.BoardDistanceActive);
                    await PressAndRelease(dockNotices, "dock icon", () => model.NoticeCenterOpen);
                    await Invoke(Named<Button>(window, "CloseNotices"));
                    await PressAndRelease(dockEntry, "primary entry button", () => model.ShowLiveComposer,
                        releaseAtEdge: true);
                    await WaitForNotice(() => !window.IsQuickEntryAnimating);
                    var subject = SubjectButton(window, "数学");
                    await PressAndRelease(subject, "composer subject", () => model.LiveSaveDestination.StartsWith("数学", StringComparison.Ordinal));
                    await Invoke(Named<Button>(window, "LiveCloseEditor"));
                    await WaitForNotice(() => !window.IsQuickEntryAnimating);

                    await CancelGesture(onePage, disable: false);
                    await CancelGesture(onePage, disable: true);
                    Require(model.BoardDistanceActive,
                        $"{size}: slide-out and mid-press disable preserve the selected reading mode", checks);

                    int keyboardClicks = 0;
                    onePage.Click += (_, _) => keyboardClicks++;
                    Require(onePage.Focus(NavigationMethod.Tab), $"{size}: mode button accepts keyboard focus", checks);
                    try
                    {
                        EnsureForeground();
                        keybd_event(0x20, 0, 0, UIntPtr.Zero);
                        await WaitForNotice(() => onePage.IsPressed);
                        Require(onePage.IsFocused && keyboardClicks == 0,
                            $"{size}: Space holds the pressed state without invoking early or losing focus", checks);
                    }
                    finally { keybd_event(0x20, 0, 2, UIntPtr.Zero); }
                    await WaitForNotice(() => keyboardClicks == 1 && !onePage.IsPressed && !model.BoardDistanceActive);
                    Require(onePage.IsFocused, $"{size}: releasing Space activates once and keeps focus", checks);

                    var (menu, largeTextRow) = await OpenDisplayMenu("DockDistanceTextLarge");
                    await PressAndRelease(largeTextRow, "flyout distance text size",
                        () => model.BoardDistanceLargeActive && model.BoardOnePageActive && menu.IsOpen);
                    Require(sampledIntermediate,
                        $"{size}: press frames contain a scale strictly between rest and the held target", checks);
                    menu.Hide();
                    await WaitForLayout();

                    window.AnimationPreference = () => false;
                    await PressWithoutAnimation(distance, "reduced-motion board", () => model.BoardDistanceActive);
                    var (reducedMenu, standardTextRow) = await OpenDisplayMenu("DockDistanceTextStandard");
                    await PressWithoutAnimation(standardTextRow, "reduced-motion flyout",
                        () => model.BoardDistanceStandardActive && model.BoardDistanceActive && reducedMenu.IsOpen);
                    reducedMenu.Hide();

                    window.Close();
                    current = null;

                    async Task PressAndRelease(Button button, string name, Func<bool> activated, bool releaseAtEdge = false)
                    {
                        int clicks = 0;
                        button.Click += CountClick;
                        var rest = Appearance(button);
                        try
                        {
                            var frames = await Capture(name, button, async () =>
                            {
                                TouchPoint point = Center(button);
                                TouchPoint release = point;
                                SendTouch(PressTouchDown, point);
                                try
                                {
                                    await WaitForNotice(() => button.IsPressed);
                                    await Task.Delay(130, stop.Token);
                                    Require(clicks == 0, $"{size}: holding {name} does not click", checks);
                                    if (releaseAtEdge)
                                    {
                                        release.X = button.PointToScreen(default).X + 1;
                                        SendTouch(PressTouchMove, release);
                                    }
                                }
                                finally { SendTouch(PressTouchUp, release); }
                                await WaitForNotice(() => clicks == 1 && activated());
                                await WaitForNotice(() => !button.IsPressed && ScaleIs(Appearance(button), 1));
                            });
                            var held = frames.Where(frame => frame.Pressed).ToArray();
                            sampledIntermediate |= held.Any(frame => frame.Visual.ScaleX is > .9801 and < .9999);
                            Require(held.Any(frame => ScaleIs(frame.Visual, .98) && frame.Visual != rest) &&
                                held.All(frame => frame.HitTargetUnchanged) && ScaleIs(Appearance(button), 1),
                                $"{size}: {name} scales its own face to 98%, keeps its touch bounds and returns to 100%", checks);
                            if (releaseAtEdge)
                                Require(clicks == 1, $"{size}: releasing at the original left edge activates once", checks);
                        }
                        finally { button.Click -= CountClick; }

                        void CountClick(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => clicks++;
                    }

                    async Task CancelGesture(Button button, bool disable)
                    {
                        int clicks = 0;
                        button.Click += CountClick;
                        TouchPoint contact = Center(button);
                        TouchPoint release = contact;
                        SendTouch(PressTouchDown, contact);
                        try
                        {
                            await WaitForNotice(() => button.IsPressed);
                            if (disable) button.IsEnabled = false;
                            else
                            {
                                release.Y += (int)Math.Round((button.Bounds.Height + 16) * window.RenderScaling);
                                SendTouch(PressTouchMove, release);
                            }
                            await Task.Delay(100, stop.Token);
                        }
                        finally { SendTouch(PressTouchUp, release); }
                        await WaitForNotice(() => !button.IsPressed && ScaleIs(Appearance(button), 1));
                        button.IsEnabled = true;
                        button.Click -= CountClick;
                        Require(clicks == 0, $"{size}: {(disable ? "disabling while held" : "sliding out before release")} does not activate", checks);

                        void CountClick(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => clicks++;
                    }

                    async Task PressWithoutAnimation(Button button, string name, Func<bool> activated)
                    {
                        var rest = Appearance(button);
                        var frames = await Capture(name, button, async () =>
                        {
                            TouchPoint point = Center(button);
                            SendTouch(PressTouchDown, point);
                            try
                            {
                                await WaitForNotice(() => button.IsPressed);
                                await Task.Delay(130, stop.Token);
                            }
                            finally { SendTouch(PressTouchUp, point); }
                            await WaitForNotice(activated);
                        });
                        var held = frames.Where(frame => frame.Pressed).Select(frame => frame.Visual).Distinct().ToArray();
                        Require(held.Length == 1 && held[0] != rest && frames.All(frame => ScaleIs(frame.Visual, 1)),
                            $"{size}: {name} gives immediate press feedback and still activates", checks);
                    }

                    async Task<List<PressFrame>> Capture(string name, Button button, Func<Task> action)
                    {
                        var frames = new List<PressFrame>();
                        traces.Add($"{size}/{name}", frames);
                        var time = Stopwatch.StartNew();
                        Rect bounds = button.Bounds;
                        PixelPoint origin = button.PointToScreen(default);
                        bool recording = true;
                        window.RequestAnimationFrame(Sample);
                        try { await action(); }
                        finally { recording = false; }
                        return frames;

                        void Sample(TimeSpan _)
                        {
                            if (!recording) return;
                            bool pressed = button.IsPressed;
                            bool hitTargetUnchanged = button.Bounds == bounds &&
                                (!pressed || (TopLevel.GetTopLevel(button) is not null && button.PointToScreen(default) == origin));
                            frames.Add(new(time.Elapsed.TotalMilliseconds, pressed, hitTargetUnchanged, Appearance(button)));
                            window.RequestAnimationFrame(Sample);
                        }
                    }

                    async Task<(Flyout, Button)> OpenDisplayMenu(string rowId)
                    {
                        await Invoke(display);
                        var flyout = (Flyout)display.Flyout!;
                        await WaitForNotice(() => flyout.IsOpen);
                        var row = ((Control)flyout.Content!).GetVisualDescendants().OfType<Button>()
                            .Single(button => AutomationProperties.GetAutomationId(button) == rowId);
                        return (flyout, row);
                    }

                    TouchPoint Center(Button button)
                    {
                        EnsureForeground();
                        PixelPoint pixel = button.PointToScreen(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));
                        var point = new TouchPoint { X = pixel.X, Y = pixel.Y };
                        nint expected = TopLevel.GetTopLevel(button)?.TryGetPlatformHandle()?.Handle ?? 0;
                        if (expected == 0 || WindowFromPoint(point) != expected)
                            throw new InvalidOperationException("The touch target is outside its rendered window.");
                        return point;
                    }

                    void EnsureForeground()
                    {
                        if (GetForegroundWindow() != handle)
                            throw new InvalidOperationException("The press test window lost the foreground.");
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
                File.WriteAllText(Path.Combine(output, "press-frames.json"), JsonSerializer.Serialize(traces, json));
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", os = Environment.OSVersion.VersionString,
                    sizes, checks, error, input = "Win32 touch injection, keyboard and UI Automation"
                }, json));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        static PressVisual Appearance(Button button)
        {
            var presenter = button.GetVisualDescendants().OfType<ContentPresenter>()
                .FirstOrDefault(control => control.Name == "PART_ContentPresenter");
            if (presenter is null) return new(null, null, 1, 1);
            var matrix = presenter.RenderTransform?.Value ?? Matrix.Identity;
            return new((presenter.Background as ISolidColorBrush)?.Color.ToString(),
                (presenter.BorderBrush as ISolidColorBrush)?.Color.ToString(),
                matrix.M11, matrix.M22);
        }

        static bool ScaleIs(PressVisual visual, double value) =>
            Math.Abs(visual.ScaleX - value) < .0001 && Math.Abs(visual.ScaleY - value) < .0001;

        static async Task KeepClientOnScreen(Window window)
        {
            PixelRect screen = window.Screens.ScreenFromWindow(window)?.Bounds ??
                throw new InvalidOperationException("The press test window has no desktop screen.");
            PixelPoint origin = window.PointToScreen(default);
            PixelPoint edge = window.PointToScreen(new Point(window.ClientSize.Width, window.ClientSize.Height));
            int width = edge.X - origin.X, height = edge.Y - origin.Y;
            if (width > screen.Width || height > screen.Height)
                throw new InvalidOperationException("The press test window cannot fit on its desktop screen.");
            var within = new PixelPoint(Math.Clamp(origin.X, screen.X, screen.Right - width),
                Math.Clamp(origin.Y, screen.Y, screen.Bottom - height));
            if (within == origin) return;
            window.Position = new(window.Position.X + within.X - origin.X, window.Position.Y + within.Y - origin.Y);
            await WaitForLayout();
        }
    }
}
