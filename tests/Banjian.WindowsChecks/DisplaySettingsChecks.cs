using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckDisplaySettings(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure(() => new App { Profile = output }).UsePlatformDetect().With(Banjian.Views.BoardTypography.FontOptions).SetupWithoutStarting();

        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        var windows = new List<object>();
        string? error = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await CheckViewport(840, 600);
                await CheckViewport(1280, 720);
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", os = Environment.OSVersion.VersionString,
                    checks, windows, error
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task CheckViewport(int width, int height)
        {
            string size = $"{width}x{height}";
            string profile = Path.Combine(output, $"display-{size}-{Guid.NewGuid():N}");
            new SchoolNoticeProfile(profile).Save(new("https://127.0.0.1/", "SYNTHETIC", "display",
                new("display-fixture", "display-binding", "display-school", "高二 4 班")));
            const string action = "明早交实验记录本。";
            var notice = new NoticeReadingFeed.NoticeRowData("display-notice", "实验课资料收交安排",
                action + "\n\n" + string.Join("\n\n", Enumerable.Range(1, 24)
                    .Select(index => $"第 {index} 项，请把资料按班级整理。")), "URGENT");
            var shortWork = new NoticeReadingFeed.HomeworkRow("display-math", "数学", "完成试卷 T14,16,17,20-22,26,28,34,35 明天交", false);
            string homework = string.Join("\n", Enumerable.Range(1, 6)
                .Select(index => $"第 {index} 项，整理观测数据并核对实验记录。"));
            var workWithSteps = shortWork with { Body = homework };
            using var feed = new NoticeReadingFeed { Rows = [notice], Homework = [shortWork] };
            using var http = new HttpClient(feed, disposeHandler: false);
            var client = new SchoolNoticeClient(http);
            var (window, model) = await Open(profile, width, height, BoardPresentation.Spread, client);
            try
            {
                Require(Math.Abs(window.ClientSize.Width - width) < 2 && Math.Abs(window.ClientSize.Height - height) < 2,
                    $"{size} real window has the requested viewport", checks);
                await WaitForNotice(() => model.AllCards is [{ Body: var body }] && body == shortWork.Body && model.Notices.Count == 1);
                await WaitForLayout();
                var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                CheckBoardFonts(window, "数学", checks);
                var paragraph = VisibleText(board).Single(t => t.Text == shortWork.Body);
                Require(WholeTextFits(paragraph, board, window),
                    $"{size} mixed Chinese and Latin question numbers fit without clipping", checks);
                var start = board.CaptureLayoutReplay();
                Require(model.BoardOnePageActive && model.BoardDistanceStandardActive && start.OnePageOutcome == "full",
                    $"{size} a new profile opens in One Page with the standard remote preference", checks);

                var display = await OpenDisplay();
                Require(!display.Panel.GetVisualDescendants().OfType<Button>().Any(button =>
                        AutomationProperties.GetAutomationId(button) is "DockOnePage" or "DockDistance"),
                    $"{size} the display menu has no duplicate mode selector", checks);
                await Invoke(DisplayItem(display.Panel, "DockDistanceTextLarge"));
                Require(display.Menu.IsOpen && model.BoardOnePageActive && model.BoardDistanceLargeActive &&
                        board.CaptureLayoutReplay().Pages.Single().Slots.SequenceEqual(start.Pages.Single().Slots),
                    $"{size} setting the larger remote preference keeps the menu open and leaves One Page unchanged", checks);
                SnapshotDisplay(display.Panel);
                if (width == 840)
                {
                    using (File.Open(Path.Combine(profile, "board-display.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        await Invoke(DisplayItem(display.Panel, "DockSideLeft"));
                        Require(display.Menu.IsOpen && model.DockLeft && model.HasBoardDisplayPreferenceNotice,
                            "A locked preference file keeps the side for this session and explains the save failure", checks);
                    }
                    await Invoke(DisplayItem(display.Panel, "DockSideLeft"));
                    Require(!display.Menu.IsOpen && !model.HasBoardDisplayPreferenceNotice &&
                            new BoardDisplayPreferences(profile).Read() is { DockLeft: true, LargeDistanceText: true },
                        "Choosing the same side retries the write without losing the font selection", checks);
                    display = await OpenDisplay();
                    await Invoke(DisplayItem(display.Panel, "DockSideRight"));
                }
                display.Menu.Hide();
                await WaitForLayout();

                await Invoke(Named<Button>(window, "BoardModeDistance"));
                var remoteText = VisibleText(board).Single(t => t.Text == shortWork.Body);
                Require(WholeTextFits(remoteText, board, window) &&
                        remoteText.FontFamily == paragraph.FontFamily && remoteText.FontWeight == paragraph.FontWeight,
                    $"{size} Remote preserves the mixed homework face and fits all question numbers", checks);
                await Snapshot(window, output, $"remote-fonts-{size}.png");
                double largeBody = VisibleBodySize();
                display = await OpenDisplay();
                await Invoke(DisplayItem(display.Panel, "DockDistanceTextStandard"));
                double standardBody = VisibleBodySize();
                Require(display.Menu.IsOpen && model.BoardDistanceActive && model.BoardDistanceStandardActive && largeBody > standardBody,
                    $"{size} Remote applies the larger text immediately when space allows ({standardBody} → {largeBody} DIP)", checks);
                await Invoke(DisplayItem(display.Panel, "DockDistanceTextLarge"));
                var fullScreen = DisplayItem(display.Panel, "FullScreenToggle");
                await Invoke(fullScreen);
                await WaitForNotice(() => window.WindowState == WindowState.FullScreen && !display.Menu.IsOpen);
                display = await OpenDisplay();
                await Invoke(DisplayItem(display.Panel, "FullScreenToggle"));
                await WaitForNotice(() => window.WindowState == WindowState.Normal && !display.Menu.IsOpen);
                Require(model.BoardDistanceActive && model.BoardDistanceLargeActive &&
                        Math.Abs(window.ClientSize.Width - width) < 2 && Math.Abs(window.ClientSize.Height - height) < 2,
                    $"{size} full screen is a separate action and keeps Remote and its text setting", checks);

                await RefreshWork([workWithSteps]);
                await CheckSameBoard("remote");
                await Invoke(Named<Button>(window, "BoardModeOnePage"));
                await CheckSameBoard("one-page");
                await Invoke(Named<Button>(window, "BoardModeDistance"));

                string massive = string.Join("\n\n", Enumerable.Range(1, 150)
                    .Select(index => $"第 {index} 页：逐项记录数据、实验条件与复核意见，提交前核对原始表格。"));
                await RefreshWork([shortWork with { Body = massive }]);
                var preview = CardButtons(window).Single();
                Require(board.CaptureLayoutReplay().Pages.Single().Slots.Single().Preview &&
                        HasReadingCue(preview),
                    $"{size} one oversized assignment becomes a labelled continuation instead of vanishing", checks);
                await Invoke(preview);
                await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                Require(Named<TextBlock>(window, "FullAssignmentBody").Text == massive,
                    $"{size} assignment continuation contains the exact original body", checks);
                await Invoke(Named<Button>(window, "ReturnFromAssignmentDetail"));
                await WaitForNotice(() => !model.HasDetail && !window.IsReadingOverlayAnimating);
                await Snapshot(window, output, $"{size}-assignment-continuation.png");

                var overflow = Enumerable.Range(1, 10).Select(index => new NoticeReadingFeed.HomeworkRow(
                    $"overflow-{index:D2}", $"课程 {index}", $"完成第 {index} 份课堂练习。", false)).ToArray();
                await RefreshWork(overflow);
                var pages = board.CaptureLayoutReplay();
                while (pages.CurrentPage > 0)
                {
                    await Invoke(Named<Button>(window, "PreviousBoardPage"));
                    pages = board.CaptureLayoutReplay();
                }
                Require(pages.Pages.Length > 1 && pages.Pages.SelectMany(page => page.Slots).Select(slot => slot.Subject)
                            .SequenceEqual(model.AllCards.Select(card => card.SubjectId)),
                    $"{size} Remote gives every homework one place across manual overflow pages", checks);
                await Invoke(Named<Button>(window, "NextBoardPage"));
                Require(board.CaptureLayoutReplay().CurrentPage == 1 && model.BoardDistanceActive,
                    $"{size} the overflow control advances the board manually without switching modes", checks);
                await ReadNotice(FindNotice());
                Require(board.CaptureLayoutReplay().CurrentPage == 1,
                    $"{size} returning from the notice keeps the selected overflow page", checks);
                await Snapshot(window, output, $"{size}-remote-overflow.png");
                display = await OpenDisplay();
                await Invoke(DisplayItem(display.Panel, "DockSideLeft"));
                var pager = Named<Border>(window, "HomeworkPager");
                var viewport = Named<Control>(window, "HomeworkMotionViewport");
                Require(!display.Menu.IsOpen && model.DockLeft && model.BoardDistanceLargeActive &&
                        (BoundsIn(Named<Control>(window, "BoardDock"), window).Contains(BoundsIn(pager, window).Center) ||
                         Math.Abs(BoundsIn(pager, window).Left - BoundsIn(viewport, window).Left) < 1) &&
                        BoundsIn(Named<Button>(window, "PreviousBoardPage"), window).Right <
                            BoundsIn(Named<Button>(window, "NextBoardPage"), window).Left &&
                        board.CaptureLayoutReplay().CurrentPage == 1 && model.BoardDistanceActive,
                    $"{size} switching sides keeps page two, reading direction and the selected font", checks);
                await Snapshot(window, output, $"{size}-left-overflow.png");
                display = await OpenDisplay();
                await Invoke(DisplayItem(display.Panel, "DockDistanceTextStandard"));
                await Invoke(DisplayItem(display.Panel, "DockDistanceTextLarge"));
                display.Menu.Hide();
                windows.Add(new { size, viewport = WindowSize(window), standardBody, largeBody, manualPages = pages.Pages.Length });

                async Task<(Flyout Menu, Control Panel)> OpenDisplay()
                {
                    var dock = Named<Button>(window, "DockDisplay");
                    var popup = (Flyout)dock.Flyout!;
                    popup.ShowAt(dock);
                    await WaitForLayout();
                    return (popup, (Control)popup.Content!);
                }

                void SnapshotDisplay(Control panel)
                {
                    var presenter = panel.GetVisualAncestors().OfType<FlyoutPresenter>().First();
                    double scale = window.RenderScaling;
                    var pixels = new PixelSize((int)Math.Ceiling(presenter.Bounds.Width * scale),
                        (int)Math.Ceiling(presenter.Bounds.Height * scale));
                    using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
                    bitmap.Render(presenter);
                    bitmap.Save(Path.Combine(output, $"{size}-display-settings.png"), new PngBitmapEncoderOptions());
                }

                double VisibleBodySize() => VisibleText(CardButtons(window).Single())
                    .Where(label => label.Classes.Contains("homework-paragraph")).Min(label => label.FontSize);

                async Task RefreshWork(NoticeReadingFeed.HomeworkRow[] rows)
                {
                    feed.Homework = rows;
                    await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                    model.RefreshNoticesCommand.Execute(null);
                    await WaitForNotice(() => model.AllCards.Count == rows.Length && model.AllCards.Any(card =>
                        card.SubjectId == rows[0].Id && card.Body == rows[0].Body));
                    await WaitForLayout();
                }

                Button FindNotice() => window.GetVisualDescendants().OfType<Button>().First(button =>
                    button.IsEffectivelyVisible && button.Command == model.OpenNoticeFromBoardCommand &&
                    button.CommandParameter is SchoolNotice item && item.Id == notice.Id);

                async Task CheckSameBoard(string mode)
                {
                    var plan = board.CaptureLayoutReplay();
                    var assignment = CardButtons(window).Single();
                    await Snapshot(window, output, $"{size}-{mode}-long-work-and-notice.png");
                    var schoolNotice = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                        button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "ReadInlineSchoolNotice");
                    if (schoolNotice is null)
                        throw new InvalidOperationException($"{size} {mode} has no inline notice at {board.Bounds.Size} with {VisibleBodySize()} DIP homework.");
                    var assignmentLabels = VisibleText(assignment).ToArray();
                    Rect WindowBounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
                    Require(plan.Pages is [{ Slots: [var slot] }] &&
                            (slot.Preview ? HasReadingCue(assignment)
                                : IsCompleteText(assignmentLabels, homework)) &&
                            VisibleText(schoolNotice).Any(label => Text(label).Contains(action, StringComparison.Ordinal) &&
                                label.TextLayout.TextLines.All(line => !line.HasCollapsed && !line.HasOverflowed)) &&
                            !WindowBounds(schoolNotice).Deflate(1).Intersects(WindowBounds(assignment).Deflate(1)),
                        $"{size} {mode} fits the long assignment and the long notice action in separate areas of the same board", checks);
                    await ReadNotice(schoolNotice);
                }

                async Task ReadNotice(Button opener)
                {
                    Require(opener.Focus(NavigationMethod.Tab), $"{size} notice continuation is reachable by keyboard", checks);
                    await Invoke(opener);
                    await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                    Require(model.SelectedNotice?.Id == notice.Id && Named<TextBlock>(window, "NoticeBody").Text == notice.Body,
                        $"{size} notice continuation contains the exact original notice", checks);
                    await Invoke(Named<Button>(window, "CloseNotices"));
                    await WaitForNotice(() => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                }
            }
            finally { window.Close(); }

            var (reopened, reopenedModel) = await Open(profile, width, height, BoardPresentation.Spread, client);
            try
            {
                Require(reopenedModel.BoardOnePageActive && reopenedModel.BoardDistanceLargeActive && reopenedModel.DockLeft &&
                        BoundsIn(Named<Button>(reopened, "BoardPreviousDate"), reopened).X < width / 2,
                    $"{size} reopening the same profile restores dock side and text preference and opens in One Page", checks);
            }
            finally { reopened.Close(); }

            if (width == 840)
            {
                File.WriteAllText(Path.Combine(profile, "board-display.json"), "{\"largeDistanceText\":true}");
                var (legacy, legacyModel) = await Open(profile, width, height, BoardPresentation.Spread, client);
                try
                {
                    Require(!legacyModel.DockLeft && legacyModel.BoardDistanceLargeActive,
                        "A legacy preference keeps its text size and defaults to the right", checks);
                }
                finally { legacy.Close(); }

                File.WriteAllText(Path.Combine(profile, "board-display.json"), "{\"largeDistanceText\":\"damaged\"}");
                var (recovered, recoveredModel) = await Open(profile, width, height, BoardPresentation.Spread, client);
                try
                {
                    Require(recoveredModel.BoardOnePageActive && recoveredModel.BoardDistanceStandardActive && !recoveredModel.DockLeft,
                        "An unreadable font preference falls back to standard without blocking One Page", checks);
                }
                finally { recovered.Close(); }
            }
        }

        static Button DisplayItem(Control panel, string id) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == id);
    }
}
