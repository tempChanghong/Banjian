using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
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
                window.Width = 600;
                window.Height = 420;
                await Snapshot(window, output, "expanded.png");
                await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => !model.HasLiveJob && model.AllCards.Any(c => c.Body == body));
                Require(feed.Attempts.Length == 1 && feed.LastFeedDate == date.ToString("yyyy-MM-dd"),
                    "One submission refreshes the correct school board", checks);
                if (model.EntryOpen) model.Back();
                await WaitForLayout();
                await Invoke(back);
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
                Require(!desktopModel.IsStudyEdit && Named<Button>(desktop, "WindowMinimize").IsEffectivelyVisible,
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
