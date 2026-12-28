using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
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
    private static bool HasReadingCue(Control card) =>
        card is Button body && TopLevel.GetTopLevel(card) is Window window &&
        ReaderFor(window, body) is { Bounds.Width: >= 44, Bounds.Height: >= 44 } reader &&
        AutomationProperties.GetAutomationId(reader) == "HomeworkReadAction" ||
        card.GetVisualDescendants().OfType<ClassroomIcon>().Any(icon => icon.IsEffectivelyVisible &&
            icon.Bounds.Width >= 14 && !icon.IsHitTestVisible &&
            AutomationProperties.GetAutomationId(icon) == "HomeworkDisclosure") ||
        VisibleText(card).Any(label => Text(label).EndsWith('›') && label.TextLayout.TextLines.All(line => !line.HasCollapsed));

    private static bool HasPageCounter(Window window, int count)
    {
        var status = Named<TextBlock>(window, "BoardPageStatus");
        return status.IsEffectivelyVisible && status.Text?.EndsWith($" / {count}") == true &&
            AutomationProperties.GetName(status)?.Contains("作业第") == true;
    }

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
        AppBuilder.Configure(() => new App { Profile = profile }).UseBoardDesktop().SetupWithoutStarting();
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
                    var mark = Named<Border>(window, "BoardReadingMark");
                    var normalInk = status.Foreground;
                    bool pageEmphasized = false, markShown = false;
                    status.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == TextBlock.ForegroundProperty && status.Foreground != normalInk)
                            pageEmphasized = true;
                    };
                    mark.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == Visual.OpacityProperty && mark.Opacity > 0) markShown = true;
                    };
                    var next = Named<Button>(window, "NextBoardPage");
                    var previous = Named<Button>(window, "PreviousBoardPage");
                    var onePage = Named<Button>(window, "BoardModeOnePage");
                    var distance = Named<Button>(window, "BoardModeDistance");
                    var nextDate = Named<Button>(window, "BoardNextDate");
                    var dock = Named<Control>(window, "BoardDock");
                    await WaitForLayout();
                    Rect firstDock = BoundsInWindow(dock);
                    Rect firstDateButton = BoundsInWindow(nextDate);
                    Rect initialViewport = BoundsInWindow(viewport);
                    string originalDate = model.BoardDateText;
                    string firstPage = status.Text ?? "";
                    string originalTitle = model.AllCards[0].Title;
                    string first = VisibleCard().SubjectId;
                    Require(Settled() && !model.BoardDistanceActive && next.IsEnabled && !previous.IsEnabled &&
                            viewport.ClipToBounds && viewport.GetVisualDescendants().Contains(plane) &&
                            !viewport.GetVisualDescendants().Contains(pager),
                        $"{size}: initial data is static in a clipped canvas with a separate pager", checks);

                    var feedOrder = model.AllCards.ToArray();
                    void CheckPublicationNumbers()
                    {
                        var visible = CardButtons(window).ToArray();
                        Require(visible.Length > 0 && visible.All(button =>
                        {
                            var item = (BoardCard)button.CommandParameter!;
                            string number = $"第 {Array.IndexOf(feedOrder, item) + 1} 条";
                            var labels = VisibleText(button).Select(Text).ToArray();
                            return labels.Any(text => text.Contains(number)) &&
                                (width != 840 || status.Text != firstPage || labels.Contains(item.Title)) &&
                                Avalonia.Automation.AutomationProperties.GetName(button)?.Contains(number) == true;
                        }), $"{size}: repeated course names have board-wide visual and accessible numbers on {status.Text}", checks);
                    }
                    CheckPublicationNumbers();
                    if (desktopCapture) await BeginCapture(window, size);
                    var forward = await Record("page-next", () => Tap(next));
                    Require(pageEmphasized && status.Foreground == normalInk && !markShown,
                        $"{size}: a page turn briefly emphasizes the new page number alone", checks);
                    Require(forward.Any(frame => frame.Animating && frame.X > .1) &&
                            forward.All(frame => frame.X >= -.1 && Math.Abs(frame.Y) < .1 && frame.PagerEnabled) &&
                            VisibleCard().SubjectId != first && model.BoardDateText == originalDate,
                        $"{size}: next page enters from the right and leaves pagination usable", checks);
                    CheckPublicationNumbers();
                    var backward = await Record("page-previous", () => Tap(previous));
                    Require(backward.Any(frame => frame.Animating && frame.X < -.1) &&
                            backward.All(frame => frame.X <= .1 && Math.Abs(frame.Y) < .1) && VisibleCard().SubjectId == first &&
                            !previous.IsEnabled && model.BoardDateText == originalDate,
                        $"{size}: previous page enters from the left and restores the first page", checks);

                    var originalLayout = board.CaptureLayoutReplay();
                    var originalButtons = CardButtons(window).ToArray();
                    int restored = board.RestoredPlans;
                    var toDistance = await Record("mode-distance", () => Tap(distance));
                    Require(model.BoardDistanceActive && VisibleCard().SubjectId == first && ModeEntrance(toDistance),
                        $"{size}: distance mode receives one entrance without horizontal drift", checks);
                    var toOnePage = await Record("mode-one-page", () => Tap(onePage));
                    Require(!model.BoardDistanceActive && VisibleCard().SubjectId == first && ModeEntrance(toOnePage),
                        $"{size}: one-page mode restores page one with the same neutral entrance", checks);

                    Require(!markShown && !mark.IsHitTestVisible,
                        $"{size}: automatic page anchors never flash a reading mark or intercept a tap", checks);
                    var returned = board.CaptureLayoutReplay();
                    Require(board.RestoredPlans == restored + 1 && returned.CurrentPage == originalLayout.CurrentPage &&
                            returned.Pages.SelectMany(p => p.Slots).SequenceEqual(originalLayout.Pages.SelectMany(p => p.Slots)) &&
                            !CardButtons(window).Intersect(originalButtons).Any(),
                        $"{size}: round trip reuses geometry but recreates live actions", checks);
                    CheckPublicationNumbers();

                    var reversed = await Record("quick-reversal", async () =>
                    {
                        next.Focus(NavigationMethod.Tab);
                        Mark("quick-reversal-next-trigger");
                        await TriggerBoardButton(next);
                        await WaitForForwardFrame("quick-reversal");
                        previous.Focus(NavigationMethod.Tab);
                        Mark("quick-reversal-prev-trigger");
                        await TriggerBoardButton(previous);
                        Require(Settled() && status.Text == firstPage && VisibleCard().SubjectId == first &&
                                !previous.IsEnabled && (CloakWindows || next.IsFocused),
                            $"{size}: rapid reversal immediately lands on page one and returns focus to the enabled arrow", checks);
                    });
                    Require(reversed.Any(ForwardInFlight) && reversed.Where(frame => frame.Page == firstPage).All(IsStatic),
                        $"{size}: no later callback replays the cancelled direction", checks);

                    await Task.Delay(250, stop.Token);
                    var repeated = await Record("quick-repeat", async () =>
                    {
                        Mark("quick-repeat-first-trigger");
                        await TriggerBoardButton(next);
                        string secondPage = status.Text ?? "";
                        await WaitForForwardFrame("quick-repeat");
                        Mark("quick-repeat-second-trigger");
                        await TriggerBoardButton(next);
                        string thirdPage = status.Text ?? "";
                        Require(Settled() && PageNumber() == 3,
                            $"{size}: a second same-direction tap commits page three with no animation", checks);
                        Mark("quick-repeat-third-trigger");
                        await TriggerBoardButton(next);
                        Require(Settled() && PageNumber() == 4 &&
                                VisibleCard().SubjectId != first && model.BoardDateText == originalDate,
                            $"{size}: a third tap within the burst commits page four without replaying motion", checks);
                        Require(secondPage != thirdPage && secondPage != status.Text,
                            $"{size}: the same-day pager exposes each committed page", checks);
                    });
                    Require(repeated.Any(ForwardInFlight) &&
                            repeated.Where(frame => frame.Page == status.Text).All(IsStatic),
                        $"{size}: the last page of the burst has no stale displacement", checks);
                    window.AnimationPreference = () => false;
                    for (int remaining = PageNumber() - 1; remaining > 0; remaining--)
                        await TriggerBoardButton(previous);
                    Require(status.Text == firstPage && VisibleCard().SubjectId == first,
                        $"{size}: the following tests start from the original page", checks);
                    window.AnimationPreference = () => true;

                    Rect pagerBounds = BoundsInWindow(pager);
                    CheckPagerLocation(width >= 1280);
                    Require(pagerBounds.Top >= initialViewport.Bottom - 1 &&
                            previous.Content is ClassroomIcon prevIcon && prevIcon.Data == ClassroomIcon.PreviousPage &&
                            next.Content is ClassroomIcon nextIcon && nextIcon.Data == ClassroomIcon.NextPage &&
                            nextDate.Content is ClassroomIcon dateIcon && dateIcon.Data == ClassroomIcon.Next &&
                            AutomationProperties.GetName(next) == "下一页作业" && AutomationProperties.GetName(previous) == "上一页作业" &&
                            next.Bounds.Width >= 44 && next.Bounds.Height >= 44 &&
                            previous.Bounds.Width >= 44 && previous.Bounds.Height >= 44 &&
                            status.Text == $"1 / {PageCount()}",
                        $"{size}: distinct page and date icons with full targets ({pagerBounds}, {firstDock}, {firstDateButton})", checks);
                    Require(BoundsInWindow(dock) == firstDock && BoundsInWindow(nextDate) == firstDateButton,
                        $"{size}: paging keeps the date dock and its buttons fixed", checks);
                    await Snapshot(window, output, $"{size}-homework-pager.png");

                    await Task.Delay(250, stop.Token);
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

                    window.AnimationPreference = () => false;
                    await Invoke(Named<Button>(window, "RecallDock"));
                    string selectedDate = model.BoardDateText;
                    for (int page = 2; page <= 4; page++)
                    {
                        await TriggerBoardButton(next);
                        Require(PageNumber() == page && model.BoardDateText == selectedDate,
                            $"{size}: left page button advances only homework to page {page}", checks);
                    }
                    CheckPagerLocation(width >= 1280);
                    Require(model.DockLeft &&
                        BoundsInWindow(previous).Right < BoundsInWindow(next).Left,
                        $"{size}: left pagination keeps page actions in reading order", checks);
                    await Snapshot(window, output, $"{size}-homework-pager-left.png");
                    await Invoke(Named<Button>(window, "BoardToday"));
                    await WaitForNotice(() => model.BoardDateText == originalDate && model.AllCards.Count == cardCount &&
                        model.AllCards[0].Title == originalTitle && !previous.IsEnabled);
                    await Invoke(Named<Button>(window, "RecallDock"));
                    if (width == 840)
                    {
                        double minimum = window.MinWidth;
                        await ResizeTestViewport(window, 1280, height, CloakWindows);
                        await WaitForLayout();
                        CheckPagerLocation(true);
                        Require(next.Focus(NavigationMethod.Tab), "The docked next action accepts focus", checks);
                        window.MinWidth = 420;
                        await ResizeTestViewport(window, 420, height, CloakWindows);
                        // Simulate the remaining width when the entry and draft actions are also present.
                        var slot = dock.GetVisualDescendants().OfType<Grid>().Single(c => c.Name == "PagerSlot");
                        slot.MaxWidth = 150;
                        await WaitForLayout();
                        var narrow = BoundsInWindow(pager);
                        Require(narrow.Top >= BoundsInWindow(viewport).Bottom - 1 && narrow.Bottom < BoundsInWindow(dock).Top &&
                                narrow.Left >= 0 && narrow.Right <= window.ClientSize.Width && next.IsFocused &&
                                next.Bounds.Width >= 44 && next.Bounds.Height >= 44,
                            $"Narrow pager separates without clipping or losing focus ({narrow}, {BoundsInWindow(dock)}, {next.IsFocused})", checks);
                        await Snapshot(window, output, "420-homework-pager.png");
                        await TriggerBoardButton(next);
                        Require(PageNumber() == 2 && model.BoardDateText == originalDate,
                            "The second row still turns only the assignment page", checks);
                        await TriggerBoardButton(previous);
                        slot.ClearValue(Control.MaxWidthProperty);
                        window.MinWidth = minimum;
                        await ResizeTestViewport(window, 1280, height, CloakWindows);
                        await WaitForLayout();
                        Require(BoundsInWindow(dock).Contains(BoundsInWindow(pager).Center) && PageNumber() == 1,
                            "The same pager returns to the dock when space is available", checks);
                        await ResizeTestViewport(window, width, height, CloakWindows);
                        await WaitForLayout();
                        CheckPagerLocation(false);
                    }
                    window.AnimationPreference = () => true;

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
                    int afterRefresh = board.RestoredPlans;
                    string? reducedAnchor = null;
                    pageEmphasized = false;
                    var reduced = await Record("reduced-motion", async () =>
                    {
                        await TriggerBoardButton(next);
                        await WaitForFrame(() => previous.IsEnabled);
                        Require(Settled() && VisibleCard().SubjectId != model.AllCards[0].SubjectId,
                            $"{size}: reduced motion still turns the homework page", checks);
                        reducedAnchor = VisibleCard().SubjectId;
                        await TriggerBoardButton(distance);
                        await WaitForFrame(() => model.BoardDistanceActive && ContainsReducedAnchor());
                    });
                    Require(board.RestoredPlans == afterRefresh &&
                            board.CaptureLayoutReplay().Pages.SelectMany(p => p.Slots).All(s => s.Subject != first),
                        $"{size}: the previous distance plan is discarded after a feed change and resize", checks);
                    Require(!pageEmphasized && mark.Opacity == 0 && reduced.All(IsStatic) && model.BoardDistanceActive && ContainsReducedAnchor(),
                        $"{size}: reduced motion switches layouts directly and preserves the reading card", checks);

                    await TriggerBoardButton(onePage);
                    await WaitForLayout();
                    Require(!model.BoardDistanceActive && ContainsReducedAnchor(),
                        $"{size}: switching back under reduced motion preserves the same reading card", checks);
                    while (previous.IsEnabled) await TriggerBoardButton(previous);
                    await WaitForLayout();
                    Require(!model.BoardDistanceActive && !previous.IsEnabled && PageNumber() == 1 && next.IsEnabled,
                        $"{size}: returning to one-page mode arranges the pagination before measuring it", checks);
                    bool ContainsReducedAnchor() => CardButtons(window).Any(button =>
                        button.CommandParameter is BoardCard card && card.SubjectId == reducedAnchor);
                    int lastPage = PageCount();
                    for (int page = 1; page < lastPage - 1; page++)
                        await TriggerBoardButton(next);
                    next.Focus(NavigationMethod.Tab);
                    await TriggerBoardButton(next);
                    Require(PageNumber() == lastPage && !next.IsEnabled && previous.IsEnabled &&
                            (CloakWindows || previous.IsFocused) && Settled(),
                        $"{size}: the last page disables its forward button and moves focus back", checks);
                    await Snapshot(window, output, $"{size}-homework-last-page.png");

                    if (width == 840)
                    {
                        for (int remaining = PageNumber() - 1; remaining > 0; remaining--)
                            await TriggerBoardButton(previous);
                        await WaitForLayout();
                    }
                    var focusedArrow = width == 840 ? next : previous;
                    Require(focusedArrow.Focus(NavigationMethod.Tab) && focusedArrow.IsFocused,
                        $"{size}: a paging button holds keyboard focus before the school feed shrinks", checks);
                    double multiPageHeight = BoundsInWindow(viewport).Height;
                    double pageBarHeight = BoundsInWindow(dock).Contains(BoundsInWindow(pager).Center) ? 0 : 56;
                    feed.Remove(model.AllCards.Skip(1).Select(card => card.SubjectId).ToArray());
                    await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                    model.RefreshNoticesCommand.Execute(null);
                    await WaitForNotice(() => model.AllCards.Count == 1 && !pager.IsVisible);
                    await WaitForLayout();
                    Require(Math.Abs(BoundsInWindow(viewport).Height - multiPageHeight - pageBarHeight) <= 1 && Settled(),
                        $"{size}: a single page gives the entire pagination row back to the board", checks);
                    Require(CardButtons(window).Single().IsFocused,
                        $"{size}: the disappearing pager transfers keyboard focus to the surviving homework card", checks);
                    await Snapshot(window, output, $"{size}-homework-single-page.png");

                    if (desktopCapture)
                    {
                        File.WriteAllText(Path.Combine(output, $"capture-done-{size}.ok"), "");
                        await WaitForNotice(() => File.Exists(Path.Combine(output, $"capture-ended-{size}.ok")), timeoutSeconds: 12);
                    }
                    window.Close();
                    current = null;

                    void CheckPagerLocation(bool inDock)
                    {
                        Rect pages = BoundsInWindow(pager), dates = BoundsInWindow(nextDate), bar = BoundsInWindow(dock);
                        Require(pages.Left >= 0 && pages.Right <= window.ClientSize.Width &&
                            pages.Top >= BoundsInWindow(viewport).Bottom - 1 &&
                            CardButtons(window).All(b => BoundsInWindow(b).Bottom <= pages.Top + 1) &&
                            (inDock ? bar.Contains(pages.Center) && (model.DockLeft ? pages.Left > dates.Right : pages.Right < dates.Left)
                                    : pages.Bottom <= bar.Top),
                            $"{size}: pager clears the last assignment in {(inDock ? "dock" : "board")} layout ({pages}, {bar}, {dates})", checks);
                    }
                    BoardCard VisibleCard() => (BoardCard)CardButtons(window).First().CommandParameter!;
                    bool CardsContainNewFirst() => CardButtons(window).FirstOrDefault()?.CommandParameter is BoardCard card && card.SubjectId != first;
                    double X() => plane.RenderTransform?.Value.M31 ?? 0;
                    double Y() => plane.RenderTransform?.Value.M32 ?? 0;
                    Rect BoundsInWindow(Control control) =>
                        new(control.TranslatePoint(default, window) ?? throw new InvalidOperationException("Control has no window coordinates."),
                            control.Bounds.Size);
                    int PageNumber() => PageValue(1);
                    int PageCount() => PageValue(2);
                    int PageValue(int group)
                    {
                        var match = System.Text.RegularExpressions.Regex.Match(status.Text ?? "", @"([0-9]+)\s*/\s*([0-9]+)");
                        return int.Parse(match.Groups[group].Value, System.Globalization.CultureInfo.InvariantCulture);
                    }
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

        static bool ForwardInFlight(BoardMotionFrame frame) => frame.Animating && frame.X > .1;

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
