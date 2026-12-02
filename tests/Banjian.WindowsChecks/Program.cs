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
        if (OperatingSystem.IsWindows() && args is [var replayOutput, "--leaf-flow"])
            return RunLeafReplay(replayOutput);
        if (OperatingSystem.IsWindows() && args is [var modeOutput, "--leaf-modes"])
            return RunLeafReplay(modeOutput, compareModes: true);
        if (OperatingSystem.IsWindows() && args is [var readingOutput, "--board-reading-ux"])
            return RunBoardReadingUx(readingOutput);
        if (OperatingSystem.IsWindows() && args is [var anchorOutput, "--board-reading-anchor"])
            return RunBoardReadingAnchor(anchorOutput);
        if (OperatingSystem.IsWindows() && args is [var overlayOutput, "--overlay-focus"])
            return CheckOverlayFocus(overlayOutput);
        if (OperatingSystem.IsWindows() && args is [var noticeOutput, "--notices", var fixture])
            return CheckSchoolNotices(noticeOutput, fixture);
        if (OperatingSystem.IsWindows() && args is [var previewOutput, "--entry-preview"])
            return CheckEntryPreview(previewOutput);
        if (OperatingSystem.IsWindows() && args is [var entryOutput, "--entry", var entryFixture])
            return CheckLiveEntry(entryOutput, entryFixture);
        if (!OperatingSystem.IsWindows() || args.Length is < 1 or > 2 ||
            (args.Length == 2 && args[1] is not ("spread" or "ledger")))
        {
            Console.Error.WriteLine("Usage on an interactive Windows desktop: Banjian.WindowsChecks <evidence-directory> [spread|ledger|--leaf-flow|--leaf-modes|--entry-preview|--overlay-focus|--board-reading-ux|--board-reading-anchor]");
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

        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();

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
                await Invoke(feature);
                Require(first.Model.HasDetail && first.Model.Detail!.Body.Contains("参数"), "Open original long assignment in the same window", checks);
                await Invoke(window.GetVisualDescendants().OfType<Button>().First(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, first.Model.CloseDetailCommand)));
                Require(!first.Model.HasDetail, "Close detail back to the board", checks);

                await ToggleFullScreen(window, first.Model, presentation);
                Require(window.WindowState == WindowState.FullScreen, "Board enters full screen from its own heading", checks);
                await ToggleFullScreen(window, first.Model, presentation);
                Require(window.WindowState == WindowState.Normal, "Board returns to the original window from full screen", checks);

                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(first.Model.Editing && Named<ContentControl>(window, "BoardSurface").IsEffectivelyVisible &&
                    Named<Border>(window, "EntrySurface").Bounds.Width < window.ClientSize.Width,
                    "Wide quick entry overlays the same board without reflowing it", checks);
                var editor = Named<TextBox>(window, "AssignmentEditor");
                Require(editor.IsFocused, "Opening entry focuses the main editor", checks);
                string[] inputs = ["背诵《登高》，并补全赏析。", "完成圆锥曲线第 5 题。", "默写 Unit 5 词汇。", "第 41 页电容器第 4 题，提交到走班 A 组。"];

                for (int i = 0; i < inputs.Length; i++)
                {
                    var row = first.Model.EntryRows[i];
                    var tab = window.GetVisualDescendants().OfType<Button>().Single(button =>
                        ReferenceEquals(button.Command, first.Model.SelectSubjectCommand) && ReferenceEquals(button.CommandParameter, row));
                    if (i > 0) await Invoke(tab);
                    editor.SetCurrentValue(TextBox.TextProperty, inputs[i]);
                    await WaitForLayout();
                }
                Require(first.Model.EntryRows.Select(row => row.Body).SequenceEqual(inputs) &&
                    first.Model.TargetLabel == "走班 · 物理 A 组", "Four actual editor entries preserve their text and course-group target", checks);
                await Snapshot(window, output, "02-entry-wide.png");

                first.Model.Resize(window.ClientSize.Width, window.ClientSize.Height, true, 220);
                await WaitForLayout();
                var entry = Named<Border>(window, "EntrySurface");
                Require(Named<ContentControl>(window, "BoardSurface").IsEffectivelyVisible && entry.Padding.Bottom == 220 && editor.Text == inputs[3],
                    "Keyboard-inset simulation raises the live overlay without clearing text", checks);
                await Snapshot(window, output, "03-keyboard-inset.png");
                first.Model.Resize(window.ClientSize.Width, window.ClientSize.Height, false, 0);

                await Invoke(Named<Button>(window, "CloseEntry"));
                Require(Named<Button>(window, "OpenEntry").IsFocused, "Closing the in-window overlay returns focus to the recording entry", checks);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(editor.Text == inputs[3] && first.Model.EntryRows.Select(row => row.Body).SequenceEqual(inputs),
                    "Closing and reopening editing on the same board retains drafts", checks);
                await Invoke(Named<Button>(window, "ReviewEntry"));
                Require(first.Model.Reviewing, "Normal review command opens an in-window review", checks);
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
                Require(second.Model.Editing && Named<ContentControl>(window, "BoardSurface").IsEffectivelyVisible &&
                    second.Model.EntryRows.Select(row => row.Body).SequenceEqual(inputs), "Restart recovers four drafts in the narrow board overlay", checks);
                await Snapshot(window, output, "05-entry-narrow.png");
                await Invoke(Named<Button>(window, "ReviewEntry"));
                await Snapshot(window, output, "06-review-narrow.png");
                await Invoke(Named<Button>(window, "SubmitEntry"));
                Require(second.Model.ShowingResults && second.Model.SubmittedCount == 3 && second.Model.HasPendingRows,
                    "Normal submit shows three saved subjects and one uncertain result", checks);
                Guid original = second.Model.EntryRows.Single(row => row.HasPending).Receipt!.RequestId;
                string ledger = Path.Combine(profile, "trial-receipts.json");
                byte[] committed = File.ReadAllBytes(ledger);
                await Snapshot(window, output, "07-pending-narrow.png");
                window.Close();
                window = null;

                var third = await Show(profile, 1160, 720);
                window = third.Window;
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(third.Model.ShowingResults && third.Model.EntryRows.Single(row => row.HasPending).Receipt!.RequestId == original,
                    "Pending watermark reopens with the exact original request", checks);
                var verify = window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Name == "VerifyReceipt");
                await Invoke(verify);
                Require(!third.Model.HasPendingRows && third.Model.SubmittedCount == 4 &&
                        File.ReadAllBytes(ledger).SequenceEqual(committed), "Read-only UI lookup confirms four without rewriting the ledger", checks);
                await Snapshot(window, output, "08-verified-narrow.png");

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
                var workspace = new HomeworkWorkspace(stressProfile, TrialBoard.Scope, TrialBoard.Subjects, new TrialTransport(stressProfile));
                workspace.StageText("math", string.Join('\n', Enumerable.Range(1, 28).Select(number => $"第 {number} 行 · 展开详情后阅读。")) + "\n长作业末行");
                workspace.Submit();
                var stress = await Show(stressProfile, 1280, 720);
                window = stress.Window;
                Require(AllCardsFit(window), "An extra-long assignment keeps all six subjects on the board", checks);
                await Invoke(CardButtons(window).Single(button => ((BoardCard)button.CommandParameter!).IsFeatured));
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
        bool? startReplay = null, bool? layoutModes = null)
    {
        var model = new BoardViewModel(profile, notices, trialCards);
        if (layoutModes is bool onePage) model.SetLayoutModeReplay(onePage);
        var window = new MainWindow(presentation) { DataContext = model, Width = width, Height = height };
        window.Show();
        if (startReplay is bool leaf)
            window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single().StartLayoutReplay(leaf);
        await WaitForLayout();
        return (window, model);
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.FindControl<T>(name) ?? window.GetVisualDescendants().OfType<T>().SingleOrDefault(control =>
            control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == name) ??
        throw new InvalidOperationException($"Missing UI element: {name}");

    private static IEnumerable<Button> CardButtons(Window window) => window.GetVisualDescendants().OfType<Button>()
        .Where(button => button.IsEffectivelyVisible && button.CommandParameter is BoardCard);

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
