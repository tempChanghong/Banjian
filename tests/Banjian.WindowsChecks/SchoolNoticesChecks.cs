using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed record NoticeFixture(string Origin, string Cert, string SchoolCode, string LoginCode, string Pin,
        string Control, string BrowserLoginCode, DateOnly Today);

    private static int CheckSchoolNotices(string output, string fixturePath)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var fixture = JsonSerializer.Deserialize<NoticeFixture>(File.ReadAllText(fixturePath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var origin = new Uri(fixture.Origin);
        if (origin.Scheme != Uri.UriSchemeHttps || !IPAddress.TryParse(origin.Host, out IPAddress? ip) ||
            ip.GetAddressBytes() is not [var first, var second, _, _] ||
            !(origin.IsLoopback || first == 10 || first == 172 && second is >= 16 and <= 31 || first == 192 && second == 168))
            throw new InvalidOperationException("Use the isolated HTTPS fixture.");
        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(Path.GetFullPath(fixture.Cert, Path.GetDirectoryName(Path.GetFullPath(fixturePath))!)));
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, peer, _, _) =>
                request.RequestUri?.GetLeftPart(UriPartial.Authority) == origin.GetLeftPart(UriPartial.Authority) && peer is not null && peer.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span)
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10), BaseAddress = origin };
        var notices = new SchoolNoticeClient(http);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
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
                var live = await Open(profile, 1280, 720, BoardPresentation.Spread, notices);
                window = live.Window;
                BoardViewModel model = live.Model;
                await Invoke(Named<Button>(window, "DockNotices"));
                await Invoke(Named<Button>(window, "OpenNoticeConnection"));
                Require(Named<Button>(window, "ConnectNotices").Classes.Contains("primary") &&
                    Named<TextBox>(window, "NoticePin").PasswordChar != default &&
                    Named<TextBox>(window, "NoticePin").Bounds.Height >= 44,
                    "The connection panel has one clear primary action and keeps the PIN masked at touch size", checks);
                Named<TextBox>(window, "NoticeServer").Text = fixture.Origin;
                Named<TextBox>(window, "NoticeSchoolCode").Text = fixture.SchoolCode;
                Named<TextBox>(window, "NoticeLoginCode").Text = fixture.BrowserLoginCode;
                Named<TextBox>(window, "NoticePin").Text = fixture.Pin;
                await Invoke(Named<Button>(window, "ConnectNotices"));
                await WaitForNotice(() => model.NoticeConnectionFeedback.Contains("已有绑定", StringComparison.Ordinal));
                Require(!model.NoticeConnectionActive && (await Control("stats")).GetProperty("browserBindingIntact").GetBoolean(),
                    "Existing browser binding and credential remain untouched", checks);

                Named<TextBox>(window, "NoticeLoginCode").Text = fixture.LoginCode;
                Named<TextBox>(window, "NoticePin").Text = fixture.Pin;
                await Invoke(Named<Button>(window, "ConnectNotices"));
                await WaitForNotice(() => model.Notices.Count == 2 && model.AllCards.Count == 2);
                Require(model.NoticeConnectionActive && model.ClassName == "高二 4 班" && !model.OpenEntryCommand.CanExecute(null) &&
                    model.AllCards.Select(card => card.Title).ToHashSet().SetEquals(["行政班数学", "走班物理长作业"]),
                    "Authenticated live screen never mixes demo homework into the school view", checks);
                Require((await Control("stats")).GetProperty("feedGets").GetInt32() >= 1 &&
                    model.Notices.Select(n => n.Scope).ToHashSet().SetEquals(["高二 4 班", "物理走班 A 组"]),
                    "Real school feed includes only the current class and applicable course-group notices", checks);
                Require(model.Notices[0].Title.Contains("交周练", StringComparison.Ordinal) &&
                    Named<TextBlock>(window, "NoticeBody").Text?.Contains("\n\n课代表", StringComparison.Ordinal) == true,
                    "Normal notification center shows publisher text verbatim", checks);
                Require(Named<Button>(window, "RefreshNotices").Classes.Contains("quiet") &&
                    !window.GetVisualDescendants().OfType<Button>().Any(button =>
                        button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "OpenNoticeConnection"),
                    "Linked notification reading keeps refresh and moves school setup to the board tools", checks);
                AssertCurrentNotice(window, model.SelectedNotice, checks);
                var otherNotice = Named<ItemsControl>(window, "NoticeList").GetVisualDescendants().OfType<Button>()
                    .Single(row => row.CommandParameter is SchoolNotice item && item.Id != model.SelectedNotice?.Id);
                await Invoke(otherNotice);
                AssertCurrentNotice(window, model.SelectedNotice, checks);
                Require(Named<TextBlock>(window, "NoticeBody").Text == ((SchoolNotice)otherNotice.CommandParameter!).Content,
                    "Selecting another notice updates the selection and the original body together", checks);
                await Snapshot(window, output, "01-notice-center-wide.png");
                await Invoke(Named<Button>(window, "CloseNotices"));
                var math = model.AllCards.Single(card => card.Subject == "数学");
                var physics = model.AllCards.Single(card => card.Subject == "物理");
                Require(math.Optional == "选做第 9 题。" && math.Bring == "直尺" && math.BringDate.Length > 0 &&
                    math.Submission == "交到讲台。" && math.Deadline.Length > 0 && physics.Group == "物理走班 A 组",
                    "Current class and course group carry original metadata and deadlines", checks);
                await AssertCanvas(window, checks);
                windowSizes.Add(WindowSize(window));
                await Snapshot(window, output, "02-notice-board-wide.png");
                var next = Named<Button>(window, "BoardNextDate");
                var previous = Named<Button>(window, "BoardPreviousDate");
                var today = Named<Button>(window, "BoardToday");
                await Invoke(previous);
                await WaitForNotice(() => model.AllCards is [{ Title: "前一日数学" }]);
                Require(model.BoardDockDate == $"{fixture.Today.AddDays(-1).Month}/{fixture.Today.AddDays(-1).Day}" &&
                    model.Notices.Count == 2 && model.BoardDockTodayLabel == "回到今天" && !model.BoardDateIsToday,
                    "Previous date shows its own work and a return-to-today action; notices remain current", checks);
                await Snapshot(window, output, "05-previous-date.png");
                await Invoke(today);
                await WaitForNotice(() => model.AllCards.Count == 2);
                await Invoke(next);
                await WaitForNotice(() => model.AllCards.Count == 0 && model.NoticeStatus.Length == 0);
                Require(model.BoardEmptyText == "这一天还没有作业" && model.Notices.Count == 2,
                    "An empty date stays empty without removing active notices", checks);
                await Invoke(today);
                await WaitForNotice(() => model.AllCards.Count == 2);
                await Control("delay-previous");
                await Invoke(previous);
                await WaitForNotice(async () => (await Control("stats")).GetProperty("delayedPrevious").GetInt32() == 1);
                await Invoke(today);
                await WaitForNotice(() => model.AllCards.Count == 2);
                await Task.Delay(1600);
                Require(model.AllCards.Select(card => card.Title).ToHashSet().SetEquals(["行政班数学", "走班物理长作业"]),
                    "A delayed prior-date response cannot replace today's board", checks);

                await Control("new");
                await WaitForNotice(() => model.Notices.Count == 3, timeoutSeconds: 24);
                Require(model.Notices[0].Priority == "URGENT" && model.NoticeTitle.StartsWith("紧急", StringComparison.Ordinal),
                    "A new teacher publication appears automatically and rises to the dedicated notice strip", checks);

                window.Close();
                live = await Open(profile, 840, 600, BoardPresentation.Ledger, notices);
                window = live.Window;
                model = live.Model;
                await WaitForNotice(() => model.Notices.Count == 3);
                Require(model.NoticeConnectionActive && File.Exists(Path.Combine(profile, "notice-screen.dpapi")),
                    "The other board layout reopens using the original Windows-user-protected session", checks);
                await AssertCanvas(window, checks);
                windowSizes.Add(WindowSize(window));
                var longCard = window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.CommandParameter is BoardCard { Subject: "物理" });
                await Invoke(longCard);
                Require(model.Detail?.Body.EndsWith("物理作业原文结尾。", StringComparison.Ordinal) == true,
                    "Narrow board opens the full original long assignment in the same window", checks);
                await Snapshot(window, output, "06-long-homework.png");
                model.Back();
                await WaitForLayout();
                await Snapshot(window, output, "03-notice-board-narrow.png");
                await Invoke(Named<Button>(window, "DockNotices"));
                Require(Named<TextBlock>(window, "NoticeBody").Text?.EndsWith("走读生从南门离校。", StringComparison.Ordinal) == true,
                    "Narrow notification center retains the urgent notice's last sentence", checks);
                AssertCurrentNotice(window, model.SelectedNotice, checks);
                await Snapshot(window, output, "04-notice-center-narrow.png");
                model.Back();
                await WaitForLayout();
                var noticeStrip = window.GetVisualDescendants().OfType<NoticeStrip>().Single(strip => strip.IsEffectivelyVisible);
                var noticeButton = noticeStrip.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.CommandParameter is SchoolNotice notice &&
                    notice.Title.Contains("交周练", StringComparison.Ordinal));
                await Invoke(noticeButton);
                Require(Named<TextBlock>(window, "NoticeBody").Text?.EndsWith("通知原文结尾。", StringComparison.Ordinal) == true,
                    "Narrow notice reader preserves the full long notice including its last sentence", checks);
                AssertCurrentNotice(window, model.SelectedNotice, checks);
                await Snapshot(window, output, "07-long-notice.png");

                await Control("offline");
                await Invoke(Named<Button>(window, "RefreshNotices"));
                await WaitForNotice(() => model.NoticeStatus.Contains("上次同步", StringComparison.Ordinal));
                Require(model.Notices.Count == 3 && model.AllCards.Count == 2,
                    "Unavailable service marks the last successful snapshot for the same date", checks);
                model.Back();
                await WaitForLayout();
                await Snapshot(window, output, "08-offline-today.png");
                await Invoke(Named<Button>(window, "BoardPreviousDate"));
                await WaitForNotice(() => model.NoticeStatus.Contains("上次同步", StringComparison.Ordinal));
                Require(model.AllCards.Count == 0 && model.BoardEmptyText == "尚未取得这一天的作业",
                    "Offline date change does not put cached assignments on the wrong date", checks);
                await Snapshot(window, output, "09-offline-other-date.png");
                await Control("online");
                await Control("withdraw");
                await Invoke(Named<Button>(window, "BoardToday"));
                await WaitForNotice(() => model.AllCards.Count == 2 && model.Notices.Count == 2 && model.NoticeStatus.Length == 0);
                Require(model.SelectedNotice?.Title != "教务处临时提醒",
                    "Reconnect restores today's assignments and drops the withdrawn notice", checks);
                await Invoke(Named<Button>(window, "DockNotices"));
                await Invoke(Named<Button>(window, "RefreshNotices"));
                await WaitForNotice(() => model.Notices.Count == 2 && model.NoticeStatus.Length == 0);
                Require(model.SelectedNotice?.Title != "教务处临时提醒", "Reconnect removes withdrawn notice and closes its stale original selection", checks);

                AssertCurrentNotice(window, model.SelectedNotice, checks);

                await Control("ephemeral");
                await Invoke(Named<Button>(window, "RefreshNotices"));
                await WaitForNotice(() => model.Notices.Any(n => n.Title == "即将到期的通知"));
                await Control("offline");
                await Invoke(Named<Button>(window, "RefreshNotices"));
                await WaitForNotice(() => model.NoticeStatus.Contains("上次同步", StringComparison.Ordinal));
                await WaitForNotice(() => model.Notices.All(n => n.Title != "即将到期的通知"), timeoutSeconds: 11);
                Require(model.Notices.Count == 2, "A previously visible notice expires locally even while the service is unavailable", checks);
                await Control("online");

                await Control("revoke");
                await Invoke(Named<Button>(window, "RefreshNotices"));
                await WaitForNotice(() => !model.NoticeConnectionActive && model.Notices.Count == 0);
                Require(model.SelectedNotice is null && model.AllCards.Count == 0 && !model.ShowEntryAction && new SchoolNoticeProfile(profile).Load()?.Session is null,
                    "Revocation clears live content and stored credential without opening local entry", checks);
                window.Close();
                live = await Open(profile, 840, 600, BoardPresentation.Ledger, notices);
                window = live.Window;
                Require(!live.Model.NoticeConnectionActive && live.Model.Notices.Count == 0 && live.Model.AllCards.Count == 0 &&
                    !live.Model.ShowEntryAction && live.Model.NoticeStatus.Contains("重新连接", StringComparison.Ordinal),
                    "Reopening a revoked classroom screen requests reconnection without falling back to demo homework", checks);
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", checks, error, os = Environment.OSVersion.VersionString,
                    windowSizes
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task<JsonElement> Control(string operation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/__fixture/" + operation);
            request.Headers.Add("X-Fixture-Key", fixture.Control);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static void AssertCurrentNotice(Window window, SchoolNotice? selected, List<string> checks)
    {
        var rows = Named<ItemsControl>(window, "NoticeList").GetVisualDescendants().OfType<Button>()
            .Where(row => row.CommandParameter is SchoolNotice).ToArray();
        var marked = rows.Where(row => row.Classes.Contains("current-notice")).ToArray();
        Require(selected is not null && marked.Length == 1 &&
            ((SchoolNotice)marked[0].CommandParameter!).Id == selected.Id &&
            AutomationProperties.GetItemStatus(marked[0]) == "当前通知" &&
            rows.Except(marked).All(row => string.IsNullOrEmpty(AutomationProperties.GetItemStatus(row))),
            "Only the notice being read has a visual and accessible current marker", checks);
    }

    private static async Task AssertCanvas(MainWindow window, List<string> checks)
    {
        await WaitForNotice(() => window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>()
            .Any(board => board.IsEffectivelyVisible && board.Bounds.Height > 0));
        var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single(board => board.IsEffectivelyVisible);
        LayoutReplay layout = board.CaptureLayoutReplay();
        Require(layout.Pages.Length == 1 && layout.Pages[0].Slots.Length == 2 &&
            layout.Pages[0].Slots.Count(slot => slot.Preview) == 1 &&
            window.GetVisualDescendants().OfType<NoticeStrip>().Any(strip => strip.IsEffectivelyVisible && strip.Bounds.Height is > 0 and <= 54 &&
                strip.Bounds.Height < board.Bounds.Height),
            "Joined canvas visibly shows both subjects and a bounded notice band on the same page", checks);
    }

    private static async Task WaitForNotice(Func<Task<bool>> ready)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(4);
        while (!(await ready()))
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Delayed fixture request did not start.");
            await Task.Delay(50);
        }
    }

    private static async Task WaitForNotice(Func<bool> ready, int timeoutSeconds = 8)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(100);
        if (!ready()) throw new TimeoutException("School notice did not reach the expected state.");
        await WaitForLayout();
    }
}
