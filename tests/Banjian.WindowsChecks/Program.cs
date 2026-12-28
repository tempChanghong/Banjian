using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows() && args is [var designOutput, "--preview-04"])
            return CheckDesignBoard(designOutput);
        if (OperatingSystem.IsWindows() && args is [var reviewOutput, "--review-round2"])
            return CaptureReviewBaseline(reviewOutput, verify: true);
        if (OperatingSystem.IsWindows() && args is [var baselineOutput, "--review-baseline"])
            return CaptureReviewBaseline(baselineOutput);
        if (OperatingSystem.IsWindows() && args is [var boardLayoutOutput, "--board-layout-round1"])
            return CheckBoardLayoutRoundOne(boardLayoutOutput);
        if (OperatingSystem.IsWindows() && args is [var replayOutput, "--leaf-flow"])
            return RunLeafReplay(replayOutput);
        if (OperatingSystem.IsWindows() && args is [var modeOutput, "--leaf-modes"])
            return RunLeafReplay(modeOutput, compareModes: true);
        if (OperatingSystem.IsWindows() && args is [var studyEditOutput, "--study-edit-window"])
            return CheckStudyEditWindow(studyEditOutput);
        if (OperatingSystem.IsWindows() && args is [var studyReadingOutput, "--study-companion-reading"])
            return CheckStudyCompanionReading(studyReadingOutput);
        if (OperatingSystem.IsWindows() && args is [var displaySettingsOutput, "--display-settings"])
            return CheckDisplaySettings(displaySettingsOutput);
        if (OperatingSystem.IsWindows() && args is [var crowdedReadingOutput, "--crowded-reading"])
            return CheckCrowdedReading(crowdedReadingOutput);
        if (OperatingSystem.IsWindows() && args is [var nativeDisplayOutput, var nativeDisplayPhase] &&
            nativeDisplayPhase is "--native-display-write" or "--native-display-restart")
            return CheckNativeDisplay(nativeDisplayOutput, restart: nativeDisplayPhase == "--native-display-restart");
        if (OperatingSystem.IsWindows() && args is [var boardOutput4, "--review-round4"])
            return ReviewLeafBoard(boardOutput4);
        if (OperatingSystem.IsWindows() && args is [var boardOutput3, "--review-round3" or "--review-round3-touch"])
            return ReviewSchoolBoard(boardOutput3, touch: args[1] == "--review-round3-touch");
        if (OperatingSystem.IsWindows() && args is [var readingOutput, "--board-reading-ux"])
            return RunBoardReadingUx(readingOutput);
        if (OperatingSystem.IsWindows() && args is [var anchorOutput, "--board-reading-anchor"])
            return RunBoardReadingAnchor(anchorOutput);
        if (OperatingSystem.IsWindows() && args is [var overlayOutput, "--overlay-focus"])
            return CheckOverlayFocus(overlayOutput);
        if (OperatingSystem.IsWindows() && args is [var readingMotionOutput, "--reading-motion"])
            return CheckReadingOverlayMotion(readingMotionOutput);
        if (OperatingSystem.IsWindows() && args is [var boardMotionOutput, "--board-motion"])
            return CheckBoardMotion(boardMotionOutput);
        if (OperatingSystem.IsWindows() && args is [var pressMotionOutput, "--press-motion"])
            return CheckPressMotion(pressMotionOutput);
        if (OperatingSystem.IsWindows() && args is [var dockMotionOutput, "--dock-motion"])
            return CheckDockFlyoutMotion(dockMotionOutput);
        if (OperatingSystem.IsWindows() && args is [var motionOutput, "--entry-motion"])
            return CheckQuickEntryMotion(motionOutput);
        if (OperatingSystem.IsWindows() && args is [var revealMotionOutput, "--entry-reveal-motion"])
            return CheckEntryRevealMotion(revealMotionOutput);
        if (OperatingSystem.IsWindows() && args is [var keyboardGeometryOutput, "--entry-keyboard-geometry"])
            return CheckEntryKeyboardGeometry(keyboardGeometryOutput);
        if (OperatingSystem.IsWindows() && args is [var touchKeyboardOutput, "--touch-keyboard-trigger"])
            return CheckTouchKeyboardTrigger(touchKeyboardOutput);
        if (OperatingSystem.IsWindows() && args is [var scrollPerfOutput, "--entry-scroll-perf"])
            return CheckEntryScrollPerf(scrollPerfOutput);
        if (OperatingSystem.IsWindows() && args is [var noticeReadingOutput, "--notice-reading-interaction"])
            return CheckNoticeReadingInteraction(noticeReadingOutput);
        if (OperatingSystem.IsWindows() && args is [var disconnectOutput, "--notice-disconnect"])
            return CheckNoticeDisconnect(disconnectOutput);
        if (OperatingSystem.IsWindows() && args is [var startupLoginOutput, "--startup-login"])
            return CheckStartupLogin(startupLoginOutput);
        if (OperatingSystem.IsWindows() && args is [var startupPresetOutput, "--startup-preset"])
            return CheckStartupPreset(startupPresetOutput);
        if (OperatingSystem.IsWindows() && args is [var startupRecoveryOutput, "--startup-disconnect-and-recovery"])
            return CheckStartupDisconnectAndRecovery(startupRecoveryOutput);
        if (OperatingSystem.IsWindows() && args is [var noticeOutput, "--notices", var fixture])
            return CheckSchoolNotices(noticeOutput, fixture);
        if (OperatingSystem.IsWindows() && args is [var historyOutput, "--homework-history", var historyFixture])
            return CheckSchoolHomeworkHistory(historyOutput, historyFixture);
        if (OperatingSystem.IsWindows() && args is [var editOutput, "--homework-edit-process", var editFixture, var editPhase] && editPhase is ("seed" or "recover" or "rollback"))
            return CheckSchoolHomeworkEditProcess(editOutput, editFixture, editPhase);
        if (OperatingSystem.IsWindows() && args is [var destinationOutput, "--entry-destination-refresh"])
            return CheckEntryDestinationRefresh(destinationOutput);
        if (OperatingSystem.IsWindows() && args is [var processOutput, "--receipt-process", var processFixture, var phase] && phase is ("seed" or "recover"))
            return CheckReceiptProcess(processOutput, processFixture, phase == "seed");
        if (OperatingSystem.IsWindows() && args is [var receiptOutput, "--entry-receipt-scope"])
            return CheckEntryReceiptScope(receiptOutput);
        if (OperatingSystem.IsWindows() && args is [var deadlineOutput, "--entry-deadlines"])
            return CheckEntryDeadlines(deadlineOutput);
        if (OperatingSystem.IsWindows() && args is [var previewOutput, "--entry-preview"])
            return CheckEntryPreview(previewOutput, preview: true);
        if (OperatingSystem.IsWindows() && args is [var localOutput, "--entry-local"])
            return CheckEntryPreview(localOutput, preview: false);
        if (OperatingSystem.IsWindows() && args is [var transitionOutput, "--entry-transition", var transitionFixture])
            return CheckLiveEntry(transitionOutput, transitionFixture, transitionOnly: true);
        if (OperatingSystem.IsWindows() && args is [var entryOutput, "--entry", var entryFixture])
            return CheckLiveEntry(entryOutput, entryFixture);
        if (!OperatingSystem.IsWindows() || args.Length is < 1 or > 2 ||
            (args.Length == 2 && args[1] is not ("spread" or "ledger")))
        {
            Console.Error.WriteLine("Usage on an interactive Windows desktop: Banjian.WindowsChecks <evidence-directory> [spread|ledger|--board-layout-round1|--leaf-flow|--leaf-modes|--display-settings|--study-companion-reading|--study-edit-window|--crowded-reading|--entry-preview|--entry-local|--entry-destination-refresh|--entry-receipt-scope|--entry-deadlines|--receipt-process <fixture> <seed|recover>|--entry-motion|--entry-reveal-motion|--entry-keyboard-geometry|--touch-keyboard-trigger|--entry-scroll-perf|--reading-motion|--board-motion|--press-motion|--dock-motion|--overlay-focus|--review-round3|--review-round3-touch|--review-round4|--board-reading-ux|--board-reading-anchor|--notice-reading-interaction|--notice-disconnect|--startup-login|--startup-preset|--startup-disconnect-and-recovery]");
            return 2;
        }
        string output = Path.GetFullPath(args[0]);
        var presentation = args.Length == 2 && args[1] == "ledger" ? BoardPresentation.Ledger : BoardPresentation.Spread;
        Task<(MainWindow Window, BoardViewModel Model)> Show(string profile, int width, int height) =>
            Open(profile, width, height, presentation);
        // Creating a new profile per run ensures the test never opens user data.
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        var windowSizes = new List<object>();
        string? error = null;
        MainWindow? window = null;

        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().With(Banjian.Views.BoardTypography.FontOptions).SetupWithoutStarting();

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var first = await Show(profile, 1500, 900);
                window = first.Window;
                Require(window.TryGetPlatformHandle() is { Handle: var handle } && handle != 0,
                    "Live Win32 main window", checks);
                Require(first.Model.BoardColumns == 3 && first.Model.AllCards.Count == 6, "Six subjects including the featured assignment", checks);
                Require(AllCardsFit(window), "All six subjects fit in the wide first viewport", checks);
                if (presentation == BoardPresentation.Spread)
                {
                    var dockNotices = Named<Button>(window, "DockNotices");
                    var dockEntry = Named<Button>(window, "OpenEntry");
                    var dockScreen = Named<Button>(window, "DockDisplay");
                    Require(new[] { dockNotices, dockEntry, dockScreen }.All(b => b.Bounds.Height >= 44 &&
                        b.TranslatePoint(new Point(0, 0), window) is { } p && p.Y >= CanvasBounds(window).Bottom),
                        "The centered bottom dock keeps three working actions below the plane at touch size", checks);
                    await Invoke(dockNotices);
                    Require(first.Model.NoticeCenterOpen, "Dock notice action opens the actual notice workspace", checks);
                    await Invoke(Named<Button>(window, "CloseNotices"));
                    await CheckConceptControls(window, first.Model, checks);
                }
                windowSizes.Add(WindowSize(window));
                await Snapshot(window, output, "01-board-wide.png");

                var feature = CardButtons(window).Single(button => ((BoardCard)button.CommandParameter!).IsFeatured);
                if (presentation == BoardPresentation.Spread)
                {
                    Require(ReferenceEquals(feature.Command, first.Model.OpenCardCommand),
                        "The full featured assignment opens the editor from the board", checks);
                    await Invoke(feature);
                    Require(first.Model.IsEditingBoardCard && first.Model.ShowLiveComposer &&
                        Named<TextBox>(window, "LiveAssignmentEditor").Text?.Contains("参数", StringComparison.Ordinal) == true,
                        "Open the full assignment for editing in the same window", checks);
                    await Invoke(Named<Button>(window, "LiveCloseEditor"));
                    Require(!first.Model.EntryOpen && !first.Model.IsEditingBoardCard, "Close the editor back to the board", checks);
                }
                else
                {
                    await Invoke(feature);
                    Require(first.Model.HasDetail && first.Model.Detail!.Body.Contains("参数"), "Open original long assignment in the same window", checks);
                    await Invoke(window.GetVisualDescendants().OfType<Button>().First(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, first.Model.CloseDetailCommand)));
                    Require(!first.Model.HasDetail, "Close detail back to the board", checks);
                }

                await ToggleFullScreen(window, first.Model, presentation);
                Require(window.WindowState == WindowState.FullScreen, "Board enters full screen from its own heading", checks);
                await ToggleFullScreen(window, first.Model, presentation);
                Require(window.WindowState == WindowState.Normal, "Board returns to the original window from full screen", checks);

                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(first.Model.ShowLiveComposer && Named<ContentControl>(window, "BoardSurface").IsEffectivelyVisible &&
                    Named<Border>(window, "LiveEntrySurface").Bounds.Width < window.ClientSize.Width,
                    "Wide quick entry opens the shared composer over the same board", checks);
                var editor = Named<LiveHomeworkComposer>(window, "LiveComposer").FindControl<TextBox>("LiveAssignmentEditor")!;
                Require(!editor.IsFocused && !editor.IsEffectivelyVisible &&
                        BoundsIn(Named<Border>(window, "LiveEntrySurface"), window).Top >= window.ClientSize.Height * .45,
                    "An unselected subject opens a low picker without the editor or input focus", checks);
                const string mathDraft = "完成圆锥曲线第 5 题。";
                const string physicsDraft = "第 41 页电容器第 4 题，提交到走班 A 组。";
                await Invoke(SubjectButton(window, "数学"));
                editor.Text = mathDraft;
                await Invoke(SubjectButton(window, "物理"));
                Require(first.Model.HasMultipleLiveTargets && !first.Model.CanEditLiveDraft,
                    "Physics requires an explicit local course group", checks);
                await Invoke(Target(window, first.Model.LiveTargets.Single(row => row.Scope.Contains("A", StringComparison.Ordinal)).Scope));
                editor.Text = physicsDraft;
                await WaitForLayout();
                Require(first.Model.EditorText == physicsDraft && !Named<Button>(window, "LivePublish").IsEffectivelyEnabled,
                    "An unbound screen keeps the selected group draft local", checks);
                await Snapshot(window, output, "02-entry-wide.png");

                first.Model.Resize(window.ClientSize.Width, window.ClientSize.Height, true, 220);
                await WaitForLayout();
                Require(Named<ContentControl>(window, "BoardSurface").IsEffectivelyVisible &&
                    first.Model.LiveComposerMargin.Bottom == 220 && editor.Text == physicsDraft,
                    "Keyboard-inset simulation raises the shared composer without clearing text", checks);
                await Snapshot(window, output, "03-keyboard-inset.png");
                first.Model.Resize(window.ClientSize.Width, window.ClientSize.Height, false, 0);

                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                if (!CloakWindows)
                    Require(Named<Button>(window, "OpenEntry").IsFocused,
                        "Closing the in-window composer restores focus to the recording entry", checks);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(editor.Text == physicsDraft && first.Model.CanEditLiveDraft,
                    "Closing and reopening the same board restores the selected draft", checks);
                window.Close();
                window = null;

                var second = await Show(profile, 1280, 720);
                window = second.Window;
                Require(AllCardsFit(window), "All six subjects fit at the 1080p/150% equivalent of 1280×720 DIP", checks);
                Require(CardButtons(window).All(card =>
                {
                    var assignment = (BoardCard)card.CommandParameter!;
                    var content = card.GetVisualDescendants().OfType<TextBlock>().ToArray();
                    return (IsCompleteText(content, assignment.Body) ||
                        assignment.Body.Split("\n\n").All(paragraph => IsCompleteText(content, paragraph))) &&
                        (assignment.Title.Length == 0 || IsCompleteText(content, assignment.Title));
                }), "Every sample title and assignment body is shown in full at 1280×720 DIP", checks);
                windowSizes.Add(WindowSize(window));
                await Snapshot(window, output, "04-board-narrow.png");
                window.Width = 1160;
                await WaitForLayout();
                Require(second.Model.BoardColumns == 2 && CardButtons(window).Count() == 6,
                    "At 1160 DIP the reflow retains every subject", checks);
                await Snapshot(window, output, "04b-board-1160.png");
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                Require(second.Model.ShowLiveComposer && Named<ContentControl>(window, "BoardSurface").IsEffectivelyVisible &&
                    Named<TextBox>(window, "LiveAssignmentEditor").Text == mathDraft,
                    "Restart recovers the math draft in the narrow board overlay", checks);
                await Invoke(SubjectButton(window, "物理"));
                await Invoke(Target(window, second.Model.LiveTargets.Single(row => row.Scope.Contains("A", StringComparison.Ordinal)).Scope));
                Require(Named<TextBox>(window, "LiveAssignmentEditor").Text == physicsDraft,
                    "Restart recovers the original course-group draft separately", checks);
                await Snapshot(window, output, "05-entry-narrow.png");
                await Invoke(Named<Button>(window, "LiveCloseEditor"));

                await Invoke(Named<Button>(window, "WindowMaximize"));
                Require(window.WindowState == WindowState.Maximized, "Window button maximizes the existing window", checks);
                await Invoke(Named<Button>(window, "WindowMaximize"));
                Require(window.WindowState == WindowState.Normal, "Window button restores the existing window", checks);
                await Invoke(Named<Button>(window, "WindowMinimize"));
                Require(window.WindowState == WindowState.Minimized, "Window button minimizes the existing window", checks);
                window.WindowState = WindowState.Normal;
                await WaitForLayout();
                await Invoke(Named<Button>(window, "WindowClose"));
                Require(!window.IsVisible, "Window close exits the same window", checks);
                window = null;

                string stressProfile = Path.Combine(profile, "long-assignment");
                string longBody = string.Join('\n', Enumerable.Range(1, 28).Select(number => $"第 {number} 行 · 展开详情后阅读。")) + "\n长作业末行";
                var stress = await Open(stressProfile, 1280, 720, presentation,
                    trialCards: TrialBoard.Cards.Select(card => card.IsFeatured ? card with { Body = longBody } : card).ToArray());
                window = stress.Window;
                Require(AllCardsFit(window), "An extra-long assignment keeps all six subjects on the board", checks);
                var longFeature = CardButtons(window).Single(button => ((BoardCard)button.CommandParameter!).IsFeatured);
                var read = ReaderFor(window, longFeature);
                if (presentation == BoardPresentation.Spread)
                {
                    Require(longFeature.Command == stress.Model.OpenCardCommand && read.Command == stress.Model.OpenDetailCommand &&
                        read.Bounds.Width >= 44 && read.Bounds.Height >= 44,
                        "Editable excerpts have separate edit and full-text targets", checks);
                    await Invoke(longFeature);
                    Require(stress.Model.IsEditingBoardCard && !stress.Model.HasDetail && stress.Model.EditorText == longBody,
                        "Tapping an excerpt edits the complete original, including its last line", checks);
                    await Invoke(Named<Button>(window, "LiveCloseEditor"));
                    await WaitForNotice(() => !window.IsQuickEntryAnimating);
                    read = ReaderFor(window, CardButtons(window).Single(button => ((BoardCard)button.CommandParameter!).IsFeatured));
                }
                else Require(longFeature.Command == stress.Model.OpenDetailCommand, "Ledger remains a reader", checks);
                await Invoke(read);
                Require(stress.Model.Detail?.Body.EndsWith("长作业末行", StringComparison.Ordinal) == true &&
                    window.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.Text?.EndsWith("长作业末行", StringComparison.Ordinal) == true),
                    "Opening the long assignment shows its complete original content", checks);
                await Snapshot(window, output, "09-long-detail.png");
                window.Close();
                window = null;

                if (presentation == BoardPresentation.Spread)
                {
                    await CaptureConceptView(profile, output, checks);
                    await CheckExtremes(profile, output, checks);
                }
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                string status = error is null ? "PASSED" : "FAILED";
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status, checks, error, os = Environment.OSVersion.VersionString, windowSizes, presentation = presentation.ToString(),
                    source = "Avalonia render of the live Win32 window; keyboard occlusion simulated"
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;
    }

    private static async Task<(MainWindow Window, BoardViewModel Model)> Open(string profile, int width, int height,
        BoardPresentation presentation, SchoolNoticeClient? notices = null, IReadOnlyList<BoardCard>? trialCards = null,
        bool? startReplay = null, bool? layoutModes = null, TimeProvider? schoolClock = null)
    {
        var model = new BoardViewModel(profile, notices, trialCards, schoolClock ?? TimeProvider.System);
        if (layoutModes is bool onePage) model.SetLayoutModeReplay(onePage);
        var window = new MainWindow(presentation) { DataContext = model, Width = width, Height = height };
        nint handle = CloakWindows ? CloakBeforeShow(window) : 0;
        window.Show();
        if (startReplay is bool leaf)
            window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single().StartLayoutReplay(leaf);
        await WaitForLayout();
        if (handle != 0)
            await FitCloakedClientArea(window, handle, new Size(width, height));
        return (window, model);
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.FindControl<T>(name) ?? window.GetVisualDescendants().OfType<T>().SingleOrDefault(control =>
            control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == name) ??
        throw new InvalidOperationException($"Missing UI element: {name}");

    private static IEnumerable<Button> CardButtons(Window window) => window.GetVisualDescendants().OfType<Button>()
        .Where(button => button.IsEffectivelyVisible && button.CommandParameter is BoardCard &&
            !button.Classes.Contains("homework-card-action"));

    private static Button ReaderFor(Window window, Button body) =>
        window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.IsEffectivelyVisible &&
            AutomationProperties.GetAutomationId(button) == "HomeworkReadAction" &&
            Equals(button.CommandParameter, body.CommandParameter)) ?? body;

    private static bool AllCardsFit(Window window)
    {
        var cards = CardButtons(window).ToArray();
        return cards.Length == 6 && cards.Select(card => ((BoardCard)card.CommandParameter!).SubjectId).Distinct().Count() == 6 &&
            cards.All(card => card.TranslatePoint(new Point(0, card.Bounds.Height), window) is { } bottom && bottom.Y <= window.ClientSize.Height);
    }

    private static bool IsCompleteText(IEnumerable<TextBlock> labels, string expected) =>
        labels.Any(label => label.IsEffectivelyVisible && label.Text == expected &&
            !label.TextLayout.TextLines.Any(line => line.HasCollapsed) &&
            label.TextLayout.TextLines.Sum(line => line.Length) >= expected.Length);

    private static async Task Invoke(Button button)
    {
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) throw new InvalidOperationException($"Unavailable UI element: {button.Name}");
        var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClick(object? _, RoutedEventArgs args) => clicked.TrySetResult();
        button.Click += OnClick;
        try
        {
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            await clicked.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally { button.Click -= OnClick; }
        await WaitForLayout();
    }

    private static async Task WaitForLayout()
    {
        await Task.Delay(110);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static object WindowSize(Window window) =>
        new { window.ClientSize.Width, window.ClientSize.Height, scale = window.RenderScaling };

    private static async Task Snapshot(Window window, string output, string name)
    {
        await WaitForLayout();
        double scale = window.RenderScaling;
        var pixels = new PixelSize((int)Math.Ceiling(window.ClientSize.Width * scale), (int)Math.Ceiling(window.ClientSize.Height * scale));
        using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(output, name), new PngBitmapEncoderOptions());
    }

    private static void Require(bool condition, string description, List<string> checks)
    {
        if (!condition) throw new InvalidOperationException(description);
        checks.Add(description);
        Console.WriteLine("PASS " + description);
    }
}
