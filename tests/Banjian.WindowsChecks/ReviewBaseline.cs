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
    // Diagnostic only: report observed state rather than turning known defects
    // into required behavior. Every request is handled in memory.
    private static int CaptureReviewBaseline(string output)
    {
        Directory.CreateDirectory(output);
        string root = Path.Combine(output, "review-" + Guid.NewGuid().ToString("N"));
        AppBuilder.Configure(() => new App { Profile = root }).UsePlatformDetect().SetupWithoutStarting();
        var observations = new Dictionary<string, object>();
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
                var json = JsonSerializer.Serialize(new { observations, error }, new JsonSerializerOptions { WriteIndented = true });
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
                model.Resize(840, 600, true, 216);
                await WaitForLayout();
                var retry = Named<Button>(window, "LiveRetryOperation");
                await Invoke(retry);
                await Snapshot(window, output, "03-confirm.png");
                var selected = model.ActiveSubject;
                var confirmation = model.LiveRecoveryDetail;
                bool compact = model.LiveComposerCompact;
                feed.LosePostResponse = false;
                await Invoke(retry);
                await WaitForNotice(() => feed.Attempts.Length == 2);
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
            window.ConfigureForStudyEdit(session);
            CloakBeforeShow(window);
            window.Show();
            await WaitForNotice(() => !window.IsVisible);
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
