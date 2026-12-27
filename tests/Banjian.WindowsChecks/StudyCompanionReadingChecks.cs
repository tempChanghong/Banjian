using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    internal static int CheckStudyCompanionReading(string output, Func<AppBuilder, AppBuilder>? configure = null)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var builder = AppBuilder.Configure(() => new App { Profile = Path.Combine(output, "profile") });
        if (configure is null) builder.UsePlatformDetect().SetupWithoutStarting();
        else configure(builder).SetupWithoutStarting();

        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        string? error = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                string body = string.Join('\n', Enumerable.Range(1, 65).Select(number => $"第 {number} 段。请仔细阅读并完成本节练习。"));
                var frame = new StudyBoardFrame(Guid.NewGuid(), new DateOnly(2026, 12, 5), 0, 0, 840, 600,
                    [new("study-work", "物理", "课堂习题", body)],
                    [new("自习提醒", body), new("下节课安排", body)], "高二四班");
                byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(frame,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)) + "\n");
                using var firstParent = new CompanionFrameStream(payload);
                var (window, model) = await Show(firstParent);
                try
                {
                    Require(model.BoardOnePageActive, "Companion starts in one-page mode", checks);
                    Require(model.NoticeHeading == "学校通知 · 2 条" &&
                            window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "2" && Avalonia.Automation.AutomationProperties.GetName(label) == model.NoticeHeading),
                        "Real study notices are labelled as school notices on the board", checks);
                    var home = Named<Button>(window, "ReturnToStudy");
                    var recall = Named<Button>(window, "RecallStudyDock");
                    Require(BoundsIn(home, window).Right > window.ClientSize.Width - 24 &&
                        BoundsIn(home, window).Bottom > window.ClientSize.Height - 20 && home.Bounds.Height >= 48 &&
                        BoundsIn(recall, window).Left < 24, "Self-study starts with low actions at the right edge", checks);
                    await Invoke(recall);
                    Require(model.DockLeft && BoundsIn(home, window).Left < 24 && BoundsIn(recall, window).Right > window.ClientSize.Width - 24 &&
                        Named<Button>(window, "OnePage").IsFocused, "Switching sides keeps focus away from the exit action", checks);
                    if (configure is null) await Snapshot(window, output, "14-companion-left.png");
                    int readingChanges = 0;
                    model.BoardReadingModeChangedByUser += () => readingChanges++;
                    var distance = window.GetVisualDescendants().OfType<Button>()
                        .Single(button => Equals(button.Content, "远观"));
                    await Invoke(distance);
                    Require(model.BoardDistanceActive && readingChanges == 1,
                        "Companion uses the shared reading-mode command", checks);

                    await Invoke(CardButtons(window).Single());
                    Require(model.HasDetail && Named<ScrollViewer>(window, "AssignmentReader").IsFocused,
                        "Opening an assignment focuses its text", checks);
                    Require(BoundsIn(Named<Button>(window, "ReturnFromDetail"), window).Left < 24,
                        "The assignment reader follows the chosen side", checks);
                    ScrollViewer assignment = BodyScroll(window, "StudyCompanionAssignmentBody");
                    await ScrollToEnd(assignment);
                    await Escape(window, assignment);
                    Require(window.IsVisible && !model.HasDetail && CardButtons(window).Single().IsFocused,
                        "Escape closes the assignment and refocuses the original assignment", checks);
                    await Invoke(CardButtons(window).Single());
                    Require(assignment.Offset.Y > 0, "Reopening the same assignment retains its reading position", checks);
                    await Escape(window, assignment);

                    await Invoke(Named<Button>(window, "OpenNotices"));
                    Require(model.NoticeCenterOpen && Named<ScrollViewer>(window, "NoticeReader").IsFocused,
                        "Opening a notice list focuses its text", checks);
                    ScrollViewer notices = BodyScroll(window, "StudyCompanionNoticeBody");
                    await ScrollToEnd(notices);
                    await Invoke(window.GetVisualDescendants().OfType<Button>()
                        .Single(button => Equals(button.Content, "自习提醒")));
                    Require(notices.Offset.Y > 0, "Reselecting the current notice preserves the reading position", checks);
                    await Invoke(recall);
                    Require(!model.DockLeft && notices.IsFocused && notices.Offset.Y > 0 &&
                            BoundsIn(Named<Button>(window, "ReturnFromNotice"), window).Right > window.ClientSize.Width - 24,
                        "Moving the notice reader keeps the same text, position and keyboard focus", checks);
                    await Invoke(Named<Button>(window, "NextReadingItem"));
                    Require(model.SelectedNotice?.Title == "下节课安排" && notices.Offset.Y == 0,
                        "A different notice starts from the title after the previous notice was scrolled", checks);
                    Require(window.GetVisualDescendants().OfType<Button>().Single(button =>
                        Equals(button.Content, "下节课安排")).Classes.Contains("selected"), "Notice selection follows the current item", checks);
                    await Escape(window, notices);
                    Require(window.IsVisible && !model.NoticeCenterOpen && Named<Button>(window, "OpenNotices").IsFocused,
                        "Escape closes the notices and keeps the companion open", checks);
                    await Escape(window, Named<Button>(window, "OpenNotices"));
                    Require(!window.IsVisible, "Escape from the board returns to self-study", checks);
                }
                finally { if (window.IsVisible) window.Close(); }

                using var secondParent = new CompanionFrameStream(payload);
                var (second, secondModel) = await Show(secondParent);
                try
                {
                    second.Width = 420;
                    second.Height = 280;
                    await WaitForLayout();
                    if (configure is null) await Snapshot(second, output, "compact.png");
                    var noticeAction = Named<Button>(second, "StudyNotices");
                    Require(noticeAction.IsEffectivelyVisible && BoundsIn(noticeAction, second).Bottom > second.ClientSize.Height - 20 &&
                            BoundsIn(noticeAction, second).Left >= BoundsIn(Named<Button>(second, "RecallStudyDock"), second).Right,
                        "The narrow board keeps a reachable shortcut to school notices", checks);
                    await Invoke(noticeAction);
                    await Invoke(Named<Button>(second, "ReturnFromNotice"));
                    Require(noticeAction.IsFocused, "Closing notifications restores the lower shortcut", checks);
                    await Invoke(noticeAction);
                    if (configure is null) await Snapshot(second, output, "notices.png");
                    Require(secondModel.NoticeCenterOpen, "The second companion is in the notice reader", checks);
                    await Invoke(Named<Button>(second, "ReturnToStudy"));
                    Require(!second.IsVisible, "Return to self-study closes the window from the reader", checks);
                }
                finally { if (second.IsVisible) second.Close(); }

                var pair = frame with { Assignments = [frame.Assignments[0], new("more", "物理", "第二份作业", body)] };
                using var withdrawn = new CompanionFrameStream(Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(pair, JsonSerializerOptions.Web) + "\n"));
                var (third, thirdModel) = await Show(withdrawn);
                third.Width = 420;
                third.Height = 280;
                await WaitForLayout();
                await Invoke(CardButtons(third).First());
                var compactActions = new[] { "RecallStudyDock", "ReturnToStudy", "PreviousReadingItem", "NextReadingItem", "ReturnFromDetail" }
                    .Select(id => BoundsIn(Named<Button>(third, id), third)).ToArray();
                Require(!thirdModel.DockLeft && compactActions.All(rect => rect.Height >= 48 && rect.Bottom > third.ClientSize.Height - 20 &&
                    rect.Left >= 0 && rect.Right <= third.ClientSize.Width) &&
                    compactActions.Zip(compactActions.Skip(1)).All(pair => pair.First.Right <= pair.Second.Left),
                    "The 420 DIP companion keeps both exits and the ordered steps in one row", checks);
                var firstText = BodyScroll(third, "StudyCompanionAssignmentBody");
                await ScrollToEnd(firstText);
                await Invoke(Named<Button>(third, "RecallStudyDock"));
                Require(thirdModel.DockLeft && firstText.Offset.Y > 0 && firstText.IsFocused &&
                    BoundsIn(Named<Button>(third, "ReturnFromDetail"), third).Left < 24,
                    "The compact reader can change sides without closing or resetting the text", checks);
                await Invoke(Named<Button>(third, "NextReadingItem"));
                Require(thirdModel.Detail?.RecordId == "more" && firstText.Offset.Y == 0,
                    "Two assignments for the same subject have independent reading positions", checks);
                if (configure is null) await Snapshot(third, output, "pair.png");
                await Invoke(Named<Button>(third, "PreviousReadingItem"));
                Require(thirdModel.Detail?.RecordId == "study-work" && firstText.Offset.Y > 0,
                    "Stepping back restores the first assignment", checks);
                bool closed = false;
                third.Closed += (_, _) => closed = true;
                third.Hide();
                withdrawn.Dispose();
                await WaitForNotice(() => closed);
                Require(!third.IsVisible, "Host withdrawal closes an open reader", checks);
            }
            catch (Exception failure) { error = failure.ToString(); }
            finally
            {
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", checks, error,
                    platform = configure is null ? "Win32" : "Avalonia Headless"
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        if (error is not null) Console.Error.WriteLine(error);
        return error is null ? 0 : 1;

        async Task<(StudyCompanionWindow Window, BoardViewModel Model)> Show(Stream parent)
        {
            var session = await StudyCompanionSession.ReadAsync(parent, stop.Token);
            var window = new StudyCompanionWindow(session) { Width = 840, Height = 600 };
            if (configure is null && CloakWindows) CloakBeforeShow(window);
            window.Show();
            await WaitForLayout();
            return (window, (BoardViewModel)window.DataContext!);
        }

        static ScrollViewer BodyScroll(Window window, string body) =>
            Named<TextBlock>(window, body).GetVisualAncestors().OfType<ScrollViewer>().First();

        async Task ScrollToEnd(ScrollViewer reader)
        {
            reader.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End });
            await WaitForLayout();
            Require(reader.Offset.Y > 0, "The long reader can be scrolled down", checks);
        }

        async Task Escape(Window window, Control focused)
        {
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            focused.RaiseEvent(key);
            await WaitForLayout();
            if (!key.Handled) throw new InvalidOperationException($"Unhandled Escape in {window.Title}.");
        }
    }

    private sealed class CompanionFrameStream(byte[] frame) : MemoryStream(frame)
    {
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            Position < Length ? base.ReadAsync(buffer, token) : new(_exit.Task.WaitAsync(token));

        protected override void Dispose(bool disposing)
        {
            if (disposing) _exit.TrySetResult(0);
            base.Dispose(disposing);
        }
    }
}
