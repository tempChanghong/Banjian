using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    // The first school feed replaces the demo surface. On a cold start the visual tree can
    // already have the final bounds while InputHitTest still returns the empty presenter.
    private static Task WaitForBoardHitTest(Window window) => WaitForNotice(() =>
    {
        var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
        var hit = window.InputHitTest(BoundsIn(board, window).Center) as Visual;
        return hit == board || hit?.GetVisualAncestors().Contains(board) == true;
    }, timeoutSeconds: 3);

    private static Rect[] CheckDockAlignment(Window window, List<string> checks)
    {
        var dock = Named<Control>(window, "BoardDock");
        string[] ids = ["RecallDock", "BoardModeOnePage", "BoardModeDistance", "OpenPreparations", "BoardToday", "OpenEntry"];
        var buttons = ids.Select(id => Named<Button>(window, id)).ToArray();
        var baselines = buttons.Select(button =>
        {
            var label = VisibleText(button).Single();
            return BoundsIn(label, dock).Y + label.TextLayout.TextLines.Single().Baseline;
        }).ToArray();
        var icons = dock.GetVisualDescendants().OfType<ClassroomIcon>().Where(i => i.IsEffectivelyVisible);
        double pixel = 1 / window.RenderScaling;
        Require(baselines.Max() - baselines.Min() <= pixel + .01 &&
                icons.All(icon => Math.Abs(BoundsIn(icon, dock).Center.Y - dock.Bounds.Height / 2) <= pixel + .01) &&
                buttons.All(button => button.Bounds is { Width: >= 48, Height: >= 48 }),
            $"{window.ClientSize.Width}: dock text baselines within one pixel ({string.Join(", ", baselines.Select(y => y.ToString("F1")))}) and icons centered", checks);
        foreach (var tab in buttons.Where(b => b.Classes.Contains("board-mode-button")))
        {
            var label = VisibleText(tab).Single();
            var line = tab.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("mode-indicator"));
            Require(AutomationProperties.GetName(tab) == Text(label) &&
                    BoundsIn(line, tab).Top > BoundsIn(label, tab).Bottom &&
                    (line.Background is ISolidColorBrush { Color.A: > 0 }) == tab.Classes.Contains("active"),
                $"{Text(label)} has a matching name and a separate selection underline", checks);
        }
        return buttons.Select(button => BoundsIn(button, dock)).ToArray();
    }

    private static async Task CheckNarrowMasthead(Window window, string output, List<string> checks)
    {
        var spread = (BoardSpread)Named<ContentControl>(window, "BoardSurface").Content!;
        var name = spread.FindControl<TextBlock>("BoardClass")!;
        var date = spread.FindControl<TextBlock>("BoardMastheadDate")!;
        var clock = spread.FindControl<TextBlock>("BoardClock")!;
        var original = (name.Text, DateFont: date.FontFamily, ClockFont: clock.FontFamily);
        void Check(bool longName)
        {
            var time = BoundsIn(clock, spread);
            var day = BoundsIn(date, spread);
            var group = BoundsIn(name, spread);
            Require(clock.Text == "23:59" && time.Right <= spread.Bounds.Width - 7 &&
                group.Width > 0 && group.Right + 8 <= day.Left && day.Right < time.Left &&
                name.TextLayout.TextLines.Any(l => l.HasCollapsed) == longName &&
                new[] { date, clock }.All(t => t.TextLayout.TextLines.All(l => !l.HasCollapsed && !l.HasOverflowed)),
                $"420: class, date and 23:59 fit with a right inset (long name and fallback: {longName})", checks);
        }

        Check(false);
        name.SetCurrentValue(TextBlock.TextProperty, "高二年级物理化学联合实验教学班（四班）");
        date.FontFamily = clock.FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        await WaitForLayout();
        Check(true);
        foreach (int percent in new[] { 100, 125, 150 })
        {
            double dpi = 96 * percent / 100d;
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(spread.Bounds.Size, percent / 100d), new Vector(dpi, dpi));
            bitmap.Render(spread);
            bitmap.Save(Path.Combine(output, $"narrow-fallback-{percent}.png"), new PngBitmapEncoderOptions());
        }
        name.SetCurrentValue(TextBlock.TextProperty, original.Text);
        date.FontFamily = original.DateFont;
        clock.FontFamily = original.ClockFont;
        await WaitForLayout();
    }

    private sealed class MidnightClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2030, 11, 30, 15, 59, 0, TimeSpan.Zero);
        private long _offset;
        public override long GetTimestamp() => base.GetTimestamp() + _offset;
        public void ExpireCache() => _offset += 300 * TimestampFrequency;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static int ReviewSchoolBoard(string output, bool touch)
    {
        Directory.CreateDirectory(output);
        string root = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        AppBuilder.Configure(() => new App { Profile = root }).UseBoardDesktop().SetupWithoutStarting();
        var checks = new List<string>();
        using var stop = new CancellationTokenSource();
        var clock = new MidnightClock();
        bool truncated = false, passed = false;
        string[] extra = [];
        bool corrected = false;
        var feed = new EntryReceiptFeed
        {
            EditBaseline = EditFixtureBaseline.WithPreparation,
            ReportedClassName = "高二（4）班"
        };
        feed.BoardResponse = Board;
        using var http = new HttpClient(feed);
        var client = new SchoolNoticeClient(http, clock);
        new SchoolNoticeProfile(root).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
            new("token-original", "original", "school", "原试验屏")));
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (touch) Require(!CloakWindows && InitializeTouchInjection(1, 3), "Touch checks require an interactive desktop", checks);
                await Verify(840, 600);
                await Verify(1280, 720);
                passed = true;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { stop.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return passed ? 0 : 1;

        object Board(string date)
        {
            var tomorrow = DateOnly.Parse(date).AddDays(1).ToString("yyyy-MM-dd");
            object Reminder(string id) => new
            {
                id, type = "ASSIGNMENT", status = "PUBLISHED", boardDate = DateOnly.Parse(date).AddDays(-1).ToString("yyyy-MM-dd"),
                subject = new { id = "art", name = "美术" }, content = "跨日正文不可读", publishAt = clock.Now.AddMinutes(-1),
                contentJson = new { preparation = new { text = corrected && id == "3" ? "第 3 组改带水粉颜料" : $"第 {id} 组带素描本和铅笔", date = tomorrow } },
                targets = new[] { new { workspaceId = "art-group", workspace = new { type = "COURSE_GROUP", name = "美术走班" } } }
            };
            object[] items = truncated ? [] : [
                feed.EditPublication(EditFixtureBaseline.WithPreparation, date),
                feed.EditPublication(EditFixtureBaseline.WithPreparation, date, "edit-second"),
                new {
                    id = "preparations", type = "ASSIGNMENT", status = "PUBLISHED", boardDate = date,
                    subject = new { id = "physics", name = "物理" }, content = "画出小车的速度与时间关系图。",
                    publishAt = clock.Now.AddMinutes(-1), dueAt = clock.Now.AddHours(9),
                    targets = new[] { new { workspaceId = "group", workspace = new { type = "COURSE_GROUP", name = "实验 A 班" } } }
                },
                new {
                    id = "art", type = "ASSIGNMENT", status = "PUBLISHED", boardDate = DateOnly.Parse(date).AddDays(-1).ToString("yyyy-MM-dd"),
                    subject = new { id = "art", name = "艺术与设计综合实践" }, content = "跨日正文不可读", publishAt = clock.Now.AddMinutes(-1),
                    contentJson = new { preparation = new { text = "水彩笔、画纸", date = tomorrow } },
                    targets = new[] { new { workspaceId = "art-group", workspace = new { type = "COURSE_GROUP", name = "美术走班 A 组" } } }
                },
                .. extra.Select(Reminder)
            ];
            return new { boardDate = date, generatedAt = clock.Now, workspaceIds = new[] { "room", "group", "art-group" },
                nextAfterId = (string?)null, includesPreparations = true, total = 4 + extra.Length, items };
        }

        async Task Verify(int width, int height)
        {
            var (window, model) = await Open(root, width, height, BoardPresentation.Spread, client, schoolClock: clock);
            Task Press(Button target) => touch ? TapReaderControl(window, target) : Invoke(target);
            try
            {
                if (touch)
                {
                    window.Activate();
                    await WaitForNotice(() => GetForegroundWindow() == window.TryGetPlatformHandle()?.Handle);
                }
                await WaitForNotice(() => model.AllCards.Count == 3 && model.AllCards.Count(model.CanEditBoardCard) == 2);
                await WaitForLayout();
                var entry = Named<Button>(window, "OpenEntry");
                Require(model.ClockText == "23:59" && model.BoardDockDate == "11/30" &&
                    BoundsIn(entry, window).Right <= window.ClientSize.Width + 1 && CardButtons(window).Count() == 3,
                    $"{width}: visible school board uses UTC+8 and keeps its entry action on screen", checks);
                await WaitForBoardHitTest(window);
                CheckActionClearance(window, checks);
                var initialDock = CheckDockAlignment(window, checks);
                await Snapshot(window, output, $"board-{width}.png");
                var materials = Named<Button>(window, "OpenPreparations");
                var spread = window.GetVisualDescendants().OfType<BoardSpread>().Single();
                var total = spread.FindControl<TextBlock>("PreparationTotal")!;
                Require(model.PreparationLabel == "需带提醒 3 条" && AutomationProperties.GetName(materials) == model.PreparationLabel &&
                        Text(total).Contains("11月30日起") && Text(total).Contains("有 3 条需带提醒") &&
                        !Text(total).Contains('·') && (width < 1080 || total.Bounds.Width > 0),
                    "Cross-day reminders show the earliest carrying date and a record count", checks);
                await Press(materials);
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                var lines = VisibleText(Named<ScrollViewer>(window, "DetailReader")).Select(Text).ToArray();
                Require(lines.Count(s => s == "直尺") == 2 && lines.Count(s => s == "11月30日") == 1 &&
                        lines.Contains("12月1日") && lines.Contains("美术走班 A 组") &&
                        lines.Contains("水彩笔、画纸") && lines.Contains("来自11月29日的作业") &&
                        lines.All(s => !s.Contains("跨日正文")) && !model.ShowDetailHistory && !model.ShowReadingSteps,
                    "The reader groups every original reminder by day without exposing unrelated homework", checks);
                await Snapshot(window, output, $"preparations-{width}.png");
                Require(!Named<Button>(window, "DetailEdit").IsEffectivelyVisible, "Materials are never an edit destination", checks);
                await Press(Named<Button>(window, "ReturnFromAssignmentDetail"));
                await WaitForLayout();
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                Require(materials.IsFocused, "the reader restores focus to the materials button", checks);
                if (width >= 1080)
                {
                    var summary = BoundsIn(total, window);
                    var editDock = Named<Button>(window, "OpenBoardEdits");
                    Require(BoundsIn(editDock, window).Right < BoundsIn(entry, window).Left &&
                            editDock.Bounds.Height >= 48 && entry.GetVisualDescendants().OfType<ClassroomIcon>().Single().Data == ClassroomIcon.Add,
                        "Modify precedes the primary add action in the right corner", checks);
                    await Press(editDock);
                    await WaitForNotice(() => !window.IsQuickEntryAnimating);
                    var back = Named<Button>(window, "ReturnToEntry");
                    Require(model.PickingExisting && !model.Editing && !model.CanPublishLive && model.EditOptions.Count == 2 &&
                        back.IsFocused && Equals(back.Content, "返回作业板"), "Direct edit lists only authorized publications and skips new entry", checks);
                    await Press(back);
                    await WaitForNotice(() => !window.IsQuickEntryAnimating && editDock.IsFocused);
                    Require(!model.EntryOpen && !model.PickingExisting, "Direct picker returns to its dock opener", checks);
                    await Recall(true);
                    Require(BoundsIn(entry, window).Right < BoundsIn(editDock, window).Left,
                        "Left docking keeps add outermost with edit next to it", checks);
                    CheckDockAlignment(window, checks);
                    await Snapshot(window, output, $"board-{width}-left.png");
                    await Recall(false);
                    Require(BoundsIn(total, window) == summary, "Moving back restores the exact reminder position", checks);
                }

                async Task Recall(bool left)
                {
                    var recall = Named<Button>(window, "RecallDock");
                    var dock = Named<Control>(window, "BoardDock");
                    await Invoke(recall);
                    var first = BoundsIn(left ? entry : recall, dock);
                    var last = BoundsIn(left ? recall : entry, dock);
                    Require(model.DockLeft == left && Math.Abs(first.Left) < 1 &&
                        Math.Abs(last.Right - dock.Bounds.Width) < 1 && first.Right + 4 <= last.Left &&
                        !model.EntryOpen && !model.NoticeCenterOpen,
                        $"{window.ClientSize.Width}: recall moves entry to the requested corner without opening it", checks);
                    var controls = dock.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Focusable)
                        .OrderBy(b => BoundsIn(b, dock).Left).ToArray();
                    foreach (var (a, b) in controls.Zip(controls.Skip(1)))
                    {
                        var next = window.FocusManager!.FindNextElement(NavigationDirection.Next, new FindNextElementOptions { FocusedElement = a });
                        Require(BoundsIn(a, dock).Right <= BoundsIn(b, dock).Left && next == b,
                            $"Tab from {AutomationProperties.GetAutomationId(a)} reaches {AutomationProperties.GetAutomationId(b)} in screen order", checks);
                    }
                }

                if (width == 840)
                {
                    await Invoke(Named<Button>(window, "BoardModeDistance"));
                    Require(CheckDockAlignment(window, checks).SequenceEqual(initialDock),
                        "Switching modes leaves dock targets in place", checks);
                    Require(model.BoardDistanceActive && BoundsIn(entry, window).Right <= window.ClientSize.Width + 1,
                        "distance mode keeps the action row within the compact window", checks);
                    var distance = CardButtons(window).First(button => button.Command == model.OpenCardCommand);
                    var exact = (BoardCard)distance.CommandParameter!;
                    await Press(distance);
                    await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
                    Require(model.EditorText == exact.Body && !model.HasDetail && feed.Attempts.Length == 0,
                        "Distance mode opens the exact original without a new publication", checks);
                    await Invoke(Named<Button>(window, "LiveCloseEditor"));
                    await WaitForNotice(() => !window.IsQuickEntryAnimating);
                    Require(CardButtons(window).Any(button => button.IsFocused && Equals(button.CommandParameter, exact)),
                        "Closing the editor returns focus to the distance-mode body", checks);
                    await Invoke(Named<Button>(window, "BoardModeOnePage"));
                    window.MinWidth = 420;
                    window.MinHeight = 280;
                    await ResizeTestViewport(window, 420, 360, CloakWindows);
                    await WaitForBoardHitTest(window);
                    CheckActionClearance(window, checks);
                    await CheckNarrowMasthead(window, output, checks);
                    await Snapshot(window, output, "board-420.png");
                    Require(CardButtons(window).Count() == 3 &&
                        VisibleText(window).Count(t => Text(t).Contains("另有选做、需带")) == 2,
                        "Both compact reading links retain their reminders beside the actions on one page", checks);
                    var math = CardButtons(window).Where(button => button.CommandParameter is BoardCard { Subject: "数学" }).ToArray();
                    Require(math.Length == 2 && math.Select((button, index) =>
                    {
                        string number = $"第 {index + 1} 条";
                        return button.Command == model.OpenDetailCommand &&
                            window.GetVisualDescendants().OfType<Button>().Any(action => action.IsEffectivelyVisible &&
                                action.Command == model.OpenCardCommand && Equals(action.CommandParameter, button.CommandParameter)) &&
                            VisibleText(button).Any(t => Text(t).Contains(number)) &&
                            AutomationProperties.GetName(button)?.Contains(number) == true &&
                            window.GetVisualDescendants().OfType<Button>().Where(action => action.IsEffectivelyVisible &&
                                action.Classes.Contains("homework-card-action") && Equals(action.CommandParameter, button.CommandParameter))
                                .All(action => AutomationProperties.GetName(action)?.Contains(number) == true);
                    }).All(found => found), "the narrow overview distinguishes both math publications without opening them", checks);
                    var more = Named<Button>(window, "DockTools");
                    Require(materials.IsEffectivelyVisible && BoundsIn(materials, window).Width >= 48 &&
                            BoundsIn(materials, window).Right <= BoundsIn(more, window).Left,
                        "420: the book bag keeps its own touch target without overlapping More", checks);
                    Require(BoundsIn(more, window).Left >= 0 && BoundsIn(entry, window).Right <= window.ClientSize.Width + 1,
                        "compact actions stay on screen", checks);
                    await Recall(true);
                    await Snapshot(window, output, "board-420-left.png");
                    var menu = (Flyout)more.Flyout!;
                    menu.ShowAt(more);
                    await WaitForLayout();
                    var content = (Control)menu.Content!;
                    var editFromTools = content.GetVisualDescendants().OfType<Button>()
                        .Single(b => AutomationProperties.GetAutomationId(b) == "ToolsEditHomework");
                    await Invoke(editFromTools);
                    await WaitForNotice(() => model.PickingExisting && !window.IsQuickEntryAnimating);
                    await Snapshot(window, output, "edit-420-left.png");
                    Require(!menu.IsOpen && model.EditOptions.Count == 2 && model.Back(),
                        "420: More opens authorized edits and Back closes the picker", checks);
                    await WaitForNotice(() => !window.IsQuickEntryAnimating && more.IsFocused);
                    menu.ShowAt(more);
                    await WaitForLayout();
                    var list = content.GetVisualDescendants().OfType<Button>()
                        .Single(b => AutomationProperties.GetAutomationId(b) == "ToolsPreparations");
                    await Invoke(list);
                    await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                    Require(model.Detail == model.PreparationDetail && !menu.IsOpen, "More opens the same read-only list", checks);
                    var reader = Named<ScrollViewer>(window, "DetailReader");
                    var day = Named<TextBlock>(window, "PreparationDay");
                    var previousItem = VisibleText(reader).Last(t => Text(t) == "直尺");
                    var body = previousItem.GetVisualAncestors().OfType<PreparationRowPanel>().Single();
                    double boundary = BoundsIn(body, window.FindControl<StackPanel>("DetailContent")!).Bottom;
                    reader.Offset = new Vector(0, boundary - model.ReaderNoteSize);
                    await WaitForLayout();
                    Require(day.IsEffectivelyVisible && day.Text == "11月30日",
                        "A readable last line still belongs to the previous day", checks);
                    reader.Offset = new Vector(0, boundary - 1);
                    await WaitForLayout();
                    Require(Math.Abs(reader.Offset.Y - (boundary - 1)) < 1 && !day.IsEffectivelyVisible,
                        "A clipped tail of the previous day cannot label the next day's visible heading", checks);
                    reader.ScrollToEnd();
                    await WaitForLayout();
                    var subject = VisibleText(reader).Single(t => Text(t) == "艺术与设计综合实践");
                    var group = VisibleText(reader).Single(t => Text(t) == "美术走班 A 组");
                    await Snapshot(window, output, "preparations-420-left.png");
                    Require(!day.IsEffectivelyVisible, "The last date is shown only once at the end of the list", checks);
                    Require(subject.TextLayout.TextLines.Count == 1 &&
                            BoundsIn(subject, reader).Bottom <= BoundsIn(group, reader).Top &&
                            BoundsIn(VisibleText(reader).First(t => Text(t) == "数学"), reader).Right <
                            BoundsIn(VisibleText(reader).First(t => Text(t) == "直尺"), reader).Left,
                        "A long subject takes one full line while short subjects keep their shared column", checks);
                    model.CloseDetailCommand.Execute(null);
                    await WaitForNotice(() => !window.IsReadingOverlayAnimating && more.IsFocused);
                    menu.ShowAt(more);
                    await WaitForLayout();
                    var notices = content.GetVisualDescendants().OfType<Button>()
                        .Single(b => AutomationProperties.GetAutomationId(b) == "ToolsNotices");
                    await Invoke(notices);
                    await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                    await Invoke(Named<Button>(window, "CloseNotices"));
                    await WaitForNotice(() => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                    Require(!menu.IsOpen && more.IsFocused, "Compact notices return focus to More on the chosen side", checks);
                    await Recall(false);
                    await Press(materials);
                    await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                    Require(reader.Offset.Y > 0 && Math.Abs(reader.Offset.Y + reader.Viewport.Height - reader.Extent.Height) < 1,
                        "The book bag resumes the same list previously read through More", checks);
                    model.CloseDetailCommand.Execute(null);
                    await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                    await Invoke(CardButtons(window).Single(b => b.CommandParameter is BoardCard { RecordId: "preparations" }));
                    await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                    Require(reader.Offset.Y < 1 && !day.IsEffectivelyVisible && AutomationProperties.GetName(reader) == "作业全文",
                        "A publication named preparations never inherits the list's position or date", checks);
                    model.CloseDetailCommand.Execute(null);
                    await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                    await Press(materials);
                    await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                    Require(reader.Offset.Y > 0 && AutomationProperties.GetName(reader) == "需带清单",
                        "Reading an assignment with a colliding ID does not overwrite the list's position", checks);

                    async Task RefreshReminders(params string[] ids)
                    {
                        extra = ids;
                        model.RefreshNoticesCommand.Execute(null);
                        await WaitForNotice(() => model.PreparationCount == ids.Length + 3 && model.RefreshNoticesCommand.CanExecute(null));
                        await WaitForLayout();
                    }

                    await RefreshReminders("2", "3", "4", "5");
                    await Press(Named<Button>(window, "ReadUpdatedFromStart"));
                    Require(reader.Offset.Y < 1 && !day.IsEffectivelyVisible, "From start clears the saved row and floating date", checks);
                    double ThirdGroup() => BoundsIn(VisibleText(reader).Single(t => Text(t).StartsWith("第 3 组")), reader).Top;
                    reader.Offset = new Vector(0, ThirdGroup() - 24);
                    await WaitForLayout();
                    var before = ThirdGroup();
                    double oldOffset = reader.Offset.Y;
                    Require(day.IsEffectivelyVisible && day.Text == "12月1日" && before is > 0 and < 40,
                        "While a day heading is above the viewport, its carrying date stays beside the title", checks);
                    await RefreshReminders("1", "2", "3", "4", "5");
                    Require(model.DetailUpdated && reader.Offset.Y > oldOffset && Math.Abs(ThirdGroup() - before) < 1,
                        "Adding an earlier reminder keeps the exact publication in place within repeated subject names", checks);
                    await Snapshot(window, output, "preparations-resumed.png");
                    await RefreshReminders("3", "4", "5");
                    Require(Math.Abs(ThirdGroup() - before) < 1,
                        "Moving the day heading onto the current item does not move its body", checks);
                    reader.Offset -= new Vector(0, 44);
                    await WaitForLayout();
                    Require(!day.IsEffectivelyVisible, "The inline date takes over when scrolled back into view", checks);
                    await RefreshReminders("2", "3", "4", "5");
                    Require(day.IsEffectivelyVisible && ThirdGroup() is > 0 and < 48,
                        "A moved date heading does not pull the previous reminder into view", checks);
                    reader.Offset += new Vector(0, 36);
                    await WaitForLayout();
                    corrected = true;
                    await RefreshReminders("2", "3", "4", "5", "6");
                    Require(ThirdGroup() > 0 && VisibleText(reader).Any(t => Text(t) == "第 3 组改带水粉颜料") &&
                            day.IsEffectivelyVisible && day.Text == "12月1日",
                        "A correction to the current reminder reveals its beginning with the right date", checks);
                    corrected = false;
                    await RefreshReminders("4", "5");
                    Require(reader.Offset.Y < 1 && !day.IsEffectivelyVisible, "Withdrawing the current item returns to the dated start", checks);
                    reader.Focus();
                    reader.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End });
                    await WaitForLayout();
                    Require(reader.Offset.Y > 0 && reader.IsFocused, "End moves within the current list without leaving the reader", checks);
                    reader.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                    await WaitForNotice(() => !model.HasDetail && !window.IsReadingOverlayAnimating);
                    Require(materials.IsFocused, "Escape returns to the book bag after a live refresh", checks);
                    await RefreshReminders();
                    await Press(materials);
                    await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                    Require(reader.Offset.Y < 1 && reader.IsFocused, "Changes while closed are read from the beginning on reopen", checks);
                    reader.ScrollToEnd();
                    await WaitForLayout();
                    clock.Now = clock.Now.AddMinutes(2);
                    model.RefreshSchoolDate();
                    await WaitForNotice(() => !model.HasDetail && !window.IsReadingOverlayAnimating && model.PreparationCount == 3);
                    Require(more.IsFocused && model.Preparations?.DateRange == "12月1日起" && model.BoardDockDate == "12/1",
                        "Midnight closes the old list, restores a stable dock target and loads the new carrying days", checks);
                    await Press(materials);
                    await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                    Require(reader.Offset.Y < 1 && !day.IsEffectivelyVisible, "A new board day starts at the top even with identical publication IDs", checks);
                    model.CloseDetailCommand.Execute(null);
                    clock.Now = clock.Now.AddMinutes(-2);
                    return;
                }
                var first = model.AllCards[0];
                var origin = ReaderFor(window, CardButtons(window).Single(b => Equals(b.CommandParameter, first)));
                await Invoke(origin);
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                await Invoke(Named<Button>(window, "NextReadingItem"));
                Require(model.Detail == model.AllCards[1] && !window.IsReadingOverlayAnimating && !model.EntryOpen,
                    "Next opens the next publication in place, including repeated subjects", checks);
                await Snapshot(window, output, "08-detail-steps.png");
                foreach (bool left in new[] { true, false })
                {
                    model.SetDockLeft(left);
                    await WaitForLayout();
                    var back = BoundsIn(Named<Button>(window, "ReturnFromAssignmentDetail"), window);
                    var prev = BoundsIn(Named<Button>(window, "PreviousReadingItem"), window);
                    var next = BoundsIn(Named<Button>(window, "NextReadingItem"), window);
                    Require((left ? back.Left : window.ClientSize.Width - back.Right) < 70 &&
                        window.ClientSize.Height - back.Bottom < 80 && back.Height >= 48 &&
                        prev.Right <= next.Left && (left ? back.Right <= prev.Left : next.Right <= back.Left) &&
                        Math.Abs(prev.Bottom - back.Bottom) < 2 && model.Detail == model.AllCards[1],
                        $"Detail stays open with ordered steps and reachable return (left={left})", checks);
                    if (left) await Snapshot(window, output, "13-detail-left.png");
                }
                await Invoke(Named<Button>(window, "PreviousReadingItem"));
                await Invoke(Named<Button>(window, "ReturnFromAssignmentDetail"));
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                Require(origin.IsFocused, "Moving between articles returns focus to the original board action", checks);
                await Invoke(origin);
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                await Invoke(Named<Button>(window, "NextReadingItem"));
                await Invoke(Named<Button>(window, "ReturnFromAssignmentDetail"));
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                Require(CardButtons(window).Any(button => Equals(button.CommandParameter, model.AllCards[1]) && ReaderFor(window, button).IsFocused),
                    "Closing on the second publication returns focus to that publication, including repeated subjects", checks);
                foreach (var card in model.AllCards.Where(c => c.Subject == "数学").ToArray())
                {
                    var body = CardButtons(window).Single(b => Equals(b.CommandParameter, card));
                    await Invoke(ReaderFor(window, body));
                    Require(model.Detail == card, "reading " + card.SubjectId, checks);
                    model.CloseDetailCommand.Execute(null);
                    await WaitForLayout();
                    Require(body.Command == model.OpenCardCommand, "Body edits the exact publication " + card.SubjectId, checks);
                    await Invoke(body);
                    await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
                    Require(model.EditorText == card.Body, "editing " + card.SubjectId, checks);
                    await Invoke(Named<Button>(window, "LiveCloseEditor"));
                }

                await Invoke(origin);
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                await Invoke(Named<Button>(window, "NextReadingItem"));
                await Invoke(Named<Button>(window, "NextReadingItem"));
                Require(!Named<Button>(window, "DetailEdit").IsEffectivelyVisible && model.DetailReadOnlyReason.Length > 0,
                    "A publication without edit access has no low edit button", checks);
                await Invoke(Named<Button>(window, "PreviousReadingItem"));
                var second = model.Detail!;
                var edit = Named<Button>(window, "DetailEdit");
                Require(edit.IsEffectivelyVisible && BoundsIn(edit, window).Center.X > width / 2 && edit.Bounds.Height >= 48,
                    "An editable publication carries a reachable edit action at the foot of the reader", checks);
                await Invoke(edit);
                await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft && !window.IsReadingOverlayAnimating);
                await WaitForLayout();
                Require(!model.HasDetail && model.EditorText == second.Body && Named<Control>(window, "LiveEntrySurface").IsKeyboardFocusWithin,
                    "Editing from the reader follows the second publication and retains input focus", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await WaitForNotice(() => !window.IsQuickEntryAnimating);
                await Recall(true);
                await Invoke(entry);
                await Invoke(SubjectButton(window, "数学"));
                const string fresh = "新作业草稿，不能覆盖旧作业";
                Named<TextBox>(window, "LiveAssignmentEditor").Text = fresh;
                await WaitForLayout();
                var picker = Named<Button>(window, "PickExisting");
                await Invoke(picker);
                Require(model.PickingExisting && model.EditOptions.Count == 2 &&
                    model.EditOptions.Select(row => row.Label).Distinct().Count() == 2 &&
                    model.EditOptions.All(row => row.Summary == row.Card.Body) &&
                    BoundsIn(Named<Button>(window, "ReturnToEntry"), window).Left < 54,
                    "The left picker distinguishes duplicate subjects and omits publications without edit access", checks);
                await Snapshot(window, output, "12-existing-left.png");
                await Invoke(Named<Button>(window, "ReturnToEntry"));
                Require(!model.PickingExisting && model.EditorText == fresh && picker.IsFocused,
                    "Returning to quick entry keeps the unpublished draft and restores the opener", checks);
                await Invoke(picker);
                var chosen = window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.CommandParameter is BoardViewModel.EditOption row && row.Card == second);
                await Invoke(chosen);
                await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
                Require(model.EditorText == second.Body && !model.PickingExisting,
                    "The side picker loads the selected original, never the new draft", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await WaitForNotice(() => !window.IsQuickEntryAnimating);
                await Invoke(entry);
                await Invoke(SubjectButton(window, "数学"));
                Require(model.EditorText == fresh, "New homework remains separate after editing an existing publication", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await WaitForNotice(() => !window.IsQuickEntryAnimating);
                await Press(Named<Button>(window, "OpenBoardEdits"));
                await WaitForNotice(() => !window.IsQuickEntryAnimating);
                await Snapshot(window, output, "edit-left.png");
                await Invoke(window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.CommandParameter is BoardViewModel.EditOption row && row.Card == second));
                await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
                await WaitForLayout();
                Require(model.EditorText == second.Body && !model.PickingExisting &&
                        Named<Control>(window, "LiveEntrySurface").IsKeyboardFocusWithin,
                    "Direct edit opens the selected existing publication, even with a stored draft", checks);
                var originalDate = model.LiveEntryDateText;
                clock.Now = clock.Now.AddMinutes(2);
                model.RefreshSchoolDate();
                await WaitForNotice(() => feed.LastFeedDate == "2030-12-01" && model.AllCards.Count == 3);
                Require(model.IsSchoolCardEditing && model.CanEditLiveDraft && model.EditorText == second.Body &&
                        model.LiveEntryDateText == originalDate,
                    "Midnight keeps an open publication editor on the original date while the board advances", checks);
                clock.Now = clock.Now.AddMinutes(-2);
                model.RefreshSchoolDate();
                await WaitForNotice(() => feed.LastFeedDate == "2030-11-30" && model.AllCards.Count == 3);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await WaitForNotice(() => !window.IsQuickEntryAnimating);
                await Invoke(entry);
                await Invoke(SubjectButton(window, "数学"));
                Require(model.EditorText == fresh, "Editing from the board preserves the new draft", checks);
                Named<TextBox>(window, "LiveAssignmentEditor").Text = "";
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await WaitForNotice(() => !window.IsQuickEntryAnimating);
                await Recall(false);

                await Invoke(Named<Button>(window, "OpenBoardEdits"));
                var staleOption = model.EditOptions[0];
                clock.Now = clock.Now.AddMinutes(2);
                model.RefreshSchoolDate();
                await WaitForNotice(() => feed.LastFeedDate == "2030-12-01" && model.AllCards.Count == 3 && !window.IsQuickEntryAnimating);
                Require(!model.EntryOpen && !model.PickingExisting && model.ShowBoardEditAction &&
                        !model.EditExistingCommand.CanExecute(staleOption),
                    "A direct picker closes at midnight and releases yesterday's workspace", checks);
                clock.Now = clock.Now.AddMinutes(-2);
                model.RefreshSchoolDate();
                await WaitForNotice(() => feed.LastFeedDate == "2030-11-30" && model.AllCards.Count == 3);
                truncated = true;
                model.RefreshNoticesCommand.Execute(null);
                await WaitForNotice(() => model.ShowBoardSyncRetry);
                Require(model.ShowBoardSyncInline && model.AllCards.Count == 3 && model.ShowPreparations,
                    "a truncated response preserves both parts of the last complete board", checks);
                await Invoke(Named<Button>(window, "BoardPreviousDate"));
                Require(model.PreparationCount is null && model.AllCards.Count == 0 && !materials.IsEffectivelyVisible,
                    "Switching dates while offline clears the other day's list and badge", checks);
                await Invoke(Named<Button>(window, "BoardToday"));
                await WaitForNotice(() => model.ShowBoardSyncInline && model.PreparationCount == 3);
                await Press(materials);
                await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                clock.ExpireCache();
                await WaitForNotice(() => model.BoardSyncTitle == "上次同步的作业" && !window.IsReadingOverlayAnimating);
                Require(!model.HasDetail && model.PreparationCount is null && !materials.IsEffectivelyVisible &&
                        Named<Button>(window, "DockTools").IsFocused,
                    "Expired reminders close the reader and restore focus to More", checks);
                Require(model.AllCards.Count == 3 && model.ShowBoardEditAction && model.OpenBoardEditsCommand.CanExecute(null) &&
                        model.AllCards.Count(model.CanEditBoardCard) == 2 && !model.CanPublishLive,
                    "Only the two scoped assignments remain editable locally without publishing rights", checks);
                await Invoke(Named<Button>(window, "BoardPreviousDate"));
                await WaitForNotice(() => feed.LastFeedDate == "2030-11-29" && model.ShowBoardSyncRetry);
                Require(model.BoardSyncTitle == "暂未同步作业" && !model.ShowPreparations && !model.HasDetail,
                    "An offline date with no data does not inherit another day's expired cache", checks);
                await Snapshot(window, output, "offline-previous.png");
                await Invoke(Named<Button>(window, "BoardToday"));
                Require(model.BoardSyncTitle == "上次同步的作业" && !model.ShowPreparations && model.AllCards.Count == 3,
                    "Returning offline restores only that day's homework, without expired reminders", checks);
                await Invoke(Named<Button>(window, "BoardPreviousDate"));
                truncated = false;
                await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                model.RefreshNoticesCommand.Execute(null);
                await WaitForNotice(() => !model.ShowBoardSyncRetry && model.RefreshNoticesCommand.CanExecute(null));
                Require(model.Preparations?.DateRange == "11月29日起" && model.PreparationCount == 3 &&
                        model.AllCards.Count == 3 && !model.HasDetail, "Reconnect restores only the selected date and leaves the old list closed", checks);
                await Invoke(Named<Button>(window, "BoardToday"));
                await WaitForNotice(() => feed.LastFeedDate == "2030-11-30" && model.AllCards.Count == 3);
                await Invoke(Named<Button>(window, "BoardPreviousDate"));
                await WaitForNotice(() => feed.LastFeedDate == "2030-11-29" && model.AllCards.Count == 3);
                await Invoke(Named<Button>(window, "BoardNextDate"));
                await WaitForNotice(() => feed.LastFeedDate == "2030-11-30" && model.AllCards.Count == 3);
                await Invoke(entry);
                await Invoke(SubjectButton(window, "数学"));
                Named<TextBox>(window, "LiveAssignmentEditor").Text = "换日保留";
                await Invoke(Named<Button>(window, "PickExisting"));
                var previousDay = model.EditOptions[0];
                clock.Now = clock.Now.AddMinutes(2);
                model.RefreshSchoolDate();
                await WaitForNotice(() => feed.LastFeedDate == "2030-12-01" && model.AllCards.Count == 3);
                Require(model.BoardDateIsToday && model.ClockText == "00:01" && model.EditorText == "换日保留" &&
                    model.EditableLiveSelection?.Scope.Date == new DateOnly(2030, 11, 30),
                    "returning by arrow follows today without retargeting the open draft", checks);
                Require(!model.PickingExisting && !model.ShowExistingAction && !model.EditExistingCommand.CanExecute(previousDay),
                    "A picker opened before midnight cannot act on a same-ID publication from the next board day", checks);
                var pinned = new BoardViewModel(root, client, null, clock, studyDate: new DateOnly(2030, 11, 29));
                Require(pinned.BoardDockDate == "11/29" && pinned.BoardDateContext == "自习指定",
                    "controlled study date is respected", checks);
            }
            finally { window.Close(); }
        }
    }
}
