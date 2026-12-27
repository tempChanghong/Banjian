using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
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
                await RunScenario("placement", CheckPlacement);
                await RunScenario("BKV-06", CheckReadingPosition);
                await RunScenario("BKV-07", CheckKeyboardReading);
                await RunScenario("BKV-09", CheckRefreshFocus);
                await RunScenario("reader-expiry", CheckReaderExpiry);
                await RunScenario("board-notice-band", CheckBoardNoticeBand);
                await RunScenario("crowded-school-board", CheckCrowdedSchoolBoard);
                await RunScenario("inline-school-notice", CheckInlineSchoolNotice);
                await RunScenario("roomy-school-notice", CheckRoomySchoolNotice);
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

        async Task CheckPlacement(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().First(b => b.IsEffectivelyVisible);
            await OpenFromDock(window);
            foreach (bool left in new[] { true, false })
            {
                model.SetDockLeft(left);
                await WaitForLayout();
                var back = BoundsIn(Named<Button>(window, "CloseNotices"), window);
                var prev = BoundsIn(Named<Button>(window, "PreviousReadingItem"), window);
                var next = BoundsIn(Named<Button>(window, "NextReadingItem"), window);
                Require(window.ClientSize.Height - back.Bottom < 80 && back.Height >= 48 &&
                    (left ? back.Left : window.ClientSize.Width - back.Right) < 70 &&
                    prev.Right <= next.Left && (left ? back.Right <= prev.Left : next.Right <= back.Left),
                    $"Notice return and ordered reading steps follow dock left={left}", checks);
            }
            await Snapshot(window, output, "13-notice-reader.png");
            var original = window.ClientSize;
            window.MinWidth = 420;
            window.MinHeight = 280;
            await ResizeTestViewport(window, 420, 280, CloakWindows);
            var (_, smallReader) = GetReader(window);
            var actions = new[] { "CloseNotices", "PreviousReadingItem", "NextReadingItem", "PlaceNoticeOnBoard", "RefreshNotices" }
                .Select(id => BoundsIn(Named<Button>(window, id), window)).OrderBy(rect => rect.X).ToArray();
            await Snapshot(window, output, "13-notice-narrow.png");
            Require(smallReader.Viewport.Width > 330 && smallReader.Viewport.Height >= 96 &&
                actions.All(rect => rect.Height >= 48 && rect.Left >= 0 && rect.Right <= window.ClientSize.Width + 1 &&
                    rect.Top >= BoundsIn(smallReader, window).Bottom - 1 && rect.Bottom <= window.ClientSize.Height + 1) &&
                actions.Zip(actions.Skip(1)).All(pair => pair.First.Right <= pair.Second.Left + 1),
                "420 DIP keeps the notice and all five touch targets readable without overlap", checks);
            await ResizeTestViewport(window, (int)original.Width, (int)original.Height, CloakWindows);
            var place = Named<Button>(window, "PlaceNoticeOnBoard");
            Require(!place.IsEffectivelyEnabled && place.Content?.ToString() == "已在板面" && model.AllCards.Count == 0,
                "An empty homework board identifies the notice already on display", checks);
            await Invoke(Named<Button>(window, "NextReadingItem"));
            Require(model.SelectedNotice?.Id == "b" && place.IsEffectivelyEnabled,
                "The shared reader steps select another notice on an empty day", checks);
            board.Height = 40;
            await WaitForLayout();
            Require(board.PlaceNotice(model.SelectedNotice!) == NoticePlacement.NoSpace && model.NoticeCenterOpen,
                "Only a failed measurement on a tiny notice region reports insufficient space", checks);
            board.ClearValue(Control.HeightProperty);
            await WaitForLayout();
            await Invoke(place);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating && !model.NoticeCenterOpen);
            Require(Named<Button>(window, "ReadInlineSchoolNotice").CommandParameter is SchoolNotice { Id: "b" },
                "An empty board accepts the explicitly chosen notice", checks);
            model.UseLargeBoardDistanceTextCommand.Execute(null);
            model.BoardDistanceCommand.Execute(null);
            await WaitForLayout();
            await OpenFromDock(window);
            Require(model.BoardDistanceActive && place.Content?.ToString() == "切到整板" && GetReader(window).Body.FontSize == 32,
                "Distance mode offers a deliberate switch and preserves the large reader type", checks);
            await Snapshot(window, output, "08-distance-notice.png");
            await Invoke(place);
            await WaitForNotice(() => model.BoardOnePageActive && !place.IsEffectivelyEnabled &&
                place.Content?.ToString() == "已在板面");
            Require(model.NoticeCenterOpen && model.SelectedNotice?.Id == "b" && model.BoardDistanceLargeActive,
                "Switching back preserves the selection and preferred distance size", checks);
            var old = model.SelectedNotice!;
            feed.Rows = [feed.Rows[0]];
            await Poll(model, () => model.Notices.Count == 1);
            await WaitForLayout();
            Require(board.PlaceNotice(old) == NoticePlacement.Changed && !model.OpenNoticeFromBoardCommand.CanExecute(old) &&
                    !model.SelectNoticeCommand.CanExecute(old) && model.SelectedNotice?.Id == "a",
                "An expired target cannot be read or placed through an old action", checks);
            Require(Named<Button>(window, "ReadNoticeFromStart").Focus(NavigationMethod.Tab),
                "The notice replacement prompt is keyboard accessible", checks);
            feed.Rows = [];
            await Poll(model, () => !model.HasNotice);
            await WaitForLayout();
            Require(Named<Button>(window, "CloseNotices").IsFocused,
                "Removing the last notice moves focus from its disappearing action to Return", checks);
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
            await Invoke(Named<Button>(window, "PreviousReadingItem"));
            await WaitForLayout();
            Require(model.SelectedNotice?.Id == "a" && Math.Abs(reader.Offset.Y - 510) < 1,
                "Previous notice restores A independently of B", checks);
            await Invoke(Named<Button>(window, "NextReadingItem"));
            await WaitForLayout();
            Require(model.SelectedNotice?.Id == "b" && Math.Abs(reader.Offset.Y - oldOffset) < 1,
                "Next notice restores B without replaying the reading overlay", checks);
            var updated = feed.Rows[1] with { Body = feed.Rows[1].Body + "\n新增通知末段。", Revision = 2 };
            int reads = feed.Reads;
            feed.Rows = [feed.Rows[0], updated];
            await Poll(model, () => model.SelectedNotice is { Id: "b", Revision: 2 });
            Require(feed.Reads > reads && body.Text == updated.Body && oldOffset > 400 && Math.Abs(reader.Offset.Y - oldOffset) < 1,
                "A revised notice with the same ID keeps the original reading position", checks);
            Require(model.NoticeReadingUpdate.Contains("已更新"), "The reader reports a visible revision", checks);
            await Snapshot(window, output, "01-notice-updated.png");
            await Invoke(Named<Button>(window, "ReadNoticeFromStart"));
            Require(reader.Offset.Y < 1 && ReaderFocused(window, reader) && model.NoticeReadingUpdate == "",
                "Reading the revised text from the top clears the prompt and returns focus", checks);
            feed.Rows = [feed.Rows[0], updated with { Revision = 3 }];
            await Poll(model, () => model.SelectedNotice?.Revision == 3);
            Require(model.NoticeReadingUpdate == "", "A revision-only poll does not announce an update", checks);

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
            Require(model.NoticeReadingUpdate.Contains("失效"), "A replacement notice is identified after expiry", checks);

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

        async Task CheckBoardNoticeBand(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            var urgent = feed.Rows[0] with
            {
                Id = "urgent", Priority = "URGENT",
                Title = "明天第一节课前请各班课代表收齐周练并送至年级办公室。请将补交的练习和需订正的错题分开整理。"
            };
            var morning = feed.Rows[1] with { Title = "明早带实验记录本" };
            var afternoon = morning with { Id = "c", Title = "下午带美术用具" };

            // Both notices and homework use the normal board feed, even though this test supplies the HTTP response.
            feed.Homework = [new("homework", "数学", "完成练习册第 82 页。", false)];
            feed.Rows = [urgent, morning, afternoon];
            await Poll(model, () => model.Notices.Count == 3 && CardButtons(window).Any());

            foreach (int width in new[] { 840, 1280 })
            {
                await ResizeTestViewport(window, width, 600, CloakWindows);
                Button opener = BoardNotice(window, model, urgent.Id);
                Button[] actions = [opener, BoardNotice(window, model, morning.Id),
                    BoardNotice(window, model, afternoon.Id), Named<Button>(window, "OpenNotices")];
                Rect[] bounds = actions.Select(action => OnWindow(action, window)).ToArray();
                Require(bounds[0].Width >= 1.25 * Math.Max(bounds[1].Width, bounds[2].Width),
                    $"At {width} DIP the urgent headline gets more reading width than either ordinary headline ({bounds[0].Width:F1}/{bounds[1].Width:F1}/{bounds[2].Width:F1})", checks);
                Require(actions.All(action => action.IsEffectivelyEnabled && action.Focusable) &&
                        bounds.All(box => box.Height >= 44 && box.Width >= 44 && box.Left >= 0 &&
                            box.Right <= window.ClientSize.Width + 0.5 && Math.Abs(box.Y - bounds[0].Y) < 0.5) &&
                        bounds.Zip(bounds.Skip(1)).All(pair => pair.First.Right <= pair.Second.Left + 0.5),
                    $"At {width} DIP all three notices and the full list remain on one row, with separate 44 DIP targets", checks);
                Require(ControlAutomationPeer.CreatePeerForElement(opener)?.GetName() == urgent.Title,
                    $"At {width} DIP the compact urgent notice has its complete title in the accessibility tree", checks);
                var headline = opener.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == urgent.Title);
                Require(headline.TextLayout.TextLines is [{ HasCollapsed: true }] &&
                        IsCompleteText(actions[1].GetVisualDescendants().OfType<TextBlock>(), morning.Title) &&
                        IsCompleteText(actions[2].GetVisualDescendants().OfType<TextBlock>(), afternoon.Title),
                    $"At {width} DIP only the long headline needs an ellipsis and both ordinary titles stay fully legible", checks);
                await Snapshot(window, output, $"04-notice-band-{width}.png");
            }

            await ResizeTestViewport(window, 840, 600, CloakWindows);
            var band = window.GetVisualDescendants().OfType<NoticeStrip>().Single(strip => strip.IsEffectivelyVisible);
            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            Rect originalBand = OnWindow(band, window);
            Rect originalBoard = OnWindow(board, window);
            Rect originalHomework = OnWindow(CardButtons(window).Single(), window);

            var ordinaryOpener = BoardNotice(window, model, morning.Id);
            Require(ordinaryOpener.Focus(NavigationMethod.Tab), "An adjacent ordinary notice accepts keyboard focus", checks);
            await Invoke(ordinaryOpener);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(model.SelectedNotice?.Id == morning.Id && GetReader(window).Body.Text == morning.Body,
                "The ordinary tile still opens its own full notice", checks);
            await Invoke(Named<Button>(window, "CloseNotices"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating && FocusedNoticeId(window) == morning.Id);

            var urgentOpener = BoardNotice(window, model, urgent.Id);
            Require(urgentOpener.Focus(NavigationMethod.Tab), "The urgent notice accepts keyboard focus", checks);
            await Invoke(urgentOpener);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(model.SelectedNotice?.DisplayTitle == urgent.Title && GetReader(window).Body.Text == urgent.Body &&
                    IsCompleteText(GetReader(window).Reader.GetVisualDescendants().OfType<TextBlock>(), urgent.Title),
                "The urgent notice reader shows the full original title and body", checks);

            var revised = urgent with { Title = urgent.Title + "请各班按对应时间交到指定地点。", Revision = 2 };
            feed.Rows = [revised, morning, afternoon];
            await Poll(model, () => model.SelectedNotice is { Id: "urgent", Revision: 2 });
            await Invoke(Named<Button>(window, "CloseNotices"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating && FocusedNoticeId(window) == urgent.Id);
            Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), BoardNotice(window, model, urgent.Id)),
                "Closing the reader after a title edit returns focus to the tile for that same notice", checks);
            Require(OnWindow(band, window) == originalBand && OnWindow(board, window) == originalBoard &&
                    OnWindow(CardButtons(window).Single(), window) == originalHomework,
                "A much longer revised headline leaves the one-row band, board, and homework tile in place", checks);

            var all = Named<Button>(window, "OpenNotices");
            Require(all.Focus(NavigationMethod.Tab), "The full notice list accepts keyboard focus", checks);
            await Invoke(all);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(new[] { urgent.Id, morning.Id, afternoon.Id }.All(id => NoticeRow(window, id).IsEffectivelyEnabled),
                "The all-notices action still opens all three actionable notice rows", checks);
            await Invoke(Named<Button>(window, "CloseNotices"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating && window.FocusManager?.GetFocusedElement() == all);

            var secondUrgent = revised with { Id = "second-urgent", Title = revised.Title + "各组按时签收。" };
            feed.Rows = [revised, secondUrgent, afternoon];
            await Poll(model, () => model.Notices.Any(notice => notice.Id == secondUrgent.Id));
            await WaitForLayout();
            double firstWidth = BoardNotice(window, model, revised.Id).Bounds.Width;
            double secondWidth = BoardNotice(window, model, secondUrgent.Id).Bounds.Width;
            double ordinaryWidth = BoardNotice(window, model, afternoon.Id).Bounds.Width;
            Require(Math.Abs(firstWidth - secondWidth) < 2 && firstWidth > ordinaryWidth && ordinaryWidth >= 44,
                "Two equally long urgent headlines share the extra width while the ordinary tile keeps its target", checks);

            feed.Rows = [revised with { Title = "紧急 · 改交年级组", Revision = 3 }, morning, afternoon];
            await Poll(model, () => model.Notices.Any(notice => notice is { Id: "urgent", Revision: 3 }));
            await WaitForLayout();
            double[] widths = feed.Rows.Select(row => BoardNotice(window, model, row.Id).Bounds.Width).ToArray();
            Require(widths.Max() - widths.Min() < 2 && OnWindow(board, window) == originalBoard,
                "A short urgent headline returns to equal widths and leaves the homework board in place", checks);

            static Rect OnWindow(Control control, Window window) =>
                new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        }

        async Task CheckCrowdedSchoolBoard(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            string[] subjects = ["语文", "数学", "英语", "物理", "化学", "历史"];
            var homework = subjects.Select((subject, index) => new NoticeReadingFeed.HomeworkRow(
                $"homework-{index:D2}", subject, string.Join("\n\n", Enumerable.Repeat(
                    $"{subject}：核对练习册对应页码，在本子上写出完整过程。交卷前用两种方法复核并注明理由。", 9)), true)).ToArray();
            var urgent = feed.Rows[0] with { Id = "crowded-urgent", Priority = "URGENT",
                Title = "紧急提醒：明天第一节课前请各班课代表收齐周练并送到年级办公室，补交练习请单独整理。" };
            var ordinary = feed.Rows[1] with { Title = "带实验记录本" };
            feed.Rows = [urgent, ordinary, ordinary with { Id = "c", Title = "下午带美术用具" }];
            feed.Homework = homework;
            await Poll(model, () => model.AllCards.Count == homework.Length && model.Notices.Count == 3);
            await WaitForLayout();

            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            var onePage = board.CaptureLayoutReplay();
            Require(onePage.OnePageOutcome is "preview" or "overview" && onePage.Pages is [{ Slots.Length: 6 }] &&
                    onePage.Pages[0].Slots.Any(slot => slot.Preview),
                "Six long school assignments and an urgent notice share the 840×600 board through marked previews", checks);
            Require(CardButtons(window).All(button => button.CommandParameter is BoardCard card && card.HasDeadline &&
                    IsCompleteText(VisibleText(button), card.BoardDeadline)),
                "All six deadlines survive crowding with the urgent school notice", checks);
            Require(CardButtons(window).All(button => button.CommandParameter is BoardCard card &&
                    card.BringDate.Length > 0 && VisibleText(button).Any(label =>
                        Text(label) == card.BoardBring &&
                        label.TextLayout.TextLines is [{ HasCollapsed: false }])),
                "All six carry items and dates remain readable with the urgent school notice", checks);
            var compact = Named<Button>(window, "ReadInlineSchoolNotice");
            Require(compact.CommandParameter is SchoolNotice active && active.Id == urgent.Id &&
                    compact.Bounds.Height >= 44 && compact.Bounds.Height <= 53 &&
                    VisibleText(compact).Any(label => Text(label).Contains("紧急通知") && Text(label).Contains(active.Source)) &&
                    VisibleText(compact).Any(label => Text(label) == "全文 ›") &&
                    VisibleText(compact).Any(label => Text(label).Contains("请按本条原文执行。")),
                "The compact row retains urgency, source, the original instruction and its reader", checks);
            Require(CardButtons(window).Count() == 6 && CardButtons(window).All(button =>
                    button.CommandParameter is BoardCard card && VisibleText(button).Any(label =>
                        label.Classes.Contains("homework-paragraph") && label.TextLayout.TextLines.Count >= 2 &&
                        label.TextLayout.TextLines.All(line => !line.HasCollapsed && !line.HasOverflowed) &&
                        Text(label).TrimEnd('…') is { Length: >= 20 } excerpt &&
                        card.Body.StartsWith(excerpt, StringComparison.Ordinal))),
                "Each subject now shows at least twenty original characters on two lines instead of eleven", checks);
            Require(CardButtons(window).All(button =>
                HasReadingCue(button) && !VisibleText(button).Any(label => Text(label).Contains("全文")) &&
                button.GetVisualDescendants().OfType<ClassroomIcon>().Any(icon => icon.Data == ClassroomIcon.Clock) &&
                button.GetVisualDescendants().OfType<ClassroomIcon>().Any(icon => icon.Data == ClassroomIcon.Backpack)),
                "Dense cards keep recognizable date and carry icons and a non-interactive reading cue beside the body", checks);
            await Snapshot(window, output, "05-crowded-board-840x600.png");
            var preview = CardButtons(window).First(button => button.CommandParameter is BoardCard card &&
                onePage.Pages[0].Slots.Any(slot => slot.Subject == card.SubjectId && slot.Preview));
            await Invoke(preview);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(model.Detail is { } longDetail &&
                    Named<TextBlock>(window, "FullAssignmentBody").Text == homework.Single(row => row.Id == longDetail.SubjectId).Body &&
                    Named<TextBlock>(window, "DetailBring").Text == $"{longDetail.BringLabel}  {longDetail.Bring}",
                "A crowded preview opens the full original long assignment and its carry date", checks);
            await Invoke(Named<Button>(window, "ReturnFromAssignmentDetail"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);

            var revised = urgent with { Body = "请改交图书馆。" + urgent.Body, Revision = 2 };
            feed.Rows = [revised, ..feed.Rows.Skip(1)];
            await Poll(model, () => model.Notices.Any(n => n.Id == urgent.Id && n.Revision == 2));
            await WaitForLayout();
            var updated = Named<Button>(window, "ReadInlineSchoolNotice");
            Require(updated.CommandParameter is SchoolNotice { Revision: 2 } &&
                    VisibleText(updated).Any(label => Text(label).StartsWith("请改交图书馆。")),
                "A same-ID revision updates the compact instruction and the reader together", checks);
            await Invoke(updated);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(GetReader(window).Body.Text == revised.Body, "Compact notice opens the revised original", checks);
            await Invoke(Named<Button>(window, "CloseNotices"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            feed.Rows = [urgent with { Body = new string('文', 6000), Revision = 3 }, ..feed.Rows.Skip(1)];
            await Poll(model, () => model.Notices.Any(n => n.Id == urgent.Id && n.Revision == 3));
            await WaitForLayout();
            Require(!VisibleText(window).Any(label => Text(label).Contains("请改交图书馆")) &&
                    CardButtons(window).Count() == 6 && BoardNotice(window, model, urgent.Id).IsEffectivelyVisible,
                "An unbroken revision retires the stale sentence without losing any homework or the notice opener", checks);
            feed.Rows = feed.Rows.Skip(1).ToArray();
            await Poll(model, () => model.Notices.All(n => n.Id != urgent.Id));
            await WaitForLayout();
            Require(!window.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.IsEffectivelyVisible && button.CommandParameter is SchoolNotice n && n.Id == urgent.Id),
                "Withdrawing the urgent notice leaves no live shortcut to it", checks);
            feed.Rows = [urgent with { Revision = 4 }, ..feed.Rows];
            await Poll(model, () => model.Notices.Any(n => n.Id == urgent.Id && n.Revision == 4));
            await WaitForLayout();

            await ResizeTestViewport(window, 1280, 720, CloakWindows);
            Require(board.CaptureLayoutReplay().Pages is [{ Slots.Length: 6 }] && BoardNotice(window, model, urgent.Id).IsEffectivelyVisible,
                "All six school assignments and the long urgent notice also share the 1280×720 board", checks);
            await Snapshot(window, output, "06-crowded-board-1280x720.png");
            await ResizeTestViewport(window, 840, 600, CloakWindows);

            var overflow = homework.Concat(Enumerable.Range(6, 36).Select(index => new NoticeReadingFeed.HomeworkRow(
                $"homework-{index:D2}", subjects[index % subjects.Length], $"第 {index + 1} 份作业：请整理课堂笔记。", false))).ToArray();
            feed.Homework = overflow;
            await Poll(model, () => model.AllCards.Count == overflow.Length);
            await WaitForLayout();
            var paginated = board.CaptureLayoutReplay();
            var firstPage = CardButtons(window).Select(button => ((BoardCard)button.CommandParameter!).SubjectId).ToArray();
            Require(paginated.OnePageOutcome == "overflow-pages" && paginated.Pages.Length > 1 &&
                    HasPageCounter(window, paginated.Pages.Length) &&
                    paginated.Pages.SelectMany(page => page.Slots).Select(slot => slot.Subject)
                        .SequenceEqual(model.AllCards.Select(card => card.SubjectId)),
                "Excess school assignments announce manual paging with no skipped or duplicate records", checks);
            await Invoke(Named<Button>(window, "NextBoardPage"));
            var nextPage = board.CaptureLayoutReplay();
            Require(nextPage.CurrentPage == 1 && CardButtons(window).All(button =>
                    !firstPage.Contains(((BoardCard)button.CommandParameter!).SubjectId)),
                "The narrow Windows board can manually advance to a different page", checks);
            await Snapshot(window, output, "07-crowded-board-page-two.png");

            var opener = BoardNotice(window, model, urgent.Id);
            Require(opener.Focus(NavigationMethod.Tab), "The urgent notice remains focusable from page two", checks);
            await Invoke(opener);
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(Named<Button>(window, "PlaceNoticeOnBoard") is { Content: "作业已分页", IsEffectivelyEnabled: false },
                "Paging is identified without reporting a measurement failure", checks);
            Require(GetReader(window).Body.Text == urgent.Body, "The crowded board still opens the original urgent notice", checks);
            await Invoke(Named<Button>(window, "CloseNotices"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating && FocusedNoticeId(window) == urgent.Id);
            Require(board.CaptureLayoutReplay().CurrentPage == nextPage.CurrentPage &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), opener),
                "Closing the urgent notice preserves the same board page and the opening focus", checks);

            var originalBodies = overflow.ToDictionary(item => item.Id, item => item.Body, StringComparer.Ordinal);
            var inspected = new HashSet<string>(StringComparer.Ordinal);
            await Invoke(Named<Button>(window, "PreviousBoardPage"));
            for (int page = 0; page < paginated.Pages.Length; page++)
            {
                foreach (var button in CardButtons(window).ToArray())
                {
                    var card = (BoardCard)button.CommandParameter!;
                    if (!inspected.Add(card.SubjectId) || !originalBodies.TryGetValue(card.SubjectId, out string? original) ||
                        card.Body != original)
                        throw new InvalidOperationException($"Page {page + 1} changed or duplicated {card.SubjectId}.");
                }
                if (page + 1 < paginated.Pages.Length) await Invoke(Named<Button>(window, "NextBoardPage"));
            }
            Require(inspected.SetEquals(originalBodies.Keys), "Actual manual pages expose every unchanged assignment", checks);

            await Invoke(CardButtons(window).First());
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            Require(model.Detail is { } detail && Named<TextBlock>(window, "FullAssignmentBody").Text == originalBodies[detail.SubjectId],
                "The last manual page opens the exact assignment body in the original reader", checks);
            await Invoke(Named<Button>(window, "ReturnFromAssignmentDetail"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating);
            var baseline = Geometry();
            feed.BoardFeedUnavailable = true;
            await Poll(model, () => model.NoticeStatus.Contains("上次同步", StringComparison.Ordinal));
            await WaitForLayout();
            var offline = Geometry();
            var cachedLabel = VisibleText(window).SingleOrDefault(text => text.Text == "离线缓存");
            Require(model.Notices.Count == 3 && (cachedLabel is not null || VisibleText(window).Any(text => text.Text == model.NoticeStatus)),
                "The same-date cached board keeps three notices and visibly marks its offline origin", checks);
            bool accessibleOfflineStatus = cachedLabel is not null &&
                AutomationProperties.GetName(cachedLabel) == model.NoticeStatus && Equals(ToolTip.GetTip(cachedLabel), model.NoticeStatus);
            await Snapshot(window, output, "08-crowded-board-cached.png");

            feed.BoardFeedUnavailable = false;
            await Poll(model, () => !model.HasNoticeStatus);
            await WaitForLayout();
            var restored = Geometry();
            feed.Rows = [];
            await Poll(model, () => model.Notices.Count == 0);
            await WaitForLayout();
            var noNotices = Geometry();
            await Snapshot(window, output, "09-crowded-board-no-notices.png");
            Require(SameBoard(offline) && SameBoard(restored) &&
                noNotices.Board.Height > baseline.Board.Height &&
                noNotices.Cards.Any(card => card.Id == baseline.Cards[0].Id) &&
                !window.GetVisualDescendants().OfType<NoticeStrip>().Any(strip => strip.IsEffectivelyVisible),
                $"Cached notices preserve geometry. An empty strip returns height without losing the reading anchor " +
                $"(board Y/H online {baseline.Board.Y:F1}/{baseline.Board.Height:F1}, cached {offline.Board.Y:F1}/{offline.Board.Height:F1}, " +
                $"restored {restored.Board.Y:F1}/{restored.Board.Height:F1}, empty {noNotices.Board.Y:F1}/{noNotices.Board.Height:F1})", checks);
            Require(accessibleOfflineStatus, "The offline badge binds the original status for accessibility and its tooltip", checks);
            await OpenFromDock(window);
            Require(IsCompleteText(VisibleText(window), "当前没有通知") &&
                !window.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                    AutomationProperties.GetAutomationId(button) == "PlaceNoticeOnBoard"),
                "The notice center remains reachable with an explicit empty state and no placement action", checks);
            await Snapshot(window, output, "14-notice-empty.png");
            await Invoke(Named<Button>(window, "CloseNotices"));

            bool SameBoard((Rect Board, int Page, (string Id, Rect Bounds)[] Cards) observed) =>
                baseline.Board == observed.Board && baseline.Page == observed.Page && baseline.Cards.SequenceEqual(observed.Cards);

            (Rect Board, int Page, (string Id, Rect Bounds)[] Cards) Geometry() =>
                (BoundsInWindow(board), board.CaptureLayoutReplay().CurrentPage, CardButtons(window).Select(button =>
                    (((BoardCard)button.CommandParameter!).SubjectId, BoundsInWindow(button))).ToArray());

            Rect BoundsInWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        }

        async Task CheckInlineSchoolNotice(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            NoticeReadingFeed.HomeworkRow[] homework =
            [
                new("inline-math", "数学", "完成练习册第 82 页。", true),
                new("inline-history", "历史", "整理本周读书记录。", true)
            ];
            feed.Rows = [];
            feed.Homework = homework;
            await Poll(model, () => model.Notices.Count == 0 && model.AllCards.Count == homework.Length);
            await ResizeTestViewport(window, 1280, 720, CloakWindows);

            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            const string firstSentence = "请各班课代表明天第一节课前收齐周练，并交到年级办公室。";
            string original = firstSentence + "\n\n" + string.Join("\n\n", Enumerable.Range(1, 24)
                .Select(i => $"第 {i} 项，请按班级与科目分开整理补交的材料。"));
            var urgent = new NoticeReadingFeed.NoticeRowData("inline-urgent", "明早周练收交安排", original, "URGENT");
            feed.Rows = [urgent];
            await Poll(model, () => model.Notices is [{ Id: "inline-urgent" }]);
            await WaitForLayout();

            var wideNotice = InlineNotice();
            Rect wideNoticeBounds = WithinWindow(wideNotice);
            Require(CardButtons(window).All(card => WithinWindow(card).Right <= wideNoticeBounds.Left + 1),
                "1280×720 places the long notice beside the sparse homework on the same surface", checks);
            CheckSinglePage(wideNotice, "1280×720");
            await Snapshot(window, output, "10-inline-notice-wide.png");

            await ResizeTestViewport(window, 840, 600, CloakWindows);
            var narrowNotice = InlineNotice();
            Rect narrowNoticeBounds = WithinWindow(narrowNotice);
            Require(narrowNoticeBounds.Width >= WithinWindow(board).Width * .9 &&
                    CardButtons(window).All(card => WithinWindow(card).Top >= narrowNoticeBounds.Bottom - 1),
                "840×600 gives the notice a full-width band above the homework", checks);
            CheckSinglePage(narrowNotice, "840×600");
            await Snapshot(window, output, "11-inline-notice-narrow.png");

            var action = Named<Button>(window, "ReadInlineSchoolNotice");
            Require(action.CommandParameter is SchoolNotice item && item.Id == urgent.Id && action.Focus(NavigationMethod.Tab),
                "The same-board notice reader action targets the original and accepts keyboard focus", checks);
            await Invoke(action);
            await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
            Require(model.SelectedNotice?.Id == urgent.Id && GetReader(window).Body.Text == original,
                "Explicitly opening the same-board notice shows its exact untruncated original", checks);
            await Invoke(Named<Button>(window, "CloseNotices"));
            await WaitForNotice(() => !window.IsReadingOverlayAnimating && ReferenceEquals(window.FocusManager?.GetFocusedElement(), action));
            CheckSinglePage(InlineNotice(), "Returning from the original");

            var beforeRevision = WithinWindow(InlineNotice());
            var workBeforeRevision = CardButtons(window).Select(WithinWindow).ToArray();
            const string updatedSentence = "请各班课代表明天第一节课前把周练交到图书馆门口。";
            var updated = urgent with { Body = updatedSentence + original[firstSentence.Length..], Revision = 2 };
            const string ordinarySentence = "物理课前带上实验记录本，封面写清姓名和班级。";
            var ordinary = new NoticeReadingFeed.NoticeRowData("inline-ordinary", "带实验记录本",
                ordinarySentence + original[firstSentence.Length..], "NORMAL");
            feed.Rows = [updated, ordinary];
            await Poll(model, () => model.Notices.Any(notice => notice is { Id: "inline-urgent", Revision: 2 }));
            await WaitForLayout();
            var revisedRegion = InlineNotice();
            var revisedAction = Named<Button>(window, "ReadInlineSchoolNotice");
            await Snapshot(window, output, "14-inline-notice-revised.png");
            Require(WithinWindow(revisedRegion) == beforeRevision &&
                    CardButtons(window).Select(WithinWindow).SequenceEqual(workBeforeRevision),
                "Revising the notice keeps the same notice and homework rectangles", checks);
            Require(revisedAction.CommandParameter is SchoolNotice { Revision: 2 } &&
                    VisibleText(revisedRegion).Any(label => Text(label).StartsWith(updatedSentence, StringComparison.Ordinal)),
                $"The inline notice shows the revised source sentence (visible: {string.Join(" | ", VisibleText(revisedRegion).Select(Text))})", checks);
            Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), revisedAction),
                "Revising the notice preserves keyboard focus on its same-board action", checks);

            var beforeDisconnect = WithinWindow(InlineNotice());
            feed.BoardFeedUnavailable = true;
            await Poll(model, () => model.NoticeStatus.Contains("上次同步", StringComparison.Ordinal));
            await WaitForLayout();
            Require(WithinWindow(InlineNotice()) == beforeDisconnect,
                "Disconnected cache keeps the same-board notice in its original rectangle", checks);
            feed.BoardFeedUnavailable = false;
            await Poll(model, () => !model.HasNoticeStatus);
            await WaitForLayout();
            Require(WithinWindow(InlineNotice()) == beforeDisconnect && !model.NoticeCenterOpen,
                "Reconnection keeps the notice rectangle and leaves the classroom board open", checks);

            await OpenFromDock(window);
            await Invoke(NoticeRow(window, ordinary.Id));
            await Invoke(Named<Button>(window, "PlaceNoticeOnBoard"));
            await WaitForNotice(() => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
            Require(Named<Button>(window, "ReadInlineSchoolNotice").CommandParameter is SchoolNotice chosen && chosen.Id == ordinary.Id &&
                    VisibleText(InlineNotice()).Any(label => Text(label).StartsWith(ordinarySentence, StringComparison.Ordinal)) &&
                    board.CaptureLayoutReplay() is { CurrentPage: 0, Pages: [{ Slots.Length: 2 }] },
                "The teacher can explicitly put an ordinary long notice on the same page as both assignments", checks);

            string[] additionalSubjects = ["语文", "英语", "物理", "化学"];
            var sixShort = homework.Concat(additionalSubjects.Select((subject, index) =>
                new NoticeReadingFeed.HomeworkRow($"inline-daily-{index}", subject, "完成练习册第 3 题。", false))).ToArray();
            feed.Rows = [updated];
            feed.Homework = sixShort;
            await Poll(model, () => model.Notices is [{ Id: "inline-urgent", Revision: 2 }] && model.AllCards.Count == sixShort.Length);
            foreach ((int width, int height) in new[] { (1280, 720), (840, 600) })
            {
                await ResizeTestViewport(window, width, height, CloakWindows);
                Require(board.CaptureLayoutReplay() is { CurrentPage: 0, Pages: [{ Slots: var daily }] } &&
                        daily.Length == sixShort.Length && daily.All(slot => !slot.Preview) &&
                        CardButtons(window).All(card => card.CommandParameter is BoardCard entry &&
                            IsCompleteText(VisibleText(card), entry.Body)) && !model.NoticeCenterOpen,
                    $"{width}×{height} keeps all six short assignments readable in full on one page", checks);
                if (width != 1280 && !board.GetVisualDescendants().OfType<Border>().Any(region =>
                        region.IsEffectivelyVisible && AutomationProperties.GetAutomationId(region) == "InlineSchoolNotice")) continue;
                Require(VisibleText(InlineNotice()).Any(label => Text(label).StartsWith(updatedSentence, StringComparison.Ordinal) &&
                        label.TextLayout.TextLines.Sum(line => line.Length) >= updatedSentence.Length &&
                        label.TextLayout.TextLines.All(line => !line.HasCollapsed)),
                    $"{width}×{height} also shows the entire notice action sentence beside the six complete assignments", checks);
                await Snapshot(window, output, $"12-inline-notice-six-{width}.png");
            }

            var crowdedHomework = homework.Concat(additionalSubjects.Select((subject, index) =>
                new NoticeReadingFeed.HomeworkRow($"inline-crowded-{index}", subject,
                    string.Join("\n\n", Enumerable.Repeat("核对练习册对应页码，写出推导过程。再用第二种方法复核。", 10)), true)))
                .ToArray();
            feed.Rows = [];
            feed.Homework = crowdedHomework;
            await Poll(model, () => model.Notices.Count == 0 && model.AllCards.Count == crowdedHomework.Length);
            await WaitForLayout();
            var crowdedBaseline = board.CaptureLayoutReplay();
            feed.Rows = [urgent];
            await Poll(model, () => model.Notices is [{ Id: "inline-urgent" }]);
            await WaitForLayout();
            var crowdedWithNotice = board.CaptureLayoutReplay();
            Require(crowdedWithNotice is { CurrentPage: 0, Pages: [{ Slots: var crowded }] } &&
                    crowdedBaseline.Pages is [{ Slots: var previous }] &&
                    crowded.Select(slot => slot.Subject).SequenceEqual(previous.Select(slot => slot.Subject)) &&
                    crowded.Zip(previous).All(pair => !pair.First.Preview || pair.Second.Preview) &&
                    CardButtons(window).All(card => card.CommandParameter is BoardCard item && AssignmentMetadataVisible(card, item)) &&
                    !model.NoticeCenterOpen,
                "Six crowded assignments stay on one page with unchanged reading order, readable dates, and no forced notice reader", checks);

            var crowdedSlots = crowdedWithNotice.Pages[0].Slots;
            var fullSubjects = crowdedSlots.Where(slot => !slot.Preview).Select(slot => slot.Subject).ToArray();
            var displayedCards = CardButtons(window).ToArray();
            var fullCards = displayedCards.Where(button => fullSubjects.Contains(((BoardCard)button.CommandParameter!).SubjectId)).ToArray();
            Require(fullCards.Length >= homework.Length && fullCards.Length == fullSubjects.Length &&
                    displayedCards.Select(button => ((BoardCard)button.CommandParameter!).SubjectId)
                        .SequenceEqual(crowdedSlots.Select(slot => slot.Subject)) &&
                    fullCards.All(button =>
                    {
                        var item = (BoardCard)button.CommandParameter!;
                        var paragraphs = VisibleText(button).Where(label => label.Classes.Contains("homework-paragraph")).ToArray();
                        return paragraphs.Select(label => label.Text).SequenceEqual(item.Body.Split("\n\n")) &&
                            paragraphs.All(label => label.FontSize >= 18 && label.TranslatePoint(default, button) is { } point &&
                                point.Y >= -1 && point.Y + label.TextLayout.Height <= button.Bounds.Height + 1 &&
                                label.TextLayout.TextLines.All(line => !line.HasOverflowed));
                    }) && UnexpectedBodyBreaks(window) == 0,
                "The crowded board displays its complete assignments in order at 18 DIP or larger without losing or clipping body text", checks);

            var crowdedNoticeAction = board.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "ReadInlineSchoolNotice" &&
                button.CommandParameter is SchoolNotice notice && notice.Id == urgent.Id)
                ?? BoardNotice(window, model, urgent.Id);
            var noticeBounds = WithinWindow(crowdedNoticeAction);
            Require(noticeBounds.Width >= 44 && noticeBounds.Height >= 44 &&
                    noticeBounds.Left >= 0 && noticeBounds.Top >= 0 && noticeBounds.Right <= window.ClientSize.Width + 1 &&
                    noticeBounds.Bottom <= window.ClientSize.Height + 1 &&
                    VisibleText(crowdedNoticeAction).Any(label =>
                        IsCompleteText([label], urgent.Title) || Text(label).StartsWith(firstSentence, StringComparison.Ordinal)) &&
                    crowdedNoticeAction.Focus(NavigationMethod.Tab),
                "The long notice stays visible and keyboard-accessible on the crowded board or its notice band", checks);
            await Snapshot(window, output, "13-inline-notice-crowded.png");

            await Invoke(crowdedNoticeAction);
            await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
            Require(model.SelectedNotice?.Id == urgent.Id && GetReader(window).Body.Text == original,
                "One action on the crowded board opens the exact long notice", checks);
            await Invoke(Named<Button>(window, "CloseNotices"));
            await WaitForNotice(() => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
            Require(board.CaptureLayoutReplay() is { CurrentPage: 0, Pages: [{ Slots: var returned }] } &&
                    returned.SequenceEqual(crowdedSlots) && FocusedNoticeId(window) == urgent.Id,
                "Returning from the long notice restores focus and the same six assignments", checks);

            var longUnbrokenNotice = urgent with { Body = new string('文', 6000), Revision = 3 };
            feed.Rows = [longUnbrokenNotice];
            feed.Homework = [];
            await Poll(model, () => model.AllCards.Count == 0 && model.Notices is [{ Revision: 3 }]);
            await WaitForLayout();
            var noticeOnly = WithinWindow(InlineNotice());
            Require(noticeOnly.Height >= board.Bounds.Height - 1 &&
                    VisibleText(InlineNotice()).Any(label => Text(label) == longUnbrokenNotice.Title) &&
                    !CardButtons(window).Any() && !board.GetVisualDescendants().OfType<TextBlock>()
                        .Any(label => label.IsEffectivelyVisible && label.Name == "BoardEmptyHeadline"),
                "The empty day gives a long notice the board and an explicit reader link even without a breakable sentence", checks);

            feed.BoardFeedUnavailable = true;
            await Invoke(Named<Button>(window, "BoardPreviousDate"));
            await WaitForNotice(() => !model.HasBoardForSelectedDate && model.ShowBoardSyncRetry);
            await WaitForLayout();
            Require(Named<TextBlock>(window, "BoardSyncTitle").Text == "暂未同步作业" &&
                    Named<Button>(window, "BoardSyncRetry").IsEffectivelyEnabled &&
                    !board.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.IsEffectivelyVisible && label.Name == "BoardEmptyHeadline"),
                "An unconfirmed day offers retry without a second empty-board headline", checks);
            Require(InlineNotice().IsEffectivelyVisible && WithinWindow(InlineNotice()).Height < noticeOnly.Height &&
                    Named<Button>(window, "ReadInlineSchoolNotice").CommandParameter is SchoolNotice { Revision: 3 },
                "An unconfirmed day keeps the active notice beside the status instead of looking like a confirmed empty day", checks);
            await Snapshot(window, output, "15-notice-only-unconfirmed-date.png");

            Control InlineNotice() => Named<Control>(window, "InlineSchoolNotice");

            Rect WithinWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

            void CheckSinglePage(Control notice, string context)
            {
                var labels = VisibleText(notice).ToArray();
                Require(!model.NoticeCenterOpen && notice.IsEffectivelyVisible &&
                        notice.GetVisualAncestors().Contains(board) &&
                        labels.Any(label => Text(label).StartsWith(firstSentence, StringComparison.Ordinal) &&
                            label.TextLayout.TextLines.Sum(line => line.Length) >= firstSentence.Length &&
                            label.TextLayout.TextLines.All(line => !line.HasCollapsed)) &&
                        labels.Any(label => Text(label).Contains("高二 4 班", StringComparison.Ordinal)) &&
                        labels.Any(label => Text(label).Contains("教务处", StringComparison.Ordinal)),
                    $"{context} shows an intact action sentence, scope and author on the board without opening a reader", checks);
                Require(board.CaptureLayoutReplay() is { CurrentPage: 0, Pages: [{ Slots: var slots }] } &&
                        slots.Count(slot => !slot.Preview) == homework.Length && slots.Length == homework.Length &&
                        CardButtons(window).All(card => card.CommandParameter is BoardCard item &&
                            AssignmentMetadataVisible(card, item)),
                    $"{context} keeps both complete assignments, deadlines and carry dates on one page", checks);
            }

            static bool AssignmentMetadataVisible(Button card, BoardCard item) =>
                IsCompleteText(VisibleText(card), item.BoardDeadline) &&
                VisibleText(card).Any(label => Text(label) == item.BoardBring &&
                    Text(label).Contains(item.Bring, StringComparison.Ordinal) &&
                    label.TextLayout.TextLines.Count > 0 && label.TextLayout.TextLines.All(line => !line.HasCollapsed));
        }

        async Task CheckRoomySchoolNotice(MainWindow window, BoardViewModel model, NoticeReadingFeed feed)
        {
            feed.Rows = [];
            feed.Homework = TrialBoard.Cards.Select(card =>
                new NoticeReadingFeed.HomeworkRow($"roomy-{card.SubjectId}", card.Subject, card.Body, true)).ToArray();
            await Poll(model, () => model.Notices.Count == 0 && model.AllCards.Count == feed.Homework.Length);
            await WaitForLayout();

            var surface = Named<ContentControl>(window, "BoardSurface");
            var spread = (BoardSpread)surface.Content!;
            var client = window.ClientSize;
            var target = new Size(1920, 1050);
            var targetSurface = new Size(target.Width - (client.Width - spread.Bounds.Width),
                target.Height - (client.Height - spread.Bounds.Height));
            var viewport = new Canvas();
            try
            {
                // Keep the original Win32 window size and measure the same production board at the target viewport.
                surface.Content = viewport;
                viewport.Children.Add(spread);
                spread.Width = targetSurface.Width;
                spread.Height = targetSurface.Height;
                model.Resize(target.Width, target.Height, keyboardOpen: false, keyboardInset: 0);
                var board = spread.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                await WaitForLayout();
                await WaitForNotice(() => !board.IsBoardAnimating);
                Require(TopLevel.GetTopLevel(spread) == window && window.ClientSize == client &&
                        Math.Abs(spread.Bounds.Width - targetSurface.Width) <= 1 &&
                        Math.Abs(spread.Bounds.Height - targetSurface.Height) <= 1 &&
                        board.Bounds.Width >= 1800 && board.Bounds.Height >= 750,
                    $"Wide notice fixture uses a {board.Bounds.Width:g}×{board.Bounds.Height:g} DIP board without resizing the native window", checks);

                var (before, emptySize) = ReadFullBoard("Without a notice");
                var emptyHeight = board.Bounds.Height;
                CaptureWideBoard("16-roomy-homework-baseline.png");

                const string firstSentence = "请各班课代表把周练交到年级办公室。";
                // Compare short and long messages with the same strip. The empty state now gives
                // that space back to homework and can support a larger font.
                feed.Rows = [new("short", "本周作业收交安排", firstSentence, "URGENT")];
                await Poll(model, () => model.Notices is [{ Id: "short" }]);
                await WaitForLayout();
                await WaitForNotice(() => !board.IsBoardAnimating);
                var (_, beforeSize) = ReadFullBoard("With the short notice");
                Require(emptyHeight > board.Bounds.Height && emptySize >= beforeSize && beforeSize >= 30,
                    "An empty band increases available room, and a notice keeps six complete assignments at 30 DIP or above", checks);
                const string id = "roomy-urgent";
                var urgent = new NoticeReadingFeed.NoticeRowData(id, "本周作业收交安排", firstSentence + "\n\n" +
                    string.Join("\n\n", Enumerable.Range(1, 24)
                        .Select(i => $"第 {i} 项，请按班级与科目分开整理补交的材料。")), "URGENT");
                feed.Rows = [urgent];
                await Poll(model, () => model.Notices is [{ Id: id }]);
                await WaitForLayout();
                await WaitForNotice(() => !board.IsBoardAnimating);

                CaptureWideBoard("17-roomy-homework-with-notice.png");
                var (after, afterSize) = ReadFullBoard("With the long notice");
                Require(after.Select(slot => slot.Subject).SequenceEqual(before.Select(slot => slot.Subject)),
                    "The long notice keeps the six wide-board assignments in their original order", checks);

                var inline = Named<Control>(window, "InlineSchoolNotice");
                var action = Named<Button>(window, "ReadInlineSchoolNotice");
                windows["roomy-school-notice"] = new
                {
                    native = WindowSize(window), target, board = board.Bounds.Size,
                    homeworkBodyBeforeDip = emptySize, homeworkBodyWithShortNoticeDip = beforeSize, homeworkBodyWithNoticeDip = afterSize,
                    notice = new Rect(inline.TranslatePoint(default, board)!.Value, inline.Bounds.Size)
                };
                Require(VisibleText(BoardNotice(window, model, id)).Any(label => IsCompleteText([label], urgent.Title)) &&
                        VisibleText(inline).Any(label => Text(label).StartsWith(firstSentence, StringComparison.Ordinal) &&
                            label.TextLayout.TextLines.Sum(line => line.Length) >= firstSentence.Length &&
                            label.TextLayout.TextLines.All(line => !line.HasCollapsed && !line.HasOverflowed)) &&
                        action.CommandParameter is SchoolNotice item && item.Id == id && !model.NoticeCenterOpen,
                    "The wide board shows the notice title and complete action sentence without opening a reader", checks);
                Require(afterSize >= beforeSize,
                    $"The long notice keeps the six full assignments at their original minimum body size ({beforeSize:g} → {afterSize:g} DIP)", checks);

                Require(action.Focus(NavigationMethod.Tab), "The wide-board notice has a keyboard-focusable original reader action", checks);
                await Invoke(action);
                await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                Require(model.SelectedNotice?.Id == id && GetReader(window).Body.Text == urgent.Body,
                    "One action on the wide board opens the exact long notice", checks);
                await Invoke(Named<Button>(window, "CloseNotices"));
                await WaitForNotice(() => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                Require(FocusedNoticeId(window) == id &&
                        board.CaptureLayoutReplay() is { CurrentPage: 0, Pages: [{ Slots: var returned }] } &&
                        returned.SequenceEqual(after),
                    "Closing the wide-board notice restores focus and the same six assignments", checks);

                (ReplaySlot[] Slots, double MinimumBodyDip) ReadFullBoard(string context)
                {
                    var replay = board.CaptureLayoutReplay();
                    var cards = CardButtons(window).ToArray();
                    var sizes = new List<double>();
                    Require(replay.CurrentPage == 0 && replay.Pages.Length == 1 && cards.Length == feed.Homework.Length &&
                            replay.Pages[0].Slots.Length == cards.Length && replay.Pages[0].Slots.All(slot => !slot.Preview),
                        $"{context}: all six wide-board assignments fit in full on one page", checks);
                    foreach (var card in cards)
                    {
                        var assignment = (BoardCard)card.CommandParameter!;
                        var labels = VisibleText(card).ToArray();
                        var paragraphs = labels.Where(label => label.Classes.Contains("homework-paragraph")).ToArray();
                        Require(paragraphs.Select(label => label.Text).SequenceEqual(assignment.Body.Split("\n\n")) &&
                                IsCompleteText(labels, assignment.BoardDeadline) &&
                                labels.Any(label => Text(label) == assignment.BoardBring &&
                                    label.TextLayout.TextLines.Count > 0 &&
                                    label.TextLayout.TextLines.All(line => !line.HasCollapsed && !line.HasOverflowed)),
                            $"{context}: {assignment.Subject} retains its full text, deadline and carry date", checks);
                        sizes.AddRange(paragraphs.Select(label => label.FontSize));
                    }
                    Require(UnexpectedBodyBreaks(window) == 0 && sizes.Count > 0,
                        $"{context}: measured wide-board paragraphs fit without clipping", checks);
                    return (replay.Pages[0].Slots, sizes.Min());
                }

                void CaptureWideBoard(string filename)
                {
                    double scale = window.RenderScaling;
                    var pixels = new PixelSize((int)Math.Ceiling(spread.Bounds.Width * scale),
                        (int)Math.Ceiling(spread.Bounds.Height * scale));
                    using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
                    bitmap.Render(spread);
                    bitmap.Save(Path.Combine(output, filename), new PngBitmapEncoderOptions());
                }
            }
            finally
            {
                viewport.Children.Remove(spread);
                spread.ClearValue(Control.WidthProperty);
                spread.ClearValue(Control.HeightProperty);
                surface.Content = spread;
                model.Resize(client.Width, client.Height, keyboardOpen: false, keyboardInset: 0);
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
            model.ResetNoticeNextRead();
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

        static Button BoardNotice(Window window, BoardViewModel model, string id) => window.GetVisualDescendants().OfType<NoticeStrip>()
            .Where(strip => strip.IsEffectivelyVisible).SelectMany(strip => strip.GetVisualDescendants().OfType<Button>())
            .Single(row => row.IsEffectivelyVisible && row.Command == model.OpenNoticeFromBoardCommand &&
                row.CommandParameter is SchoolNotice item && item.Id == id);

        static void Press(InputElement focused, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
            focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
    }

    private sealed class NoticeReadingFeed : HttpMessageHandler
    {
        internal sealed record NoticeRowData(string Id, string Title, string Body, string Priority,
            int Revision = 1, DateTimeOffset? ExpiresAt = null);
        internal sealed record HomeworkRow(string Id, string Subject, string Body, bool WithPreparation);

        internal NoticeRowData[] Rows { get; set; } =
        [
            new("a", "通知 A", LongText("A", 46), "IMPORTANT"),
            new("b", "通知 B", LongText("B", 52), "NORMAL")
        ];
        private readonly DateTimeOffset _publishedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        private int _reads;
        internal int Reads => Volatile.Read(ref _reads);
        internal HomeworkRow[] Homework { get; set; } = [];
        internal bool BoardFeedUnavailable { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/v2/classroom-screens/session")
                return Success(new { publicationReceiptLookup = false });
            if (uri.AbsolutePath != "/api/v2/classroom-screens/feed" || request.Method != HttpMethod.Get)
                throw new InvalidOperationException($"Unexpected request in notice reading check: {uri.AbsolutePath}");

            Interlocked.Increment(ref _reads);
            if (BoardFeedUnavailable) throw new HttpRequestException("School board fixture is offline.");
            string? boardDate = System.Web.HttpUtility.ParseQueryString(uri.Query)["boardDate"];
            object[] targets = [new { workspaceId = "scope", workspace = new { name = "高二 4 班" } }];
            IEnumerable<object> items = Rows.Select(row => new
            {
                row.Id, row.Title, row.Priority, row.Revision, row.ExpiresAt,
                type = "NOTICE", status = "PUBLISHED", content = row.Body, publishAt = _publishedAt,
                author = new { name = "教务处" }, targets
            });
            items = items.Concat(Homework.Select(row => new
            {
                row.Id, type = "ASSIGNMENT", status = "PUBLISHED", boardDate,
                content = row.Body, publishAt = _publishedAt,
                dueAt = row.WithPreparation ? (DateTimeOffset?)_publishedAt.AddDays(1) : null,
                contentJson = row.WithPreparation ? new { preparation = new { text = "实验记录本", date = boardDate } } : null,
                subject = new { id = row.Subject, name = row.Subject }, targets
            }));
            return Success(new
            {
                boardDate,
                generatedAt = DateTimeOffset.UtcNow,
                workspaceIds = new[] { "scope" },
                nextAfterId = (string?)null,
                items
            });
        }

        private static string LongText(string name, int count) =>
            string.Join("\n", Enumerable.Range(1, count).Select(line => $"{name} 通知第 {line} 条 · 请按本条原文执行。"));

        private static Task<HttpResponseMessage> Success(object data) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data }) });
    }
}
