using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed record BoardMotionFrame(double Milliseconds, bool Animating, double X, double Y, double Opacity,
        string? Page, bool Distance, string Date, bool PagerEnabled);

    [SupportedOSPlatform("windows")]
    private static int CheckBoardMotion(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        bool desktopCapture = Environment.GetEnvironmentVariable("BANJIAN_MOTION_DESKTOP_CAPTURE") == "1";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var checks = new List<string>();
        var sizes = new List<object>();
        var captures = new List<MotionCaptureEvent>();
        var traces = new Dictionary<string, List<BoardMotionFrame>>();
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
                    const int cardCount = 32;
                    string size = $"{width}x{height}";
                    string windowProfile = Path.Combine(profile, size);
                    new SchoolNoticeProfile(windowProfile).Save(new("https://127.0.0.1/", "SAMPLE", "DISPLAY",
                        new("isolated-motion", "motion-binding", "motion-school", "分页阅读 A 班")));
                    using var feed = new ReadingAnchorFeed(cardCount);
                    using var http = new HttpClient(feed, disposeHandler: false);
                    var (window, model) = await Open(windowProfile, width, height, BoardPresentation.Spread, new SchoolNoticeClient(http));
                    current = window;
                    window.AnimationPreference = () => true;
                    if (!CloakWindows)
                    {
                        window.Topmost = desktopCapture;
                        window.Activate();
                        await WaitForNotice(() => GetForegroundWindow() == window.TryGetPlatformHandle()?.Handle);
                    }
                    await WaitForNotice(() => model.AllCards.Count == cardCount);
                    Require(Math.Abs(window.ClientSize.Width - width) <= 1 && Math.Abs(window.ClientSize.Height - height) <= 1,
                        $"{size}: expected window size", checks);
                    sizes.Add(WindowSize(window));
                    var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single(item => item.IsEffectivelyVisible);
                    var plane = Named<Control>(window, "HomeworkMotionPlane");
                    var viewport = Named<Control>(window, "HomeworkMotionViewport");
                    var pager = Named<Control>(window, "HomeworkPager");
                    var status = Named<TextBlock>(window, "BoardPageStatus");
                    var next = Named<Button>(window, "NextBoardPage");
                    var previous = Named<Button>(window, "PreviousBoardPage");
                    var onePage = Named<Button>(window, "BoardModeOnePage");
                    var distance = Named<Button>(window, "BoardModeDistance");
                    var nextDate = Named<Button>(window, "BoardNextDate");
                    string originalDate = model.BoardDateText;
                    string originalTitle = model.AllCards[0].Title;
                    string first = VisibleCard().SubjectId;
                    Require(Settled() && !model.BoardDistanceActive && next.IsEnabled && !previous.IsEnabled &&
                            viewport.ClipToBounds && viewport.GetVisualDescendants().Contains(plane) &&
                            !viewport.GetVisualDescendants().Contains(pager),
                        $"{size}: initial data is static in a clipped canvas with a separate pager", checks);

                    if (desktopCapture) await BeginCapture(window, size);
                    var forward = await Record("page-next", () => Tap(next));
                    Require(forward.Any(frame => frame.Animating && frame.X > .1) &&
                            forward.All(frame => frame.X >= -.1 && Math.Abs(frame.Y) < .1 && frame.PagerEnabled) &&
                            VisibleCard().SubjectId != first && model.BoardDateText == originalDate,
                        $"{size}: next page enters from the right and leaves pagination usable", checks);
                    var backward = await Record("page-previous", () => Tap(previous));
                    Require(backward.Any(frame => frame.Animating && frame.X < -.1) &&
                            backward.All(frame => frame.X <= .1 && Math.Abs(frame.Y) < .1) && VisibleCard().SubjectId == first &&
                            !previous.IsEnabled && model.BoardDateText == originalDate,
                        $"{size}: previous page enters from the left and restores the first page", checks);

                    var toDistance = await Record("mode-distance", () => Tap(distance));
                    Require(model.BoardDistanceActive && VisibleCard().SubjectId == first && ModeEntrance(toDistance),
                        $"{size}: distance mode receives one entrance without horizontal drift", checks);
                    var toOnePage = await Record("mode-one-page", () => Tap(onePage));
                    Require(!model.BoardDistanceActive && VisibleCard().SubjectId == first && ModeEntrance(toOnePage),
                        $"{size}: one-page mode restores page one with the same neutral entrance", checks);

                    var reversed = await Record("quick-reversal", async () =>
                    {
                        next.Focus(NavigationMethod.Tab);
                        Mark("quick-reversal-next-trigger");
                        await TriggerBoardButton(next);
                        await WaitForForwardFrame("quick-reversal");
                        previous.Focus(NavigationMethod.Tab);
                        Mark("quick-reversal-prev-trigger");
                        await TriggerBoardButton(previous);
                        await WaitForFrame(() => board.IsBoardAnimating && X() < -.1);
                    });
                    Require(reversed.Any(ForwardInFlight) &&
                            reversed.Any(frame => frame.X < -.1) && VisibleCard().SubjectId == first &&
                            !previous.IsEnabled && (CloakWindows || next.IsFocused),
                        $"{size}: rapid reversal keeps the newest page and transfers focus to the enabled arrow", checks);

                    var switchedDate = await Record("date-change", async () =>
                    {
                        Mark("date-change-next-trigger");
                        await TriggerBoardButton(next);
                        await WaitForForwardFrame("date-change");
                        Mark("date-change-date-trigger");
                        await TriggerBoardButton(nextDate);
                        await WaitForNotice(() => model.BoardDateText != originalDate && model.AllCards.Count == cardCount &&
                            model.AllCards[0].Title != originalTitle && !previous.IsEnabled && Settled());
                    });
                    Require(switchedDate.Any(ForwardInFlight) &&
                            model.BoardDateText != originalDate && VisibleCard().SubjectId == model.AllCards[0].SubjectId &&
                            switchedDate.Any(frame => frame.Date != originalDate) && switchedDate.Where(frame => frame.Date != originalDate).All(IsStatic),
                        $"{size}: a date change interrupts motion and goes directly to page one", checks);

                    var refreshed = await Record("feed-refresh", async () =>
                    {
                        feed.Remove([first]);
                        await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                        model.RefreshNoticesCommand.Execute(null);
                        await WaitForNotice(() => model.AllCards.Count == cardCount - 1 && CardsContainNewFirst());
                    });
                    Require(refreshed.All(IsStatic) && VisibleCard().SubjectId == model.AllCards[0].SubjectId,
                        $"{size}: school refresh replaces content without replaying motion", checks);

                    var resized = await Record("resize", async () =>
                    {
                        window.Width = width - 16;
                        await WaitForNotice(() => window.ClientSize.Width < width - 10);
                        window.Width = width;
                        await WaitForNotice(() => Math.Abs(window.ClientSize.Width - width) <= 1);
                    });
                    Require(resized.All(IsStatic), $"{size}: resizing preserves a still canvas", checks);
                    var reselected = await Record("mode-reselect", () => Tap(onePage));
                    Require(reselected.All(IsStatic) && !model.BoardDistanceActive,
                        $"{size}: reselecting the current mode preserves a still canvas", checks);

                    window.AnimationPreference = () => false;
                    var reduced = await Record("reduced-motion", async () =>
                    {
                        await TriggerBoardButton(next);
                        await WaitForFrame(() => previous.IsEnabled);
                        Require(Settled() && VisibleCard().SubjectId != model.AllCards[0].SubjectId,
                            $"{size}: reduced motion still turns the homework page", checks);
                        await TriggerBoardButton(distance);
                        await WaitForFrame(() => model.BoardDistanceActive && !previous.IsEnabled);
                    });
                    Require(reduced.All(IsStatic) && model.BoardDistanceActive && VisibleCard().SubjectId == model.AllCards[0].SubjectId,
                        $"{size}: reduced motion switches layouts directly", checks);

                    if (desktopCapture)
                    {
                        File.WriteAllText(Path.Combine(output, $"capture-done-{size}.ok"), "");
                        await WaitForNotice(() => File.Exists(Path.Combine(output, $"capture-ended-{size}.ok")), timeoutSeconds: 12);
                    }
                    window.Close();
                    current = null;

                    BoardCard VisibleCard() => (BoardCard)CardButtons(window).First().CommandParameter!;
                    bool CardsContainNewFirst() => CardButtons(window).FirstOrDefault()?.CommandParameter is BoardCard card && card.SubjectId != first;
                    double X() => plane.RenderTransform?.Value.M31 ?? 0;
                    double Y() => plane.RenderTransform?.Value.M32 ?? 0;
                    Task WaitForForwardFrame(string action) => WaitForFrame(() => board.IsBoardAnimating &&
                        traces[$"{size}/{action}"].Any(ForwardInFlight));
                    bool Settled() => !board.IsBoardAnimating && Math.Abs(X()) < .1 && Math.Abs(Y()) < .1 && Math.Abs(plane.Opacity - 1) < .001;
                    void Mark(string action) => captures.Add(new(size, action, DateTimeOffset.UtcNow));

                    async Task<List<BoardMotionFrame>> Record(string action, Func<Task> act)
                    {
                        var frames = new List<BoardMotionFrame>();
                        traces.Add($"{size}/{action}", frames);
                        var elapsed = Stopwatch.StartNew();
                        bool recording = true;
                        Mark(action + "-start");
                        window.RequestAnimationFrame(Sample);
                        try
                        {
                            await act();
                            await WaitForLayout();
                            await WaitForFrame(Settled);
                        }
                        finally
                        {
                            recording = false;
                            Mark(action + "-end");
                        }
                        Require(frames.Count > 0 && frames.All(frame => Math.Abs(frame.X) <= 24 && Math.Abs(frame.Y) <= 24 &&
                                frame.Opacity >= .5 && frame.Opacity <= 1), $"{size}: {action} stays within the board motion bounds", checks);
                        if (desktopCapture) await Task.Delay(280, stop.Token);
                        return frames;

                        void Sample(TimeSpan _)
                        {
                            if (!recording) return;
                            frames.Add(new(elapsed.Elapsed.TotalMilliseconds, board.IsBoardAnimating, X(), Y(), plane.Opacity,
                                status.Text, model.BoardDistanceActive, model.BoardDateText, pager.IsEffectivelyEnabled));
                            window.RequestAnimationFrame(Sample);
                        }
                    }

                    async Task WaitForFrame(Func<bool> ready)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(3));
                        while (!ready())
                        {
                            var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            window.RequestAnimationFrame(_ => frame.TrySetResult());
                            await frame.Task.WaitAsync(timeout.Token);
                        }
                    }

                    async Task Tap(Button button)
                    {
                        if (CloakWindows)
                        {
                            await TriggerBoardButton(button);
                            return;
                        }
                        PixelPoint pixel = button.PointToScreen(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));
                        var point = new TouchPoint { X = pixel.X, Y = pixel.Y };
                        if (GetForegroundWindow() != window.TryGetPlatformHandle()?.Handle ||
                            WindowFromPoint(point) != GetForegroundWindow())
                            throw new InvalidOperationException("The board touch target is outside the foreground window.");
                        await TriggerBoardButton(button, async () =>
                        {
                            SendTouch(0x10006, point);
                            await Task.Delay(40);
                            SendTouch(0x40000, point);
                        });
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
                    input = CloakWindows ? "Avalonia UI Automation" : "Win32 touch and UI Automation",
                    frameClock = "Avalonia animation frame callbacks; not display presentation measurements", desktopCapture
                }, json));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return completed ? 0 : 1;

        static bool IsStatic(BoardMotionFrame frame) => !frame.Animating && Math.Abs(frame.X) < .1 &&
            Math.Abs(frame.Y) < .1 && Math.Abs(frame.Opacity - 1) < .001;

        static bool ForwardInFlight(BoardMotionFrame frame) => frame.Animating && frame.X is > .1 and < 19.75;

        static bool ModeEntrance(IEnumerable<BoardMotionFrame> frames) =>
            frames.Any(frame => frame.Animating && (Math.Abs(frame.Y) > .1 || frame.Opacity < .999)) &&
            frames.All(frame => Math.Abs(frame.X) < .1);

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

    private static async Task TriggerBoardButton(Button button, Func<Task>? click = null)
    {
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
            throw new InvalidOperationException($"Unavailable board button: {button.Content}");
        var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClick(object? sender, RoutedEventArgs args) => clicked.TrySetResult();
        button.Click += OnClick;
        try
        {
            if (click is null) ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            else await click();
            await clicked.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally { button.Click -= OnClick; }
    }
}
