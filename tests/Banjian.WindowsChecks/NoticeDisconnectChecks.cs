using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckNoticeDisconnect(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure(() => new App { Profile = output }).UsePlatformDetect().SetupWithoutStarting();

        using var end = new CancellationTokenSource();
        var checks = new List<string>();
        var failures = new Dictionary<string, string>();
        var windows = new Dictionary<string, object>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (!CloakWindows)
                    throw new InvalidOperationException("Set BANJIAN_WINDOWS_CHECKS_CLOAK=1 before running the non-activating test.");
                await Run(840, 600);
                await Run(1280, 720);
                await RunRetainedProfile(corrupted: false);
                await RunRetainedProfile(corrupted: true);
                await RunRetainedProfile(corrupted: false, new("token-original", "", "school", "原试验屏"));
                await RunRetainedProfile(corrupted: false, new("token-original", "original", " ", "原试验屏"));
            }
            catch (Exception error)
            {
                failures.Add("runner", error.ToString());
                Console.Error.WriteLine(error);
            }
            finally
            {
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(
                    new { status = failures.Count == 0 ? "PASSED" : "FAILED", checks, failures, windows },
                    new JsonSerializerOptions { WriteIndented = true }));
                end.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(end.Token);
        return failures.Count == 0 ? 0 : 1;

        async Task Run(int width, int height)
        {
            string size = $"{width}x{height}";
            MainWindow? opened = null;
            try
            {
                string profile = Path.Combine(output, $"profile-{size}-{Guid.NewGuid():N}");
                var credentials = new SchoolNoticeProfile(profile);
                credentials.Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
                    new("token-original", "original", "school", "原试验屏")));
                string sessionFile = Path.Combine(profile, "notice-screen.dpapi");
                byte[] saved = File.ReadAllBytes(sessionFile);
                var entry = new EntryReceiptFeed();
                using var notices = new NoticeReadingFeed();
                using var handler = new DisconnectFixtureFeed(entry, notices);
                using var http = new HttpClient(handler, disposeHandler: false);
                (var window, var model) = await Open(profile, width, height, BoardPresentation.Spread, new SchoolNoticeClient(http));
                opened = window;
                windows.Add(size, WindowSize(window));
                await WaitForNotice(() => model.LiveSubjects.Count == 2 && model.Notices.Count == 2 &&
                    model.RefreshNoticesCommand.CanExecute(null));
                await Invoke(Named<Button>(window, "DockNotices"));
                await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                var refresh = Named<Button>(window, "RefreshNotices");
                var closeReading = Named<Button>(window, "CloseNotices");
                Require(closeReading.IsEffectivelyVisible &&
                    !Visible(window, "OpenNoticeConnection") && !Visible(window, "RequestNoticeDisconnect") &&
                    !window.GetVisualDescendants().OfType<Button>().Any(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, model.DisconnectNoticesCommand)),
                    $"{size}: linked notice reader exposes only refresh and return among connection actions", checks);
                Require(refresh.IsEffectivelyVisible && refresh.Classes.Contains("quiet") &&
                    !refresh.Classes.Contains("primary") && refresh.Bounds.Height >= 44,
                    $"{size}: refresh remains a quiet, touch-size reading action", checks);
                await Snapshot(window, output, $"01-linked-reader-{size}.png");

                var reader = Named<ScrollViewer>(window, "NoticeBodyScroll");
                reader.Offset = new Vector(0, 440);
                await WaitForLayout();
                double offset = reader.Offset.Y;
                string? selection = model.SelectedNotice?.Id;
                int reads = notices.Reads;
                await Invoke(refresh);
                await WaitForNotice(() => notices.Reads > reads && model.RefreshNoticesCommand.CanExecute(null));
                Require(selection is not null && model.SelectedNotice?.Id == selection && offset > 300 &&
                    Math.Abs(reader.Offset.Y - offset) < 1,
                    $"{size}: refreshing a long linked notice preserves its reading position", checks);
                await Invoke(closeReading);
                await WaitForNotice(() => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);

                const string draft = "原服务回包丢失后保留的数学作业";
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                Named<TextBox>(window, "LiveAssignmentEditor").Text = draft;
                var scope = model.EditableLiveSelection!.Value.Scope;
                await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => !model.HasLiveJob && model.HasLiveRecovery);
                var pending = model.LiveRecovery!.LiveOperation!;
                var priorWorkspace = new SchoolEntryWorkspace(profile, scope);
                Require(priorWorkspace.Drafts.Single().Body == draft && priorWorkspace.Results.Single().RequestId == pending.RequestId &&
                    pending.State == SchoolEntryState.Pending && entry.Attempts.Single().RequestId == pending.RequestId,
                    $"{size}: a lost publish response leaves a saved draft and the original pending number", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));

                await OpenSchoolSettingsFromTools(window);
                await WaitForNotice(() => model.NoticeConnectionOpen && !window.IsReadingOverlayAnimating);
                var request = Named<Button>(window, "RequestNoticeDisconnect");
                var tools = Named<Button>(window, "DockTools");
                Require(request.IsEffectivelyVisible && request.IsEffectivelyEnabled && !model.DisconnectNoticesCommand.CanExecute(null),
                    $"{size}: school settings require initiating a separate disconnect confirmation", checks);
                await Invoke(request);
                var explanation = Named<TextBlock>(window, "NoticeDisconnectExplanation");
                var cancel = Named<Button>(window, "CancelNoticeDisconnect");
                var confirm = Named<Button>(window, "ConfirmNoticeDisconnect");
                var confirmationText = explanation.GetVisualParent()!.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible).Select(text => text.Text);
                string consequences = string.Join(" ", confirmationText.Prepend(explanation.Text));
                Require(explanation.IsEffectivelyVisible && consequences.Contains("Windows", StringComparison.Ordinal) &&
                    consequences.Contains("登录", StringComparison.Ordinal) && consequences.Contains("演示", StringComparison.Ordinal) &&
                    consequences.Contains("草稿", StringComparison.Ordinal) &&
                    (consequences.Contains("待核实", StringComparison.Ordinal) || consequences.Contains("回执", StringComparison.Ordinal)) &&
                    cancel.IsFocused && saved.SequenceEqual(File.ReadAllBytes(sessionFile)),
                    $"{size}: confirmation shows local consequences, focuses cancel, and keeps credentials", checks);
                await Snapshot(window, output, $"02-confirm-{size}.png");

                await Invoke(cancel);
                await WaitForNotice(() => request.IsEffectivelyVisible && request.IsFocused);
                Require(saved.SequenceEqual(File.ReadAllBytes(sessionFile)) && !model.DisconnectNoticesCommand.CanExecute(null),
                    $"{size}: cancel retains the original login and returns focus to the request", checks);
                await Invoke(request);
                await WaitForNotice(() => cancel.IsFocused);
                await EscapeFrom(cancel);
                await WaitForNotice(() => request.IsFocused);
                Require(saved.SequenceEqual(File.ReadAllBytes(sessionFile)) && !confirm.IsEffectivelyVisible,
                    $"{size}: Escape dismisses only the confirmation without disconnecting", checks);
                await EscapeFrom(request);
                await WaitForNotice(() => !model.NoticeConnectionOpen && !model.NoticeCenterOpen && tools.IsFocused);
                Require(saved.SequenceEqual(File.ReadAllBytes(sessionFile)),
                    $"{size}: Escape from tool settings returns straight to the tool button with login intact", checks);
                await OpenSchoolSettingsFromTools(window);
                await WaitForNotice(() => request.IsEffectivelyVisible);

                await Invoke(request);
                using (File.Open(sessionFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await Invoke(confirm);
                    var feedback = Named<TextBlock>(window, "NoticeConnectionFeedback");
                    Require(confirm.IsEffectivelyVisible && model.NoticeConnectionActive && feedback.IsEffectivelyVisible &&
                        !string.IsNullOrWhiteSpace(feedback.Text) && saved.SequenceEqual(File.ReadAllBytes(sessionFile)),
                        $"{size}: a locked login file reports the failure with confirmation and login intact", checks);
                    await Snapshot(window, output, $"03-delete-failed-{size}.png");
                }

                await Invoke(confirm);
                await WaitForNotice(() => !model.NoticeConnectionOpen && !model.NoticeCenterOpen &&
                    !model.NoticeConnectionActive && model.AllCards.Count == 6 && tools.IsFocused);
                Require(!model.ShowPreparations && model.PreparationCount is null && model.PreparationLabel == "",
                    $"{size}: disconnect removes the previous list without claiming there are zero reminders", checks);
                var workspace = new SchoolEntryWorkspace(profile, scope);
                Require(!File.Exists(sessionFile) && workspace.Drafts.Single().Body == draft &&
                    workspace.Results.Single() is { State: SchoolEntryState.Pending } result && result.RequestId == pending.RequestId &&
                    entry.Attempts.Length == 1 && entry.ReceiptRequests.Length == 0,
                    $"{size}: confirmed disconnect clears this login, returns to demo, preserves the original draft and receipt, and sends nothing", checks);
                Require(window.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    AutomationProperties.GetAutomationId(button) == "BoardConnectSchool" &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.IsEffectivelyVisible && label.Text == "连接学校")),
                    $"{size}: confirmed disconnect restores the labelled Connect School action on the board", checks);

                await Invoke(Named<Button>(window, "DockNotices"));
                var connect = Named<Button>(window, "OpenNoticeConnection");
                Require(connect.IsEffectivelyVisible && !Visible(window, "RequestNoticeDisconnect"),
                    $"{size}: the disconnected reader offers the school connection again", checks);
                await Invoke(connect);
                await WaitForNotice(() => model.NoticeConnectionOpen && !window.IsReadingOverlayAnimating);
                await Invoke(Named<Button>(window, "CloseNoticeConnection"));
                await WaitForNotice(() => model.NoticeCenterOpen && !model.NoticeConnectionOpen && connect.IsFocused);
                await Snapshot(window, output, $"04-demo-notices-{size}.png");
                Require(GetForegroundWindow() != window.TryGetPlatformHandle()?.Handle,
                    $"{size}: the cloaked window remains outside the foreground after the workflow", checks);
            }
            catch (Exception error)
            {
                failures.Add(size, error.ToString());
                Console.Error.WriteLine(size + " " + error);
            }
            finally { opened?.Close(); }
        }

        async Task RunRetainedProfile(bool corrupted, SchoolScreenSession? session = null)
        {
            string id = corrupted ? "unreadable-profile" : session is null ? "revoked-profile" :
                session.BindingId.Length == 0 ? "missing-binding" : "missing-school";
            MainWindow? opened = null;
            try
            {
                string profile = Path.Combine(output, $"profile-{id}-{Guid.NewGuid():N}");
                string sessionFile = Path.Combine(profile, "notice-screen.dpapi");
                if (corrupted)
                {
                    Directory.CreateDirectory(profile);
                    File.WriteAllBytes(sessionFile, [1, 2, 3]);
                }
                else
                {
                    new SchoolNoticeProfile(profile).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original", session));
                }

                var feed = new EntryReceiptFeed();
                using var http = new HttpClient(feed);
                (var window, var model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
                opened = window;
                await Invoke(Named<Button>(window, "DockNotices"));
                var connect = Named<Button>(window, "OpenNoticeConnection");
                Require(connect.IsEffectivelyVisible && !model.NoticeConnectionActive && model.ShowSchoolNoticeBoard,
                    $"{id}: the notice center offers a way to reconnect", checks);
                await Invoke(connect);
                await Invoke(Named<Button>(window, "RequestNoticeDisconnect"));
                await Invoke(Named<Button>(window, "CancelNoticeDisconnect"));
                Require(File.Exists(sessionFile) && model.ShowSchoolNoticeBoard,
                    $"{id}: cancelling leaves the old local state intact", checks);
                await Invoke(Named<Button>(window, "RequestNoticeDisconnect"));
                await Invoke(Named<Button>(window, "ConfirmNoticeDisconnect"));
                await WaitForNotice(() => !model.NoticeConnectionOpen && !model.NoticeCenterOpen && model.AllCards.Count == 6);
                Require(!File.Exists(sessionFile) && feed.SessionReads == 0 && feed.Attempts.Length == 0,
                    $"{id}: explicit confirmation clears the old local state and restores demo without a server request", checks);
            }
            catch (Exception error)
            {
                failures.Add(id, error.ToString());
                Console.Error.WriteLine(id + " " + error);
            }
            finally { opened?.Close(); }
        }

        static bool Visible(Window window, string id) =>
            window.GetVisualDescendants().OfType<Control>().Any(control =>
                control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == id);

        static async Task EscapeFrom(InputElement target)
        {
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await WaitForLayout();
        }
    }

    private static async Task OpenSchoolSettingsFromTools(Window window)
    {
        var tools = Named<Button>(window, "DockTools");
        var flyout = (Flyout)tools.Flyout!;
        flyout.ShowAt(tools);
        await WaitForLayout();
        var panel = (Control)flyout.Content!;
        var item = panel.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == "DockSchoolConnection");
        await Invoke(item);
    }

    private sealed class DisconnectFixtureFeed(EntryReceiptFeed entry, NoticeReadingFeed notices) : DelegatingHandler(entry)
    {
        private readonly HttpMessageInvoker _notices = new(notices, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri?.AbsolutePath == "/api/v2/classroom-screens/feed"
                ? _notices.SendAsync(request, cancellationToken)
                : base.SendAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing) _notices.Dispose();
            base.Dispose(disposing);
        }
    }
}
