using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckNoticeReadingInteraction(string output)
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
                await RunScenario("BKV-06", CheckReadingPosition);
                await RunScenario("BKV-07", CheckKeyboardReading);
                await RunScenario("BKV-09", CheckRefreshFocus);
                await RunScenario("reader-expiry", CheckReaderExpiry);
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

        async Task RunScenario(string id, Func<MainWindow, BoardViewModel, NoticeReadingFeed, Task> scenario)
        {
            MainWindow? window = null;
            try
            {
                string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
                new SchoolNoticeProfile(profile).Save(new("https://127.0.0.1/", "SYNTHETIC", "display",
                    new("notice-reader-fixture", "reader-binding", "reader-school", "高二 4 班")));
                using var feed = new NoticeReadingFeed();
                using var http = new HttpClient(feed, disposeHandler: false);
                (window, var model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
                windows.Add(id, WindowSize(window));
                await WaitForNotice(() => model.Notices.Count == 2);
                await scenario(window, model, feed);
            }
            catch (Exception failure)
            {
                failures.Add(id, failure.ToString());
                Console.Error.WriteLine(id + " " + failure);
            }
            finally { window?.Close(); }
        }

        async Task CheckReadingPosition(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            await OpenFromDock(window);
            Require(model.SelectedNotice?.Id == "a", "The two long notices are sorted predictably", checks);
            var (body, reader) = GetReader(window);
            Require(reader.Extent.Height - reader.Viewport.Height > 600, "Notice A requires real vertical scrolling", checks);
            reader.Offset = new Vector(0, 510);
            await WaitForLayout();
            Require(reader.Offset.Y > 500, "A is scrolled well past the first page", checks);

            await Invoke(NoticeRow(window, "b"));
            Require(model.SelectedNotice?.Id == "b" && body.Text == feed.Rows[1].Body && reader.Offset.Y < 1,
                "Selecting a different long notice shows the new text at its beginning", checks);
            reader.Offset = new Vector(0, 440);
            await WaitForLayout();
            double oldOffset = reader.Offset.Y;
            var updated = feed.Rows[1] with { Body = feed.Rows[1].Body + "\n新增通知末段。", Revision = 2 };
            int reads = feed.Reads;
            feed.Rows = [feed.Rows[0], updated];
            await Poll(model, () => model.SelectedNotice is { Id: "b", Revision: 2 });
            Require(feed.Reads > reads && body.Text == updated.Body && oldOffset > 400 && Math.Abs(reader.Offset.Y - oldOffset) < 1,
                "A revised notice with the same ID keeps the original reading position", checks);

            await Invoke(Named<Button>(window, "CloseNotices"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            await Invoke(BoardNotice(window, model, "a"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(model.SelectedNotice?.Id == "a" && GetReader(window).Reader.Offset.Y < 1,
                "Opening the other notice directly from the board starts it at the beginning", checks);
            await Snapshot(window, output, "01-notice-switch-start.png");
        }

        async Task CheckKeyboardReading(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            var opener = BoardNotice(window, model, "a");
            Require(opener.Focus(NavigationMethod.Tab), "The board notice can be opened from a keyboard focus target", checks);
            await Invoke(opener);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            var (body, reader) = GetReader(window);
            var article = reader.GetVisualAncestors().OfType<Border>().First();
            var idleOutline = article.BorderBrush;
            var seen = new HashSet<IInputElement>();
            while (!ReaderFocused(window, reader) && window.FocusManager?.GetFocusedElement() is InputElement focused && seen.Add(focused))
            {
                Press(focused, Key.Tab);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            Require(ReaderFocused(window, reader), "Tab traverses the real window into the long notice reader", checks);
            var peer = ControlAutomationPeer.CreatePeerForElement(reader);
            Require(peer is not null && !string.IsNullOrWhiteSpace(peer.GetName()),
                "The focusable reader exposes a meaningful name through its accessibility peer", checks);
            Require(article.BorderBrush is not null && !Equals(article.BorderBrush, idleOutline),
                "The notice article visibly marks its keyboard focus", checks);
            Require(reader.Extent.Height - reader.Viewport.Height > 600 && body.Text == feed.Rows[0].Body,
                "Keyboard paging is exercised with the full text of a long notice", checks);

            Press((InputElement)window.FocusManager!.GetFocusedElement()!, Key.PageDown);
            await WaitForLayout();
            Require(reader.Offset.Y > reader.Viewport.Height / 2 && ReaderFocused(window, reader),
                "PageDown scrolls the notice while keeping focus in the reader", checks);
            await Snapshot(window, output, "02-notice-keyboard-page-down.png");
            Press((InputElement)window.FocusManager.GetFocusedElement()!, Key.PageUp);
            await WaitForLayout();
            Require(reader.Offset.Y < 1 && ReaderFocused(window, reader),
                "PageUp returns to the beginning of the notice without moving focus", checks);

            bool returnedToRow = false;
            seen.Clear();
            while (window.FocusManager.GetFocusedElement() is InputElement focused && seen.Add(focused))
            {
                Press(focused, Key.Tab, KeyModifiers.Shift);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (FocusedNoticeId(window) is not null) { returnedToRow = true; break; }
            }
            Require(returnedToRow, "Shift+Tab returns from the reader to the notice list", checks);
            Press((InputElement)window.FocusManager.GetFocusedElement()!, Key.Escape);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(!model.NoticeCenterOpen && ReferenceEquals(window.FocusManager.GetFocusedElement(), opener),
                "Escape returns focus to the exact notice that opened the reader", checks);

            var dock = Named<Button>(window, "DockNotices");
            Require(dock.Focus(NavigationMethod.Tab), "The notifications dock opener accepts keyboard focus", checks);
            await OpenFromDock(window);
            Press((InputElement)window.FocusManager.GetFocusedElement()!, Key.Escape);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(!model.NoticeCenterOpen && ReferenceEquals(window.FocusManager.GetFocusedElement(), dock),
                "Escape restores the dock opener when it opened the notice center", checks);
        }

        async Task CheckRefreshFocus(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            await OpenFromDock(window);
            var a = feed.Rows[0];
            var b = feed.Rows[1];
            var urgent = a with { Id = "new", Title = "插入的紧急通知", Priority = "URGENT" };
            Require(NoticeRow(window, "a").Focus(NavigationMethod.Tab) && FocusedNoticeId(window) == "a",
                "A is the focused notice row before the feed changes", checks);
            feed.Rows = [urgent, a, b];
            await Poll(model, () => model.Notices.Count == 3);
            Require(model.SelectedNotice?.Id == "a" && FocusedNoticeId(window) == "a",
                "Inserting a higher-priority notice keeps focus and selection on A", checks);

            a = a with { Title = "A 修订标题", Body = a.Body + "\n修订的通知末段。", Revision = 2 };
            feed.Rows = [urgent, a, b];
            await Poll(model, () => model.SelectedNotice is { Id: "a", Revision: 2 });
            Require(FocusedNoticeId(window) == "a" && GetReader(window).Body.Text == a.Body,
                "The focused row stays anchored by ID when its own text changes", checks);

            var (_, reader) = GetReader(window);
            Require(reader.Focus(NavigationMethod.Tab) && ReaderFocused(window, reader),
                "The long-text reader accepts focus before a list refresh", checks);
            reader.Offset = new Vector(0, 430);
            await WaitForLayout();
            double readingOffset = reader.Offset.Y;
            b = b with { Title = "B 修订标题", Revision = 2 };
            feed.Rows = [urgent, a, b];
            await Poll(model, () => model.Notices.Any(notice => notice is { Id: "b", Revision: 2 }));
            Require(model.SelectedNotice?.Id == "a" && ReaderFocused(window, reader) &&
                    readingOffset > 400 && Math.Abs(reader.Offset.Y - readingOffset) < 1,
                "Refreshing another row does not steal reader focus or move the reader", checks);

            Require(NoticeRow(window, "a").Focus(NavigationMethod.Tab), "The originally selected row is focused for expiry", checks);
            a = a with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(3) };
            feed.Rows = [urgent, a, b];
            await Poll(model, () => model.Notices.Any(notice => notice.Id == "a" && notice.ExpiresAt == a.ExpiresAt));
            int beforeExpiry = feed.Reads;
            await WaitForNotice(() => model.Notices.All(notice => notice.Id != "a"));
            Require(feed.Reads == beforeExpiry && model.SelectedNotice?.Id == "b" && FocusedNoticeId(window) == "b",
                "Local expiration of the focused notice moves to its nearest surviving neighbor", checks);

            var retainedRow = NoticeRow(window, "b");
            var retainedSelection = model.SelectedNotice;
            int reads = feed.Reads;
            await Poll(model, () => feed.Reads > reads && model.RefreshNoticesCommand.CanExecute(null));
            Require(ReferenceEquals(retainedRow, NoticeRow(window, "b")) &&
                    ReferenceEquals(retainedSelection, model.SelectedNotice) && FocusedNoticeId(window) == "b",
                "An unchanged follow-up feed leaves the focused row and selected notice in place", checks);
            await Snapshot(window, output, "03-notice-focus-neighbor.png");
        }

        async Task CheckReaderExpiry(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            await OpenFromDock(window);
            var (body, reader) = GetReader(window);
            Require(reader.Focus(NavigationMethod.Tab), "The body has keyboard focus while waiting for notice expiry", checks);
            reader.Offset = new Vector(0, 430);
            var a = feed.Rows[0] with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(3) };
            var b = feed.Rows[1];
            feed.Rows = [a, b];
            await Poll(model, () => model.SelectedNotice?.ExpiresAt == a.ExpiresAt);
            int reads = feed.Reads;
            await WaitForNotice(() => model.SelectedNotice?.Id == "b");
            Require(feed.Reads == reads && ReaderFocused(window, reader) && body.Text == b.Body && reader.Offset.Y < 1,
                "When a notice expires with a survivor, focus stays in the body and the new article starts at the top", checks);

            b = b with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(3) };
            feed.Rows = [b];
            await Poll(model, () => model.SelectedNotice?.ExpiresAt == b.ExpiresAt);
            reads = feed.Reads;
            await WaitForNotice(() => model.Notices.Count == 0);
            Require(model.NoticeCenterOpen && feed.Reads == reads && !reader.IsEffectivelyVisible &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), Named<Button>(window, "CloseNotices")),
                "When the last notice expires, focus immediately moves from the disappearing body to Return to board", checks);
            await Snapshot(window, output, "04-notice-empty-focus.png");
            Press((InputElement)window.FocusManager!.GetFocusedElement()!, Key.Escape);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(!model.NoticeCenterOpen && ReferenceEquals(window.FocusManager.GetFocusedElement(), Named<Button>(window, "DockNotices")),
                "Escape from the empty notice center still returns to its original opener", checks);

            await RefreshWhileLeaving(() => model.CloseNoticesCommand.Execute(null),
                () => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating,
                () => Named<Button>(window, "DockNotices"), "Closing the panel during refresh preserves the board opener's focus");
            await RefreshWhileLeaving(() => model.OpenNoticeConnectionCommand.Execute(null),
                () => model.NoticeConnectionOpen && !window.IsReadingOverlayAnimating,
                () => Named<TextBlock>(window, "NoticeConnectionHeading"), "Opening the connection form during refresh keeps its focus");

            async Task RefreshWhileLeaving(Action leave, Func<bool> left, Func<Control> target, string description)
            {
                feed.Rows = [a with { ExpiresAt = null }];
                await Poll(model, () => model.Notices.Count == 1);
                await OpenFromDock(window);
                Require(reader.Focus(NavigationMethod.Tab), "The reader is focused before leaving the notice list", checks);
                // Change sections after the reader's current focus is captured but before restoration runs.
                model.NoticeListChanging += Leave;
                try
                {
                    feed.Rows = [];
                    await Poll(model, () => model.Notices.Count == 0 && left());
                }
                finally { model.NoticeListChanging -= Leave; }
                Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), target()), description, checks);

                void Leave()
                {
                    model.NoticeListChanging -= Leave;
                    leave();
                }
            }
        }

        static async Task OpenFromDock(Window window)
        {
            await Invoke(Named<Button>(window, "DockNotices"));
            await WaitForNotice(() => window is MainWindow { IsReadingOverlayAnimating: false });
        }

        static async Task Poll(BoardViewModel model, Func<bool> refreshed)
        {
            await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
            // Advance only the deadline so the real periodic reader applies the response.
            typeof(BoardViewModel).GetField("_noticeNextRead", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)!.SetValue(model, DateTimeOffset.UtcNow.AddSeconds(-1));
            await WaitForNotice(refreshed);
        }

        static (TextBlock Body, ScrollViewer Reader) GetReader(Window window)
        {
            var body = Named<TextBlock>(window, "NoticeBody");
            return (body, body.GetVisualAncestors().OfType<ScrollViewer>().First());
        }

        static bool ReaderFocused(Window window, ScrollViewer reader) => window.FocusManager?.GetFocusedElement() is Control current &&
            (ReferenceEquals(current, reader) || current.GetVisualAncestors().Contains(reader));

        static string? FocusedNoticeId(Window window) => window.FocusManager?.GetFocusedElement() is Button
            { CommandParameter: SchoolNotice item } ? item.Id : null;

        static Button NoticeRow(Window window, string id) => Named<ItemsControl>(window, "NoticeList")
            .GetVisualDescendants().OfType<Button>().Single(row => row.IsEffectivelyVisible &&
                row.CommandParameter is SchoolNotice item && item.Id == id);

        static Button BoardNotice(Window window, BoardViewModel model, string id) => window.GetVisualDescendants().OfType<Button>()
            .Single(row => row.IsEffectivelyVisible && row.Command == model.OpenNoticeFromBoardCommand &&
                row.CommandParameter is SchoolNotice item && item.Id == id);

        static void Press(InputElement focused, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
            focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
    }

    private sealed class NoticeReadingFeed : HttpMessageHandler
    {
        internal sealed record NoticeRowData(string Id, string Title, string Body, string Priority,
            int Revision = 1, DateTimeOffset? ExpiresAt = null);

        internal NoticeRowData[] Rows { get; set; } =
        [
            new("a", "通知 A", LongText("A", 46), "IMPORTANT"),
            new("b", "通知 B", LongText("B", 52), "NORMAL")
        ];
        private readonly DateTimeOffset _publishedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        private int _reads;
        internal int Reads => Volatile.Read(ref _reads);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/v2/classroom-screens/session")
                return Success(new { publicationReceiptLookup = false });
            if (uri.AbsolutePath != "/api/v2/classroom-screens/feed" || request.Method != HttpMethod.Get)
                throw new InvalidOperationException($"Unexpected request in notice reading check: {uri.AbsolutePath}");

            Interlocked.Increment(ref _reads);
            return Success(new
            {
                boardDate = System.Web.HttpUtility.ParseQueryString(uri.Query)["boardDate"],
                generatedAt = DateTimeOffset.UtcNow,
                workspaceIds = new[] { "scope" },
                nextAfterId = (string?)null,
                items = Rows.Select(row => new
                {
                    row.Id, row.Title, row.Priority, row.Revision, row.ExpiresAt,
                    type = "NOTICE", status = "PUBLISHED", content = row.Body, publishAt = _publishedAt,
                    author = new { name = "教务处" },
                    targets = new[] { new { workspaceId = "scope", workspace = new { name = "高二 4 班" } } }
                })
            });
        }

        private static string LongText(string name, int count) =>
            string.Join("\n", Enumerable.Range(1, count).Select(line => $"{name} 通知第 {line} 条 · 请按本条原文执行。"));

        private static Task<HttpResponseMessage> Success(object data) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data }) });
    }
}
