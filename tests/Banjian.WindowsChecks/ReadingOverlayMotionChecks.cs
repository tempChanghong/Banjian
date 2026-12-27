using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed record ReadingMotionFrame(double Milliseconds, bool Animating, double ScrimOpacity, bool BoardEnabled,
        bool DetailVisible, double DetailY, bool NoticesVisible, double NoticeY, bool ExitImage, bool OpenerFocused,
        bool PanelArranged, double PanelOpacity);

    [SupportedOSPlatform("windows")]
    private static int CheckReadingOverlayMotion(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        bool desktopCapture = Environment.GetEnvironmentVariable("BANJIAN_MOTION_DESKTOP_CAPTURE") == "1";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(85));
        var checks = new List<string>();
        var sizes = new List<object>();
        var captures = new List<MotionCaptureEvent>();
        var traces = new Dictionary<string, List<ReadingMotionFrame>>();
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
                foreach ((int width, int height) in new[] { (840, 600), (1280, 720) })
                {
                    string size = $"{width}x{height}";
                    string longBody = string.Join('\n', Enumerable.Range(1, 28).Select(n =>
                        $"第 {n} 段，完成本章练习。写出推导依据，最后用另一种方法核对结果。"));
                    BoardCard[] fixture = TrialBoard.Cards.Select(card =>
                        card.IsFeatured ? card with { Body = longBody } : card).ToArray();
                    var (window, model) = await Open(Path.Combine(profile, size), width, height, BoardPresentation.Spread, trialCards: fixture);
                    current = window;
                    window.AnimationPreference = () => true;
                    if (!CloakWindows)
                    {
                        window.Topmost = desktopCapture;
                        window.Activate();
                        await WaitForNotice(() => GetForegroundWindow() == window.TryGetPlatformHandle()?.Handle);
                    }
                    Require(Math.Abs(window.ClientSize.Width - width) <= 1 && Math.Abs(window.ClientSize.Height - height) <= 1,
                        $"{size}: expected window size", checks);
                    sizes.Add(WindowSize(window));
                    var detail = Named<Control>(window, "DetailOverlay");
                    var notices = Named<NoticeWorkspace>(window, "NoticePanel");
                    var reader = Named<ScrollViewer>(window, "DetailReader");
                    var scrim = Named<Border>(window, "ReadingScrim");
                    var exit = Named<Image>(window, "ReadingExit");
                    var board = Named<ContentControl>(window, "BoardSurface");
                    var card = CardButtons(window).Single(button => button.CommandParameter is BoardCard { IsFeatured: true });
                    var dock = Named<Button>(window, "DockNotices");
                    Button opener = card;
                    SchoolNotice first = model.Notices.Single();
                    var second = first with { Id = "second-motion-notice", Title = "校内通知 · 书面示例", Content = "课后请将教室门窗关好。" };
                    model.SetLayoutReplayNotices([first, second]);
                    await WaitForLayout();

                    if (desktopCapture) await BeginCapture(window, size);
                    Require(!detail.IsEffectivelyVisible && !notices.IsEffectivelyVisible && !scrim.IsVisible &&
                            !scrim.IsHitTestVisible && !detail.IsKeyboardFocusWithin && !notices.IsKeyboardFocusWithin &&
                            board.IsEffectivelyEnabled, $"{size}: preparing scroll templates leaves both readers inactive", checks);
                    var opening = await Record("detail-open", () => Tap(card));
                    Require(opening.FirstOrDefault(f => f.DetailVisible && f.PanelArranged) is
                            { NoticesVisible: false, PanelOpacity: > 0, ScrimOpacity: > 0, BoardEnabled: false },
                        $"{size}: the first arranged detail frame shows content and shields the board", checks);
                    Require(opening.Any(frame => frame.Animating && frame.DetailVisible && frame.DetailY > .1) &&
                            model.Detail?.Body == longBody && detail.IsEffectivelyVisible && !board.IsEffectivelyEnabled &&
                            Math.Abs(Offset(detail)) < .1 && (CloakWindows || reader.IsFocused),
                        $"{size}: real detail opener animates in, focuses the reader and keeps the full original text", checks);
                    reader.Offset = new(0, 320);
                    await WaitForLayout();
                    Require(reader.Offset.Y > 250 && !window.IsReadingOverlayAnimating,
                        $"{size}: long homework scrolls in place without triggering a new entrance", checks);

                    double savedOffset = reader.Offset.Y;
                    var detailClose = await Record("detail-close", Back);
                    Require(detailClose.Any(frame => !frame.DetailVisible && frame.ExitImage && frame.BoardEnabled && frame.Animating) &&
                            !detail.IsEffectivelyVisible && !detail.IsEffectivelyEnabled && !exit.IsEffectivelyVisible &&
                            (CloakWindows || card.IsFocused),
                        $"{size}: Escape ends real detail input, animates only its exit image and returns to the same card", checks);
                    if (!CloakWindows)
                        Require(detailClose.Any(frame => frame.ExitImage && frame.OpenerFocused),
                            $"{size}: detail releases board focus before its visual exit completes", checks);

                    opener = dock;
                    var noticeOpening = await Record("notice-open", () => Tap(dock));
                    Require(noticeOpening.FirstOrDefault(f => f.NoticesVisible && f.PanelArranged) is
                            { DetailVisible: false, PanelOpacity: > 0, ScrimOpacity: > 0, BoardEnabled: false },
                        $"{size}: the first arranged notice frame shows content and shields the board", checks);
                    Require(noticeOpening.Any(frame => frame.Animating && frame.NoticesVisible && frame.NoticeY > .1) &&
                            notices.IsEffectivelyVisible && model.SelectedNotice?.Id == first.Id && !board.IsEffectivelyEnabled &&
                            Math.Abs(Offset(notices.MotionPanel)) < .1,
                        $"{size}: notification center animates once and displays the original active notice", checks);
                    var noticeList = Named<ItemsControl>(window, "NoticeList");
                    var row = noticeList.GetVisualDescendants().OfType<Button>()
                        .Single(button => button.CommandParameter is SchoolNotice item && item.Id == second.Id);
                    var rowFrames = await Record("notice-select", () => Trigger(row));
                    Require(rowFrames.Count > 0 && rowFrames.All(frame => !frame.Animating && Math.Abs(frame.NoticeY) < .1) &&
                            model.SelectedNotice?.Id == second.Id && Named<TextBlock>(window, "NoticeBody").Text == second.Content,
                        $"{size}: selecting a different notice updates body and selection without replaying motion", checks);
                    var connection = Named<Button>(window, "OpenNoticeConnection");
                    var connectionFrames = await Record("notice-connection", () => Trigger(connection));
                    Require(connectionFrames.Count > 0 && connectionFrames.All(frame => !frame.Animating && frame.NoticesVisible) &&
                            model.NoticeConnectionOpen,
                        $"{size}: connection subview opens inside the settled notice center", checks);
                    var returnFrames = await Record("notice-connection-return", Back);
                    Require(returnFrames.Count > 0 && returnFrames.All(frame => !frame.Animating && frame.NoticesVisible) &&
                            model.NoticeCenterOpen && !model.NoticeConnectionOpen && model.SelectedNotice?.Id == second.Id &&
                            (CloakWindows || connection.IsFocused),
                        $"{size}: Escape returns from connection to the original selected notice without replaying motion", checks);
                    var noticeClose = await Record("notice-close", () => Tap(Named<Button>(window, "CloseNotices")));
                    Require(noticeClose.Any(frame => !frame.NoticesVisible && frame.ExitImage && frame.BoardEnabled && frame.Animating) &&
                            !notices.IsEffectivelyVisible && !notices.IsEffectivelyEnabled && !exit.IsEffectivelyVisible &&
                            (CloakWindows || dock.IsFocused),
                        $"{size}: closing notifications detaches live controls and restores the dock", checks);
                    if (!CloakWindows)
                        Require(noticeClose.Any(frame => frame.ExitImage && frame.OpenerFocused),
                            $"{size}: notification center returns focus before its visual exit completes", checks);

                    opener = card;
                    await Record("quick-reversal", async () =>
                    {
                        Mark("quick-reversal-open-trigger");
                        await Trigger(card);
                        await WaitForFrame(() => detail.IsEffectivelyVisible && window.IsReadingOverlayAnimating &&
                            detail.Opacity > .35 && Offset(detail) > .1);
                        Mark("quick-reversal-close-trigger");
                        await Trigger(Named<Button>(window, "CloseAssignmentDetail"));
                        Require(scrim.IsVisible && scrim.IsHitTestVisible,
                            $"{size}: the closing reader blocks pointer input to the underlying board", checks);
                        double before = scrim.Opacity;
                        await WaitForFrame(() => board.IsEffectivelyEnabled && window.IsReadingOverlayAnimating &&
                            scrim.Opacity < before - .02);
                        Mark("quick-reversal-reopen-trigger");
                        await Trigger(card);
                    });
                    Require(model.Detail?.Body == longBody && detail.IsEffectivelyVisible && !exit.IsEffectivelyVisible &&
                            !board.IsEffectivelyEnabled && Math.Abs(Offset(detail)) < .1 &&
                            Math.Abs(reader.Offset.Y - savedOffset) < 1 && (CloakWindows || reader.IsFocused),
                        $"{size}: reopening during exit restores the same article at {savedOffset} DIP (actual {reader.Offset.Y})", checks);

                    opener = dock;
                    await Record("switch-overlay", async () =>
                    {
                        Mark("switch-overlay-close-trigger");
                        await Trigger(Named<Button>(window, "CloseAssignmentDetail"));
                        await WaitForFrame(() => board.IsEffectivelyEnabled && window.IsReadingOverlayAnimating);
                        Mark("switch-overlay-open-trigger");
                        await Trigger(dock);
                    });
                    Require(!detail.IsEffectivelyVisible && notices.IsEffectivelyVisible && !exit.IsEffectivelyVisible &&
                            !board.IsEffectivelyEnabled && model.NoticeCenterOpen && model.SelectedNotice?.Id == second.Id &&
                            (CloakWindows || Named<Button>(window, "CloseNotices").IsFocused),
                        $"{size}: switching overlays mid-exit keeps the new notification center and its original selection", checks);
                    await Back();
                    await WaitForNotice(() => !window.IsReadingOverlayAnimating);

                    window.AnimationPreference = () => false;
                    var reduced = await Record("reduced-motion", async () =>
                    {
                        await Trigger(card);
                        Require(detail.IsEffectivelyVisible && Math.Abs(Offset(detail)) < .1 && !window.IsReadingOverlayAnimating,
                            $"{size}: reduced motion opens directly to the detail", checks);
                        await Trigger(Named<Button>(window, "CloseAssignmentDetail"));
                        await Trigger(dock);
                        Require(notices.IsEffectivelyVisible && Math.Abs(Offset(notices.MotionPanel)) < .1 && !window.IsReadingOverlayAnimating,
                            $"{size}: reduced motion opens directly to notifications", checks);
                        await Trigger(Named<Button>(window, "CloseNotices"));
                    });
                    Require(reduced.Count > 0 && reduced.All(frame => !frame.Animating && !frame.ExitImage) &&
                            !detail.IsEffectivelyVisible && !notices.IsEffectivelyVisible && !scrim.IsEffectivelyVisible &&
                            (CloakWindows || dock.IsFocused),
                        $"{size}: reduced motion leaves neither exit imagery nor stale focus", checks);

                    window.AnimationPreference = () => true;
                    opener = card;
                    await Record("detail-scope-change", async () =>
                    {
                        await Trigger(card);
                        await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                        await Trigger(Named<Button>(window, "CloseAssignmentDetail"));
                        await WaitForFrame(() => !model.HasDetail && exit.Source is not null && window.IsReadingOverlayAnimating);
                        var oldScope = model.ReadingScope;
                        model.NextBoardDateCommand.Execute(null);
                        Require(model.ReadingScope.Date != oldScope.Date && exit.Source is null && !scrim.IsEffectivelyVisible &&
                                board.IsEffectivelyEnabled && !window.IsReadingOverlayAnimating,
                            $"{size}: changing dates immediately removes the previous day's exit image", checks);
                        model.TodayBoardDateCommand.Execute(null);
                    });

                    if (desktopCapture)
                    {
                        File.WriteAllText(Path.Combine(output, $"capture-done-{size}.ok"), "");
                        await WaitForNotice(() => File.Exists(Path.Combine(output, $"capture-ended-{size}.ok")), timeoutSeconds: 12);
                    }
                    window.Close();
                    current = null;

                    void Mark(string action) => captures.Add(new(size, action, DateTimeOffset.UtcNow));

                    async Task<List<ReadingMotionFrame>> Record(string action, Func<Task> act)
                    {
                        var frames = new List<ReadingMotionFrame>();
                        traces.Add($"{size}/{action}", frames);
                        var elapsed = Stopwatch.StartNew();
                        bool recording = true;
                        Mark(action + "-start");
                        window.RequestAnimationFrame(Sample);
                        try
                        {
                            await act();
                            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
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
                            var panel = notices.IsEffectivelyVisible ? notices.MotionPanel : detail;
                            frames.Add(new(elapsed.Elapsed.TotalMilliseconds, window.IsReadingOverlayAnimating, scrim.Opacity,
                                board.IsEffectivelyEnabled, detail.IsEffectivelyVisible, Offset(detail), notices.IsEffectivelyVisible,
                                Offset(notices.MotionPanel), exit.IsEffectivelyVisible && exit.Source is not null, opener.IsFocused,
                                panel.IsArrangeValid && panel.Bounds.Width > 0 && panel.Bounds.Height > 0, panel.Opacity));
                            window.RequestAnimationFrame(Sample);
                        }
                    }

                    async Task WaitForFrame(Func<bool> ready)
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        while (!ready())
                        {
                            var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            window.RequestAnimationFrame(_ => next.TrySetResult());
                            await next.Task.WaitAsync(timeout.Token);
                        }
                    }

                    async Task Tap(Button button)
                    {
                        if (CloakWindows)
                        {
                            await Trigger(button);
                            return;
                        }
                        PixelPoint pixel = button.PointToScreen(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));
                        var point = new TouchPoint { X = pixel.X, Y = pixel.Y };
                        if (GetForegroundWindow() != window.TryGetPlatformHandle()?.Handle ||
                            WindowFromPoint(point) != GetForegroundWindow())
                            throw new InvalidOperationException("The touch target is outside the foreground window.");
                        SendTouch(0x10006, point);
                        await Task.Delay(40);
                        SendTouch(0x40000, point);
                        await WaitForFrame(() => !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible);
                    }

                    async Task Back()
                    {
                        bool connectionOpen = model.NoticeConnectionOpen;
                        if (CloakWindows)
                            model.Back();
                        else
                        {
                            if (GetForegroundWindow() != window.TryGetPlatformHandle()?.Handle)
                                throw new InvalidOperationException("The test window lost keyboard focus.");
                            keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                            keybd_event(0x1B, 0, 2, UIntPtr.Zero);
                        }
                        await WaitForFrame(() => connectionOpen ? !model.NoticeConnectionOpen :
                            !model.HasDetail && !model.NoticeCenterOpen);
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
                    input = CloakWindows ? "Avalonia UI Automation" : "Win32 touch, keyboard and UI Automation",
                    frameClock = "Avalonia animation frame callbacks; not display presentation measurements", desktopCapture
                }, json));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return completed ? 0 : 1;

        static double Offset(Control panel) => panel.RenderTransform?.Value.M32 ?? 0;

        static async Task Trigger(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
                throw new InvalidOperationException($"Unavailable reading button: {button.Content}");
            var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClick(object? sender, RoutedEventArgs args) => clicked.TrySetResult();
            button.Click += OnClick;
            try
            {
                ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                await clicked.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            finally { button.Click -= OnClick; }
        }

        async Task BeginCapture(MainWindow window, string size)
        {
            PixelRect screen = window.Screens.ScreenFromWindow(window)?.Bounds ??
                throw new InvalidOperationException("The recording window has no desktop screen.");
            PixelPoint origin = window.PointToScreen(default);
            Point clientEnd = new(window.ClientSize.Width, window.ClientSize.Height);
            PixelPoint edge = window.PointToScreen(clientEnd);
            int width = edge.X - origin.X, height = edge.Y - origin.Y;
            if (width > screen.Width || height > screen.Height)
                throw new InvalidOperationException($"The {size} recording window exceeds {screen}.");
            var within = new PixelPoint(Math.Clamp(origin.X, screen.X, screen.Right - width),
                Math.Clamp(origin.Y, screen.Y, screen.Bottom - height));
            if (within != origin)
            {
                window.Position = new(window.Position.X + within.X - origin.X, window.Position.Y + within.Y - origin.Y);
                await WaitForLayout();
                origin = window.PointToScreen(default);
                edge = window.PointToScreen(clientEnd);
            }
            Require(origin.X >= screen.X && origin.Y >= screen.Y && edge.X <= screen.Right && edge.Y <= screen.Bottom,
                $"{size}: the whole physical client rectangle is on screen", checks);
            File.WriteAllText(Path.Combine(output, $"capture-ready-{size}.json"), JsonSerializer.Serialize(new
            {
                x = origin.X, y = origin.Y, width = edge.X - origin.X, height = edge.Y - origin.Y,
                pid = Environment.ProcessId, scale = window.RenderScaling
            }, json));
            await WaitForNotice(() => File.Exists(Path.Combine(output, $"capture-start-{size}.ok")), timeoutSeconds: 12);
        }
    }
}
