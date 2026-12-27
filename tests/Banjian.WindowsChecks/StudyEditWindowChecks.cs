using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckStudyEditWindow(string output)
    {
        Directory.CreateDirectory(output);
        string root = Path.GetFullPath(Path.Combine(output, Guid.NewGuid().ToString("N")));
        AppBuilder.Configure(() => new App { Profile = root }).UsePlatformDetect().SetupWithoutStarting();
        var checks = new List<string>();
        using var stop = new CancellationTokenSource();
        bool passed = false;
        var feed = new EntryReceiptFeed { LosePostResponse = false, ShowPublishedAssignments = true };
        using var http = new HttpClient(feed);
        var client = new SchoolNoticeClient(http);
        new SchoolNoticeProfile(root).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
            new("token-original", "original", "school", "原试验屏")));
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var date = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date);
                var frame = new StudyEditFrame(Guid.NewGuid(), 0, 0, 960, 600, date);
                byte[] data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(frame, JsonSerializerOptions.Web) + "\n");
                using var parent = new CompanionFrameStream(data);
                var session = await StudyEditSession.ReadAsync(parent, CancellationToken.None);
                var model = new BoardViewModel(root, client, null, TimeProvider.System,
                    startup: new StartupSchoolContext(StartupLoginPolicy.Auto), studyDate: date);
                var window = new MainWindow { DataContext = model };
                Require(window.ConfigureForStudyEdit(session), "Controlled placement fits the test display", checks);
                window.MinWidth = 420;
                window.MinHeight = 280;
                window.Width = 420;
                window.Height = 280;
                if (CloakWindows) CloakBeforeShow(window);
                window.Show();
                await WaitForNotice(() => model.LiveSubjects.Count == 2 && model.RefreshNoticesCommand.CanExecute(null));
                await Snapshot(window, output, "board.png");
                var back = Named<Button>(window, "StudyEditReturn");
                var entry = Named<Button>(window, "OpenEntry");
                var low = Named<Button>(window, "StudyDockReturn");
                Require(InView(window, low) && BoundsIn(low, window).Right <= BoundsIn(entry, window).Left &&
                    BoundsIn(low, window).Bottom >= window.ClientSize.Height - 10,
                    "Empty controlled board keeps Return at the lower right, next to entry", checks);
                await Invoke(Named<Button>(window, "RecallDock"));
                Require(model.DockLeft && InView(window, low) && BoundsIn(low, window).Left >= BoundsIn(entry, window).Right &&
                    BoundsIn(low, window).Right < window.ClientSize.Width / 2,
                    "Return moves to the left with entry without reversing its caption", checks);
                await Snapshot(window, output, "board-left.png");
                Require(InView(window, back) && InView(window, entry) && !window.CanMinimize && !window.ShowInTaskbar &&
                    !Named<Button>(window, "WindowMinimize").IsEffectivelyVisible && model.BoardDateContext.Contains("自习指定"),
                    "420 × 280 retains a return route and entry on the assigned school date", checks);
                window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F11 });
                Require(window.WindowState == WindowState.Normal, "F11 cannot detach an owned window", checks);
                await Invoke(entry);
                await Snapshot(window, output, "entry.png");
                await Invoke(SubjectButton(window, "数学"));
                const string body = "整理课堂笔记，完成第 8 题。";
                Named<TextBox>(window, "LiveAssignmentEditor").Text = body;
                await Snapshot(window, output, "draft.png");
                Require(InView(window, back) && model.LiveComposerCompact, "Compact editing preserves the study exit", checks);
                Require(model.FlushDrafts(), "The initial controlled draft is stored", checks);
                string draftFile = Directory.GetFiles(Path.Combine(root, "school-homework"), "*.json")
                    .Single(file => !Path.GetFileName(file).StartsWith("targets-", StringComparison.Ordinal));
                using (File.Open(draftFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    model.EditorText = body + "未保存";
                    model.BringText = "记录本";
                    Named<TextBox>(window, "LiveAssignmentEditor").Focus();
                    await SimulateInputPane(window, new Rect(0, 140, window.ClientSize.Width, window.ClientSize.Height - 140));
                    await Invoke(Named<Button>(window, "LiveCloseEditor"));
                    Require(model.HasLiveDraftStorageError && model.EntryOpen && window.IsVisible &&
                        model.EditorText == body + "未保存", "A blocked draft write prevents collapse and keeps the editor", checks);
                    await Snapshot(window, output, "keyboard-errors.png");
                    var targetText = Named<TextBlock>(window, "LiveDestination");
                    Require(model.NarrowKeyboardFooter && !model.ShowLiveFooterStatus &&
                        targetText.TextLayout.TextLines.Count == 2 && Text(targetText).Contains("试验班") &&
                        !targetText.TextLayout.TextLines.Any(line => line.HasCollapsed) &&
                        KeyboardActionsFit(window, 140),
                        "The 420 DIP keyboard strip keeps the class and independent actions visible", checks);
                    await SimulateInputPane(window, null);
                }
                model.BringText = "";
                model.EditorText = body;

                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await WaitForLayout();
                Require(window.IsVisible && !model.EntryOpen && InView(window, low) && InView(window, entry),
                    "Collapsing a draft keeps the low return on the narrow board", checks);
                await Snapshot(window, output, "draft-collapsed.png");
                await Invoke(entry);
                Require(model.EditorText == body, "Collapsing and resuming a draft keeps the typed homework", checks);
                window.Width = 600;
                window.Height = 420;
                await Snapshot(window, output, "expanded.png");
                feed.ReleasePost = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => feed.Attempts.Length == 1);
                Require(model.HasLiveJob && window.IsVisible, "A pending save does not return to study", checks);
                feed.ReleasePost.SetResult();
                await WaitForNotice(() => !model.HasLiveJob && model.AllCards.Any(c => c.Body == body));
                Require(feed.Attempts.Length == 1 && feed.LastFeedDate == date.ToString("yyyy-MM-dd"),
                    "One submission refreshes the correct school board", checks);
                if (model.EntryOpen) model.Back();
                await WaitForLayout();
                // A lost response must survive a normal, voluntary return to study.
                feed.LosePostResponse = true;
                await Invoke(entry);
                if (!model.ShowLiveSubjectPicker) await Invoke(Named<Button>(window, "LiveSwitchDestination"));
                await Invoke(SubjectButton(window, "语文"));
                model.EditorText = "背诵课文";
                await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => !model.HasLiveJob && model.RecoveryItems.Any(item => item.IsPending));
                var pending = model.RecoveryItems.Single(item => item.IsPending);
                if (model.EntryOpen) await Invoke(Named<Button>(window, "LiveCloseEditor"));
                window.Width = 420;
                window.Height = 280;
                await WaitForLayout();
                Require(InView(window, low) && InView(window, Named<Button>(window, "OpenBoardRecovery")) &&
                    InView(window, entry), "A pending receipt keeps both recovery and return reachable at 420 DIP", checks);
                await Snapshot(window, output, "pending.png");
                await Invoke(low);
                Require(new SchoolEntryWorkspace(root, pending.Scope).Results.Any(result =>
                    result.RequestId == pending.RequestId && result.State == SchoolEntryState.Pending) &&
                    feed.Attempts.Length == 2, "Return keeps the original pending request without replaying it", checks);
                Require(!window.IsVisible, "Return to study closes the controlled window", checks);

                using var loginParent = new CompanionFrameStream(data);
                var login = new MainWindow { DataContext = new BoardViewModel(root + "-login", client, null, TimeProvider.System,
                    startup: new StartupSchoolContext(StartupLoginPolicy.Auto), studyDate: date) };
                if (!login.ConfigureForStudyEdit(await StudyEditSession.ReadAsync(loginParent, CancellationToken.None)))
                    throw new InvalidOperationException("Cannot position sign-in.");
                login.Width = login.MinWidth = 420;
                login.Height = login.MinHeight = 280;
                if (CloakWindows) CloakBeforeShow(login);
                login.Show();
                await Snapshot(login, output, "login.png");
                Require(InView(login, Named<Button>(login, "StudyEditReturn")), "Login cannot cover the return route", checks);
                await Invoke(Named<Button>(login, "StartupEnterDemoButton"));
                var demo = (BoardViewModel)login.DataContext!;
                await Snapshot(login, output, "local.png");
                Require(demo.ShowLocalBoard && demo.BoardDockTodayLabel == "示例日" &&
                    InView(login, Named<Button>(login, "StudyEditReturn")),
                    "The offline sample date is not presented as school today", checks);
                loginParent.Dispose();
                await WaitForNotice(() => !login.IsVisible);

                var desktopModel = new BoardViewModel(root, client, null, TimeProvider.System,
                    startup: new StartupSchoolContext(StartupLoginPolicy.Auto));
                var desktop = new MainWindow { DataContext = desktopModel, Width = 840, Height = 600 };
                Require(desktop.ShowInTaskbar && desktop.CanMinimize && desktop.CanResize,
                    "The desktop has a taskbar entry before test cloaking", checks);
                if (CloakWindows) CloakBeforeShow(desktop);
                desktop.Show();
                await WaitForNotice(() => desktopModel.AllCards.Any(c => c.Body == body));
                Require(!desktopModel.IsStudyEdit && !desktop.GetVisualDescendants().OfType<Button>()
                    .Any(button => button.Name == "StudyDockReturn" && button.IsEffectivelyVisible) &&
                    Named<Button>(desktop, "WindowMinimize").IsEffectivelyVisible,
                    "Independent desktop opens the posted homework with normal window controls", checks);
                desktop.Close();
                passed = true;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { stop.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return passed ? 0 : 1;

        static bool InView(Window window, Button button)
        {
            var bounds = BoundsIn(button, window);
            return button.IsEffectivelyVisible && bounds.X >= 0 && bounds.Y >= 0 && bounds.Height >= 43 &&
                bounds.Right <= window.ClientSize.Width + 1 && bounds.Bottom <= window.ClientSize.Height + 1;
        }
    }
}
