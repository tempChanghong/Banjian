using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    // Retain the first-round observations and optionally enforce the corrected behavior.
    private static int CaptureReviewBaseline(string output, bool verify = false)
    {
        Directory.CreateDirectory(output);
        string root = Path.Combine(output, "review-" + Guid.NewGuid().ToString("N"));
        AppBuilder.Configure(() => new App { Profile = root }).UseBoardDesktop().SetupWithoutStarting();
        var observations = new Dictionary<string, object>();
        var checks = new List<string>();
        string? error = null;
        using var stop = new CancellationTokenSource();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await Preset(false);
                await Preset(true);
                await Retry();
                await Withdrawal();
                await Refresh();
            }
            catch (Exception ex) { error = ex.ToString(); Console.Error.WriteLine(error); }
            finally
            {
                var json = JsonSerializer.Serialize(new { observations, checks, error }, new JsonSerializerOptions { WriteIndented = true });
                Console.WriteLine(json);
                File.WriteAllText(Path.Combine(output, "baseline.json"), json);
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null && observations.Count == 5 ? 0 : 1;

        async Task Preset(bool activation)
        {
            var preset = new SchoolAccessPreset("https://a.invalid/", "甲校", "AAA", SchoolAccessPresetSource.LocalDownloader);
            using var handler = new ReviewLoginHandler();
            using var http = new HttpClient(handler);
            var (window, model) = await OpenStartup(Path.Combine(root, activation ? "02" : "01"), 1280, 720,
                new StartupSchoolContext(StartupLoginPolicy.Auto, () => preset), new SchoolNoticeClient(http));
            try
            {
                if (activation)
                {
                    model.NoticeLoginCode = "test-screen";
                    model.NoticePin = "1234";
                    preset = new("https://b.invalid/", "乙校", "BBB", SchoolAccessPresetSource.LocalDownloader);
                    model.RefreshStartupPresetOnActivation();
                    if (verify) Require(model.NoticeServer == "https://a.invalid/" && model.NoticeSchoolCode == "AAA" &&
                        model.StartupPresetSchoolName == "甲校" && model.NoticeLoginCode == "test-screen" &&
                        model.NoticePin == "1234" && handler.Host is null && model.ShowDetectedPreset,
                        "A newly detected school stays separate from the entered credentials", checks);
                    observations["02"] = new { model.NoticeServer, accountRetained = model.NoticeLoginCode.Length > 0,
                        pinRetained = model.NoticePin.Length > 0, requestSent = handler.Host != null };
                    return;
                }
                await Invoke(Named<Button>(window, "StartupChangeServer"));
                model.NoticeServer = "https://b.invalid/";
                await Invoke(Named<Button>(window, "UseDetectedPresetButton"));
                model.NoticeLoginCode = "test-screen";
                model.NoticePin = "1234";
                model.ConnectNoticesCommand.Execute(null);
                await WaitForNotice(() => handler.Host != null);
                if (verify) Require(handler.Host == "a.invalid" && model.NoticeSchoolCode == "AAA" &&
                    model.StartupPresetSchoolName == "甲校", "The active preset owns the actual request", checks);
                observations["01"] = new { preset = preset.BackendUrl, model.StartupPresetSchoolName, requestHost = handler.Host };
            }
            finally { window.Close(); }
        }

        async Task Retry()
        {
            string path = Path.Combine(root, "03");
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed);
            new SchoolNoticeProfile(path).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
                new("token-original", "original", "school", "原试验屏")));
            var (window, model) = await Open(path, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
            try
            {
                await WaitForNotice(() => model.LiveSubjects.Count == 2 && model.RefreshNoticesCommand.CanExecute(null));
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                Named<TextBox>(window, "LiveAssignmentEditor").Text = "整理数学错题";
                await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => !model.HasLiveJob && model.HasLiveRecovery);
                await Invoke(Named<Button>(window, "LiveVerifyReceipt"));
                await WaitForNotice(() => model.LiveRecovery?.MayRetry == true);
                await Invoke(SubjectButton(window, "语文"));
                if (!model.CanEditLiveDraft) await Invoke(Target(window, "行政班 · 试验班"));
                Named<TextBox>(window, "LiveAssignmentEditor").Text = "语文草稿";
                var scope = model.EditableLiveSelection!.Value.Scope;
                if (verify)
                {
                    model.Resize(840, 600, true, 215);
                    await WaitForLayout();
                    Require(!model.LiveComposerCompact && model.LiveRecovery?.Subject == "数学",
                        "The expanded 341 DIP row still identifies the original record", checks);
                }
                model.Resize(840, 600, true, 216);
                await WaitForLayout();
                var retry = Named<Button>(window, "LiveRetryOperation");
                await Invoke(retry);
                await Snapshot(window, output, "03-confirm.png");
                var selected = model.ActiveSubject;
                var confirmation = model.LiveRecoveryDetail;
                bool compact = model.LiveComposerCompact;
                if (verify)
                {
                    Require(compact && selected == "语文" && confirmation.Contains("数学") &&
                        confirmation.Contains("试验班") && confirmation.Contains(scope.Date.ToString("yyyy-MM-dd")) &&
                        confirmation.Contains("整理数学错题") && feed.Attempts.Length == 1,
                        "The compact confirmation identifies the original math submission before retry", checks);
                    Named<TextBox>(window, "LiveAssignmentEditor").Text = "语文草稿修改";
                    await Invoke(retry);
                    Require(feed.Attempts.Length == 1 && model.LiveRecoveryDetail == confirmation,
                        "Typing in another draft cancels the armed retry", checks);
                }
                feed.LosePostResponse = false;
                await Invoke(retry);
                await WaitForNotice(() => model.RetryReview && !model.HasLiveJob);
                Require(feed.Attempts.Length == 1 && model.ComparisonHeading.Contains("数学") &&
                        model.ComparisonLocal.Contains("整理数学错题") && !model.ComparisonLocal.Contains("语文草稿"),
                    "Retry waits for review of the original math submission before sending anything", checks);
                await Invoke(Named<Button>(window, "AppendLocal"));
                await WaitForNotice(() => feed.Attempts.Length == 2);
                if (verify)
                {
                    await WaitForNotice(() => !model.HasLiveJob);
                    Require(feed.Attempts[0] == feed.Attempts[1] && model.Editing && model.EditorText == "语文草稿修改" &&
                        new SchoolEntryWorkspace(path, scope).Drafts.Any(d => d.Body == "语文草稿修改"),
                        "Retry preserves the original request and keeps the other draft open and on disk", checks);
                }
                observations["03"] = new { compact, selected, confirmation, resent = feed.Attempts[1].Subject,
                    originalUnchanged = feed.Attempts[0] == feed.Attempts[1] };
            }
            finally { window.Close(); }
        }

        async Task Withdrawal()
        {
            string path = Path.Combine(root, "04");
            var model = SchoolEntryPreview.CreateBoard(path);
            model.OpenCardCommand.Execute(model.AllCards[0]);
            model.EditorText = "仅用于写入失败验证";
            // Block only this disposable profile's edit directory with a file.
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "entry-preview-card-edits"), "fixture");
            bool saved = model.FlushDrafts();
            if (saved || !model.IsEditingBoardCard) throw new InvalidOperationException("Failed to induce a draft write failure.");
            var frame = new StudyEditFrame(Guid.NewGuid(), 0, 0, 1000, 650);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(frame, JsonSerializerOptions.Web) + "\n"));
            var session = await StudyEditSession.ReadAsync(input, CancellationToken.None);
            var window = new MainWindow { DataContext = model };
            if (!window.ConfigureForStudyEdit(session)) throw new InvalidOperationException("Invalid test placement.");
            CloakBeforeShow(window);
            window.Show();
            await WaitForNotice(() => !window.IsVisible);
            if (verify) Require(!saved && !window.IsVisible, "Failed disk writes cannot block controlled withdrawal", checks);
            observations["04"] = new { saved, closedAfterParentEof = !window.IsVisible, hostStatus = "not measured" };
        }

        async Task Refresh()
        {
            string path = Path.Combine(root, "05");
            new SchoolNoticeProfile(path).Save(new("https://127.0.0.1/", "SAMPLE", "DISPLAY",
                new("isolated-reader-refresh", "reader-refresh-binding", "reader-refresh-school", "全文联验班")));
            using var feed = new ReadingRevisionFeed();
            using var http = new HttpClient(feed);
            var (window, model) = await Open(path, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
            try
            {
                await WaitForNotice(() => model.AllCards is [{ SubjectId: ReadingRevisionFeed.AssignmentId }]);
                await Invoke(CardButtons(window).Single());
                var reader = Named<ScrollViewer>(window, "DetailReader");
                reader.Offset = new Vector(0, 320);
                await WaitForLayout();
                double before = reader.Offset.Y;
                feed.Revision++;
                await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                model.RefreshNoticesCommand.Execute(null);
                await WaitForNotice(() => model.Detail?.Body == feed.CurrentBody);
                await Snapshot(window, output, "05-revised.png");
                var overlay = Named<Grid>(window, "DetailOverlay");
                observations["05"] = new { before, after = reader.Offset.Y, revision = feed.Revision,
                    hasUpdateLabel = overlay.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                        t.IsEffectivelyVisible && (t.Text?.Contains("已更新") == true || t.Text?.Contains("从头查看") == true)) };
                if (!verify) return;
                Require(model.DetailUpdated && before > 0 && Math.Abs(before - reader.Offset.Y) < 1,
                    "Same-ID revision preserves the offset and offers a return to the start", checks);
                await Invoke(Named<Button>(window, "ReadUpdatedFromStart"));
                Require(!model.DetailUpdated && reader.Offset.Y < 1 && reader.IsFocused,
                    "Acknowledging a revision starts at the top with keyboard focus", checks);
                async Task Poll()
                {
                    await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                    model.RefreshNoticesCommand.Execute(null);
                    await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                    await WaitForLayout();
                }
                await Poll();
                Require(!model.DetailUpdated, "An unchanged feed does not announce again", checks);
                foreach (var change in new Action[] { () => feed.Prefix = "更正首段。", () => feed.Title = "新标题",
                             () => feed.Deadline = DateTimeOffset.UtcNow.AddDays(1) })
                {
                    change();
                    await Poll();
                    Require(model.DetailUpdated, "A changed opening line, title or deadline prompts review", checks);
                    await Invoke(Named<Button>(window, "ReadUpdatedFromStart"));
                }
                model.BoardDistanceCommand.Execute(null);
                model.UseLargeBoardDistanceTextCommand.Execute(null);
                await WaitForLayout();
                reader.Offset = new Vector(0, 245);
                await Invoke(Named<Button>(window, "DetailHistory"));
                await WaitForNotice(() => model.HistoryOpen && !model.HistoryLoading);
                Require(model.HistoryRows.Count == 2 && model.SelectedHistoryRow?.Revision == 2 &&
                        Named<TextBlock>(window, "HomeworkHistoryBody").FontSize == 32,
                    $"Opening history retains distance type and selects version 2 ({model.HistoryStatus})", checks);
                var history = Named<ScrollViewer>(window, "HomeworkHistoryReader");
                var versions = Named<ListBox>(window, "HomeworkHistoryRows");
                versions.SelectedItem = model.HistoryRows[1];
                await WaitForLayout();
                history.Offset = new Vector(0, 360);
                await WaitForLayout();
                feed.Revision++;
                await Poll();
                Require(model.SelectedHistoryRow?.Revision == 1 && model.HistoryBody.Contains("原版 1") &&
                        model.HistoryRows.All(row => !row.Label.Contains("当前")) &&
                        model.HistoryUpdateLabel.Contains("第 3 版") && Math.Abs(history.Offset.Y - 360) < 1,
                    "A newer feed keeps the selected historical revision and offset without a stale current label", checks);
                await Snapshot(window, output, "08-history-update.png");
                await Invoke(Named<Button>(window, "PreviousReadingItem"));
                await WaitForLayout();
                Require(history.Offset.Y < 1 && model.SelectedHistoryRow?.Revision == 2,
                    "A new version opens at its beginning", checks);
                await Invoke(Named<Button>(window, "NextReadingItem"));
                await WaitForLayout();
                Require(Math.Abs(history.Offset.Y - 360) < 1, "Returning to an older revision restores its position", checks);
                window.MinWidth = 420;
                window.MinHeight = 280;
                await ResizeTestViewport(window, 420, 280, CloakWindows);
                await Snapshot(window, output, "08-history-narrow.png");
                Require(history.Viewport.Height >= 96 && history.Viewport.Width > 330 && BoundsIn(Named<Button>(window, "CloseHomeworkHistory"), window).Right <= window.ClientSize.Width + 1 &&
                        BoundsIn(Named<Button>(window, "ViewLatestHistory"), window).Bottom <= window.ClientSize.Height + 1,
                    $"Narrow history keeps a usable reader and both actions (viewport {history.Viewport.Height})", checks);
                await ResizeTestViewport(window, 840, 600, CloakWindows);
                feed.FailLatest = true;
                await Invoke(Named<Button>(window, "ViewLatestHistory"));
                await WaitForNotice(() => !model.HistoryLoading);
                Require(model.HistoryCanRetry && model.SelectedHistoryRow?.Revision == 1 && Math.Abs(history.Offset.Y - 360) < 1,
                    "Failure to fetch the latest does not drop the version being read", checks);
                feed.FailLatest = false;
                await Invoke(Named<Button>(window, "RetryHomeworkHistory"));
                await WaitForNotice(() => !model.HistoryLoading);
                Require(model.SelectedHistoryRow?.Revision == 3 && model.HistoryUpdateLabel == "" &&
                        model.HistoryRows.Count == 3 && model.HistoryRows.Last().Body.Contains("已清理") && history.Offset.Y < 1,
                    "Retry reads the new version and keeps purged snapshots out of the text", checks);
                await Invoke(Named<Button>(window, "CloseHomeworkHistory"));
                await WaitForLayout();
                Require(!model.HistoryOpen && model.HasDetail && model.DetailUpdated && Math.Abs(reader.Offset.Y - 245) < 1 &&
                        Named<Button>(window, "DetailHistory").IsFocused,
                    "History returns to the updated article, original offset and opener", checks);
                feed.HoldHistory = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await Invoke(Named<Button>(window, "DetailHistory"));
                await WaitForNotice(() => feed.HistoryWaiting && model.HistoryOpen && model.HistoryLoading);
                feed.Withdrawn = true;
                await Poll();
                Require(!model.HistoryOpen && model.HistoryRows.Count == 0 && !model.HasDetail && !model.DetailUpdated && model.AllCards.Count == 0,
                    "Withdrawal clears both the article and the prompt", checks);
                feed.HoldHistory.SetResult();
                await WaitForNotice(() => !feed.HistoryWaiting);
                await WaitForLayout();
                Require(!model.HistoryOpen && !model.HistoryLoading && model.HistoryRows.Count == 0 && model.HistoryBody == "",
                    "A late history page cannot restore withdrawn text", checks);
                feed.Withdrawn = false;
                await Poll();
                await Invoke(CardButtons(window).Single());
                feed.Forbidden = true;
                await Poll();
                Require(!model.HasDetail && !model.DetailUpdated && model.AllCards.Count == 0,
                    "Denied access clears previously readable content immediately", checks);
            }
            finally { window.Close(); }
        }
    }

    private sealed class ReviewLoginHandler : HttpMessageHandler
    {
        internal string? Host { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Host = request.RequestUri!.Host;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
    }
}
