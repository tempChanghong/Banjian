using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    internal static int RunBoardReadingAnchor(string output, Func<AppBuilder, AppBuilder>? configure = null)
    {
        output = Path.GetFullPath(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        new SchoolNoticeProfile(profile).Save(new("https://127.0.0.1/", "SAMPLE", "DISPLAY",
            new("isolated-anchor", "anchor-binding-1", "anchor-school", "分页阅读 A 班")));
        var builder = AppBuilder.Configure(() => new App { Profile = profile });
        if (configure is null) builder.UsePlatformDetect().SetupWithoutStarting();
        else configure(builder).SetupWithoutStarting();

        using var stop = new CancellationTokenSource();
        using var feed = new ReadingAnchorFeed();
        using var http = new HttpClient(feed, disposeHandler: false);
        var checks = new List<string>();
        string? error = null;
        Window? window = null;
        object? size = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var (board, model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http),
                    startReplay: true);
                window = board;
                if (configure is null)
                    Require(window.TryGetPlatformHandle() is { Handle: not 0 }, "Live Win32 board window", checks);
                size = WindowSize(window);
                await WaitForNotice(() => model.AllCards.Count == 18);
                await Invoke(Named<Button>(window, "BoardModeDistance"));
                var next = Named<Button>(window, "NextBoardPage");
                var previous = Named<Button>(window, "PreviousBoardPage");
                Require(next.IsEnabled && !previous.IsEnabled, "The school board has a distinct second reading page", checks);
                string[] oldFirst = VisibleIds();
                await Invoke(next);
                string anchor = VisibleIds()[0];
                if (configure is null) await Snapshot(window, output, "01-reading-original-page.png");

                feed.Remove(oldFirst);
                await Refresh(18 - oldFirst.Length);
                Require(VisibleIds().Contains(anchor, StringComparer.Ordinal) && !previous.IsEnabled,
                    "Same-date refresh follows the visible assignment onto the preceding page", checks);
                if (configure is null) await Snapshot(window, output, "02-reading-same-number.png");

                string[] leading = VisibleIds();
                await Invoke(next);
                string[] selected = VisibleIds();
                int selectedIndex = Array.FindIndex(model.AllCards.ToArray(), card => card.SubjectId == selected[0]);
                string survivor = model.AllCards[selectedIndex + 1].SubjectId;
                var focused = CardButtons(window).First();
                Require(focused.Focus() && ReferenceEquals(window.FocusManager?.GetFocusedElement(), focused),
                    "The original assignment accepts keyboard focus before deletion", checks);
                feed.Remove([.. leading, selected[0]]);
                await Refresh(18 - oldFirst.Length - leading.Length - 1);
                Require(VisibleIds().Contains(survivor, StringComparer.Ordinal) && !previous.IsEnabled,
                    "When the selected assignment disappears, its nearest surviving neighbor stays visible", checks);
                Require(window.FocusManager?.GetFocusedElement() is Button { CommandParameter: BoardCard item } &&
                    item.SubjectId == survivor,
                    "Keyboard focus transfers to the nearest surviving assignment", checks);

                await Invoke(next);
                string originalDate = model.BoardDateText;
                string datePrefix = model.AllCards[0].Title;
                model.NextBoardDateCommand.Execute(null);
                await WaitForNotice(() => model.BoardDateText != originalDate && model.AllCards.Count > 0 &&
                    model.AllCards[0].Title != datePrefix);
                await WaitForLayout();
                Require(!previous.IsEnabled && VisibleIds()[0] == model.AllCards[0].SubjectId,
                    "Changing days begins on page one even when a fixture reuses the same assignment IDs", checks);

                model.TodayBoardDateCommand.Execute(null);
                await WaitForNotice(() => model.BoardDateText == originalDate && model.AllCards.Count > 0 &&
                    model.AllCards[0].Title == datePrefix);
                await WaitForLayout();
                await Invoke(next);
                model.OpenNoticesCommand.Execute(null);
                model.OpenNoticeConnectionCommand.Execute(null);
                model.NoticeServer = "https://127.0.0.1/";
                model.NoticeSchoolCode = "SAMPLE";
                model.NoticeLoginCode = "DISPLAY-B";
                model.NoticePin = "2468";
                model.ConnectNoticesCommand.Execute(null);
                await WaitForNotice(() => model.ClassName == "分页阅读 B 班" && model.AllCards.Count > 0);
                model.CloseNoticesCommand.Execute(null);
                await WaitForLayout();
                Require(model.BoardDateText == originalDate && !previous.IsEnabled && VisibleIds()[0] == model.AllCards[0].SubjectId,
                    "Rebinding on the original day starts page one for the new classroom", checks);
                if (configure is null) await Snapshot(window, output, "03-reading-new-class.png");

                var firstPage = VisibleIds();
                await Invoke(CardButtons(window).First());
                await WaitForNotice(() => model.HasDetail && !board.IsReadingOverlayAnimating);
                for (int i = 0; i < firstPage.Length && model.Detail is { } detail && firstPage.Contains(detail.RecordId) && model.CanReadNext; i++)
                    model.MoveReader(1);
                string target = model.Detail!.RecordId;
                Require(!firstPage.Contains(target), "The reader can advance beyond the first board page", checks);
                await Invoke(Named<Button>(window, "ReturnFromAssignmentDetail"));
                await WaitForNotice(() => !board.IsReadingOverlayAnimating);
                await WaitForLayout();
                Require(previous.IsEnabled && CardButtons(window).Any(button => button.IsFocused &&
                        button.CommandParameter is BoardCard card && card.RecordId == target),
                    "Closing a reader after a page boundary reveals and focuses the last publication read", checks);

                string[] VisibleIds() => CardButtons(board).Select(button => ((BoardCard)button.CommandParameter!).SubjectId).ToArray();

                async Task Refresh(int count)
                {
                    await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                    model.RefreshNoticesCommand.Execute(null);
                    await WaitForNotice(() => model.AllCards.Count == count);
                    await WaitForLayout();
                }
            }
            catch (Exception failed) { error = failed.ToString(); }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", size, checks, error,
                    platform = configure is null ? "Win32" : "Avalonia Headless / Skia"
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        if (error is not null) Console.Error.WriteLine(error);
        return error is null ? 0 : 1;
    }

    private sealed class ReadingAnchorFeed(int cardCount = 18) : HttpMessageHandler
    {
        private int[] _items = Enumerable.Range(1, cardCount).ToArray();

        public void Remove(IEnumerable<string> ids)
        {
            var removed = ids.ToHashSet(StringComparer.Ordinal);
            _items = _items.Where(number => !removed.Contains(Id(number))).ToArray();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.IsLoopback != true) throw new InvalidOperationException("Unexpected fixture address.");
            if (request.RequestUri.AbsolutePath == "/api/v2/classroom-screens/login")
                return Success(new { token = "isolated-anchor-b", binding = new { id = "anchor-binding-2",
                    schoolId = "anchor-school", administrativeClass = new { name = "分页阅读 B 班" } } });
            if (request.RequestUri.AbsolutePath != "/api/v2/classroom-screens/feed")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                { Content = JsonContent.Create(new { success = false, code = "NOT_FOUND" }) });

            string date = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["boardDate"] ??
                throw new InvalidOperationException("Missing fixture board date.");
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var items = _items.Select(number => new
            {
                id = Id(number), type = "ASSIGNMENT", status = "PUBLISHED", boardDate = date,
                subject = new { id = "same-course", name = "同科多份作业" },
                title = $"第 {number:00} 份作业 · {date}",
                content = string.Join("\n\n", Enumerable.Repeat(
                    "写出解题过程并圈出关键条件。核对练习册本章例题，按顺序对照原题，完成后补上一句理由。", 3)),
                publishAt = now.AddMinutes(number - Math.Max(25, cardCount + 7)),
                targets = new[] { new { workspaceId = "scope", workspace = new { type = "ADMIN_CLASS", name = "样例班" } } }
            });
            return Success(new { boardDate = date, generatedAt = now, workspaceIds = new[] { "scope" }, nextAfterId = (string?)null, items });
        }

        private static string Id(int number) => $"card-{number:00}";
        private static Task<HttpResponseMessage> Success<T>(T data) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = JsonContent.Create(new { success = true, data }) });
    }
}
