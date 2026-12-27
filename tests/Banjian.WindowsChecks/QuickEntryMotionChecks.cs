using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed record MotionFrame(double Milliseconds, bool Animating, bool EntryOpen, double OffsetY,
        double ScrimOpacity, bool ScrimAcceptsPointer, bool EditorVisible, bool EditorEnabled, bool ExitFrameVisible, bool DockFocused,
        bool EditorArranged, double EditorOpacity);

    private sealed record MotionCaptureEvent(string Size, string Action, DateTimeOffset Utc);

    [SupportedOSPlatform("windows")]
    private static int CheckQuickEntryMotion(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        bool desktopCapture = Environment.GetEnvironmentVariable("BANJIAN_MOTION_DESKTOP_CAPTURE") == "1";
        bool nativeKeyboard = !CloakWindows && Environment.GetEnvironmentVariable("BANJIAN_NATIVE_KEYBOARD") == "1";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(95));
        var checks = new List<string>();
        var sizes = new List<object>();
        var captures = new List<MotionCaptureEvent>();
        var traces = new Dictionary<string, List<MotionFrame>>();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        string? error = null;
        MainWindow? current = null;
        bool completed = false;
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                Require(CloakWindows || InitializeTouchInjection(1, 3),
                    CloakWindows ? "Cloaked window uses automation invocation" : "Win32 touch injection is available", checks);
                foreach (var (width, height) in new[] { (840, 600), (1280, 720) })
                {
                    string size = $"{width}x{height}";
                    string windowProfile = Path.Combine(profile, size);
                    var (window, model) = await Open(windowProfile, width, height, BoardPresentation.Spread);
                    current = window;
                    window.AnimationPreference = () => true;
                    if (!CloakWindows)
                    {
                        window.Activate();
                        await WaitForNotice(() => GetForegroundWindow() == window.TryGetPlatformHandle()?.Handle);
                    }
                    Require(Math.Abs(window.ClientSize.Width - width) <= 1 && Math.Abs(window.ClientSize.Height - height) <= 1,
                        $"{size}: expected window size", checks);
                    sizes.Add(WindowSize(window));
                    var sheet = Named<LiveHomeworkComposer>(window, "LiveComposer");
                    var scrim = Named<Border>(window, "QuickEntryScrim");
                    var exit = Named<Image>(window, "QuickEntryExit");
                    var dock = Named<Button>(window, "OpenEntry");
                    var board = Named<ContentControl>(window, "BoardSurface");
                    var keyboardWasOpen = window.InputPane?.State == InputPaneState.Open;

                    if (desktopCapture)
                    {
                        window.Topmost = true;
                        window.Activate();
                        PixelPoint origin = window.PointToScreen(default);
                        PixelPoint edge = window.PointToScreen(new Point(window.ClientSize.Width, window.ClientSize.Height));
                        PixelRect screen = window.Screens.ScreenFromWindow(window)?.Bounds ??
                            throw new InvalidOperationException("The recording window has no desktop screen.");
                        int captureWidth = edge.X - origin.X;
                        int captureHeight = edge.Y - origin.Y;
                        if (captureWidth > screen.Width || captureHeight > screen.Height)
                            throw new InvalidOperationException($"{size}: the recording window exceeds {screen}.");
                        var inside = new PixelPoint(
                            Math.Clamp(origin.X, screen.X, screen.Right - captureWidth),
                            Math.Clamp(origin.Y, screen.Y, screen.Bottom - captureHeight));
                        if (inside != origin)
                        {
                            window.Position = new PixelPoint(window.Position.X + inside.X - origin.X,
                                window.Position.Y + inside.Y - origin.Y);
                            await WaitForLayout();
                            origin = window.PointToScreen(default);
                            edge = window.PointToScreen(new Point(window.ClientSize.Width, window.ClientSize.Height));
                        }
                        Require(origin.X >= screen.X && origin.Y >= screen.Y && edge.X <= screen.Right && edge.Y <= screen.Bottom,
                            $"{size}: the whole physical client rectangle is visible on the recording screen", checks);
                        File.WriteAllText(Path.Combine(output, $"capture-ready-{size}.json"), JsonSerializer.Serialize(new
                        {
                            x = origin.X, y = origin.Y, width = edge.X - origin.X, height = edge.Y - origin.Y,
                            pid = Environment.ProcessId, scale = window.RenderScaling
                        }, json));
                        await WaitForNotice(() => File.Exists(Path.Combine(output, $"capture-start-{size}.ok")), timeoutSeconds: 12);
                    }

                    Require(!sheet.IsEffectivelyVisible && !sheet.IsKeyboardFocusWithin && !scrim.IsVisible &&
                            !scrim.IsHitTestVisible && board.IsEffectivelyEnabled && !model.EntryOpen,
                        $"{size}: preparing scroll templates keeps entry hidden and input on the board", checks);
                    var opened = await Record("open", () => Tap(dock));
                    var editor = Named<LiveHomeworkComposer>(window, "LiveComposer").FindControl<TextBox>("LiveAssignmentEditor")!;
                    Require(opened.FirstOrDefault(f => f.EditorVisible && f.EditorArranged) is
                            { EditorEnabled: true, EditorOpacity: > 0, ScrimOpacity: > 0, ScrimAcceptsPointer: true },
                        $"{size}: the first arranged entry frame shows the editor and shields the board", checks);
                    Require(opened.Any(frame => frame.EntryOpen && frame.EditorVisible && frame.OffsetY > .1) &&
                            sheet.IsEffectivelyVisible && !board.IsEffectivelyEnabled && Math.Abs(OffsetY()) < .1,
                        $"{size}: opening moves the live sheet into its settled position", checks);
                    Require(!editor.IsFocused && (window.InputPane?.State == InputPaneState.Open) == keyboardWasOpen,
                        $"{size}: opening does not focus the text box or open the native input pane", checks);

                    await Task.Delay(250);
                    var closed = await Record("close", () => Tap(Named<Button>(window, "LiveCloseEditor")));
                    Require(closed.Any(frame => !frame.EntryOpen && !frame.EditorVisible && !frame.EditorEnabled && frame.ScrimAcceptsPointer &&
                                frame.ExitFrameVisible && frame.Animating) &&
                            !sheet.IsEffectivelyVisible && !sheet.IsEffectivelyEnabled && !exit.IsEffectivelyVisible &&
                            !exit.IsHitTestVisible && !exit.Focusable && !scrim.IsEffectivelyVisible && !scrim.IsHitTestVisible && board.IsEffectivelyEnabled,
                        $"{size}: the scrim intercepts taps only until the disabled editor finishes fading", checks);
                    if (!CloakWindows)
                        Require(dock.IsFocused && closed.Any(frame => frame is { EntryOpen: false, Animating: true, DockFocused: true }),
                            $"{size}: focus is restored to the dock while the exit animation is still running", checks);

                    await Task.Delay(250);
                    var reversed = await Record("quick-reversal", async () =>
                    {
                        Mark("quick-reversal-open-trigger");
                        await Trigger(dock);
                        do { await NextFrame(); }
                        while (window.IsQuickEntryAnimating && scrim.Opacity < .5);
                        Require(model.EntryOpen && window.IsQuickEntryAnimating && OffsetY() is > 0 and < 16,
                            $"{size}: close interrupts an opening that is still running", checks);
                        Mark("quick-reversal-close-trigger");
                        await Trigger(Named<Button>(window, "LiveCloseEditor"));
                        double turningOpacity = scrim.Opacity;
                        do { await NextFrame(); }
                        while (window.IsQuickEntryAnimating && scrim.Opacity >= turningOpacity - .04);
                        Require(!model.EntryOpen && window.IsQuickEntryAnimating && scrim.Opacity < turningOpacity,
                            $"{size}: reopen is requested while the exit is still running", checks);
                        Require(window.InputHitTest(BoundsIn(exit, window).Center) == scrim,
                            $"{size}: the fading editor shields the underlying board from a second tap", checks);
                        Mark("quick-reversal-reopen-trigger");
                        await Trigger(dock);
                    });
                    Require(model.EntryOpen && sheet.IsEffectivelyVisible && !exit.IsEffectivelyVisible &&
                            !board.IsEffectivelyEnabled && Math.Abs(OffsetY()) < .1 &&
                            reversed.Last().EntryOpen,
                        $"{size}: stale exit completion cannot hide the reopened editor", checks);

                    await Invoke(SubjectButton(window, "数学"));
                    const string seed = "写下每步的依据。";
                    const string draft = "完成练习册第 18 页，写出每步依据。";
                    editor.Text = seed;
                    Require(model.EditorText == seed && model.FlushDrafts(),
                        $"{size}: source draft is written before the storage conflict", checks);
                    string draftFile = Directory.GetFiles(Path.Combine(windowProfile, "school-homework"), "*.json").Single();
                    using (File.Open(draftFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        editor.Text = draft;
                        var failed = await Record("draft-write-blocked", () => Trigger(Named<Button>(window, "LiveCloseEditor")));
                        Require(model.HasLiveDraftStorageError && model.EntryOpen && sheet.IsEffectivelyVisible &&
                                !board.IsEffectivelyEnabled && editor.Text == draft && model.EditorText == draft &&
                                failed.All(frame => !frame.Animating && frame.EditorVisible && Math.Abs(frame.OffsetY) < .1) &&
                                Named<Button>(window, "LiveRetryDraftWrite").IsEffectivelyVisible,
                            $"{size}: a real file sharing conflict leaves the editor and draft in place and shows retry", checks);
                        await Snapshot(window, output, $"draft-write-blocked-{size}.png");
                    }
                    await Record("close-after-unlock", () => Trigger(Named<Button>(window, "LiveCloseEditor")));
                    Require(!model.HasLiveDraftStorageError && !model.EntryOpen && (CloakWindows || dock.IsFocused),
                        $"{size}: closing succeeds and restores focus after the file is unlocked", checks);

                    window.AnimationPreference = () => false;
                    var instantOpen = await Record("reduced-motion-open", () => Trigger(dock));
                    Require(model.EntryOpen && sheet.IsEffectivelyVisible && editor.Text == draft &&
                            instantOpen.All(frame => !frame.Animating && Math.Abs(frame.OffsetY) < .1),
                        $"{size}: reduced motion opens in place and restores the original draft", checks);
                    var instantClose = await Record("reduced-motion-close", () => Trigger(Named<Button>(window, "LiveCloseEditor")));
                    Require(!model.EntryOpen && !sheet.IsEffectivelyVisible && !exit.IsEffectivelyVisible &&
                            (CloakWindows || dock.IsFocused) && instantClose.All(frame => !frame.Animating),
                        $"{size}: reduced motion closes without a tail and still restores the dock focus", checks);

                    if (desktopCapture)
                    {
                        File.WriteAllText(Path.Combine(output, $"capture-done-{size}.ok"), "");
                        await WaitForNotice(() => File.Exists(Path.Combine(output, $"capture-ended-{size}.ok")), timeoutSeconds: 12);
                        window.Topmost = false;
                    }
                    if (nativeKeyboard)
                    {
                        window.AnimationPreference = () => true;
                        await Invoke(dock);
                        await WaitForNotice(() => !window.IsQuickEntryAnimating);
                        if (model.ActiveSubject != "数学") await Invoke(SubjectButton(window, "数学"));
                        await CheckNativeEntryKeyboard(window, editor, checks, output, publishHomework: false,
                            screenshot: $"native-keyboard-{size}.png");
                        await WaitForNotice(() => !window.IsQuickEntryAnimating);
                        Require(!model.EntryOpen && !sheet.IsEffectivelyVisible && !sheet.IsEffectivelyEnabled && dock.IsFocused &&
                                window.InputPane?.State != InputPaneState.Open,
                            $"{size}: native Chinese keyboard, closing, and clean dock focus pass together", checks);
                    }
                    window.Close();
                    current = null;

                    double OffsetY() => sheet.RenderTransform?.Value.M32 ?? 0;
                    void Mark(string action) => captures.Add(new(size, action, DateTimeOffset.UtcNow));

                    async Task<List<MotionFrame>> Record(string action, Func<Task> act)
                    {
                        var frames = new List<MotionFrame>();
                        traces.Add($"{size}/{action}", frames);
                        bool recording = true;
                        var elapsed = Stopwatch.StartNew();
                        Mark(action + "-start");
                        window.RequestAnimationFrame(Sample);
                        try
                        {
                            await act();
                            await WaitForNotice(() => !window.IsQuickEntryAnimating);
                            await WaitForLayout();
                        }
                        finally
                        {
                            recording = false;
                            Mark(action + "-end");
                        }
                        return frames;

                        void Sample(TimeSpan _)
                        {
                            if (!recording) return;
                            frames.Add(new(elapsed.Elapsed.TotalMilliseconds, window.IsQuickEntryAnimating, model.EntryOpen,
                                OffsetY(), scrim.Opacity, scrim.IsHitTestVisible, sheet.IsEffectivelyVisible,
                                sheet.IsEffectivelyEnabled, exit.IsEffectivelyVisible && exit.Source is not null, dock.IsFocused,
                                sheet.IsArrangeValid && sheet.Bounds.Width > 0 && sheet.Bounds.Height > 0, sheet.Opacity));
                            window.RequestAnimationFrame(Sample);
                        }
                    }

                    async Task NextFrame()
                    {
                        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        window.RequestAnimationFrame(_ => arrived.SetResult());
                        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    }

                    async Task Tap(Button target)
                    {
                        string tap = target == dock ? "open-tap" : "close-tap";
                        if (CloakWindows)
                        {
                            Mark(tap);
                            await Trigger(target);
                            return;
                        }
                        nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
                        PixelPoint pixel = target.PointToScreen(new(target.Bounds.Width / 2, target.Bounds.Height / 2));
                        var point = new TouchPoint { X = pixel.X, Y = pixel.Y };
                        if (handle == 0 || GetForegroundWindow() != handle || WindowFromPoint(point) != handle)
                            throw new InvalidOperationException("The touch target is outside the foreground test window.");
                        SendTouch(0x10006, point);
                        await Task.Delay(40);
                        Mark(tap);
                        SendTouch(0x40000, point);
                        if (target == dock) await WaitForNotice(() => model.EntryOpen);
                        else await WaitForNotice(() => !model.EntryOpen);
                    }
                }
                completed = true;
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                current?.Close();
                File.WriteAllText(Path.Combine(output, "capture-events.json"), JsonSerializer.Serialize(captures, json));
                File.WriteAllText(Path.Combine(output, "motion-frames.json"), JsonSerializer.Serialize(traces, json));
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = completed ? "PASSED" : "FAILED", os = Environment.OSVersion.VersionString, sizes, checks, error,
                    input = CloakWindows ? "Avalonia UI Automation" : "Win32 touch injection and UI Automation",
                    frameClock = "Avalonia animation frame callbacks; not display present measurements", desktopCapture, nativeKeyboard
                }, json));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return completed ? 0 : 1;

        static async Task Trigger(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
                throw new InvalidOperationException($"Unavailable entry button: {button.Content}");
            var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClick(object? _, RoutedEventArgs __) => clicked.TrySetResult();
            button.Click += OnClick;
            try
            {
                ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                await clicked.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            finally { button.Click -= OnClick; }
        }
    }
}
