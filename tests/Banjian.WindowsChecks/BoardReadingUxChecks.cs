using System.Net;
using System.Net.Http.Json;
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
    internal static int RunBoardReadingUx(string output, Func<AppBuilder, AppBuilder>? configure = null)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "board-reading-profile-" + Guid.NewGuid().ToString("N"));
        var builder = AppBuilder.Configure(() => new App { Profile = profile });
        if (configure is null) builder.UsePlatformDetect().SetupWithoutStarting();
        else configure(builder).SetupWithoutStarting();

        using var stop = new CancellationTokenSource();
        var checks = new List<(string Name, bool Passed, string Detail)>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await Run("UX09", CheckDeadlines);
                await Run("UX10/11", CheckReader);
                await Run("UX11 same ID refresh", CheckReaderRefresh);
                await Run("UX13", CheckMasthead);
                await Run("Ledger 1280×720", CheckLedgerReading);
            }
            finally
            {
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = checks.Count > 0 && checks.All(check => check.Passed) ? "PASSED" : "FAILED",
                    platform = configure is null ? "Win32" : "Avalonia Headless / Skia",
                    checks = checks.Select(check => new { check.Name, check.Passed, check.Detail })
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return checks.Count > 0 && checks.All(check => check.Passed) ? 0 : 1;

        async Task Run(string name, Func<Task> check)
        {
            try { await check(); }
            catch (Exception error) { Add(name, false, error.ToString()); }
        }

        void Add(string name, bool passed, string detail)
        {
            checks.Add((name, passed, detail));
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name} {detail}");
        }

        async Task CheckDeadlines()
        {
            BoardCard longGroup = new("test-physics-a", "物理", "", "请在练习本写下完整过程。",
                "星期五 08:30 前", Group: "（走班高二物理第一和高二物理第二教学组）");
            BoardCard other = new("test-physics-b", "物理", "", "把相关图示画在作业纸上。",
                "星期四 17:45 前", Group: "（走班高二物理第三和高二物理第四教学组）");
            BoardCard fiveGroups = longGroup with
            {
                Group = "（" + string.Join("、", Enumerable.Range(1, 5)
                    .Select(number => $"走班物理实验探究和数据分析教学第 {number} 组")) + "）"
            };

            foreach ((int width, int height, BoardCard[] cards) in new[]
            {
                (840, 600, new[] {longGroup, other}),
                (840, 600, new[] {fiveGroups}),
                (1280, 720, new[] {longGroup, other})
            })
            {
                var (window, model) = await Open(Path.Combine(profile, $"headings-{width}-{cards.Length}"),
                    width, height, BoardPresentation.Spread, trialCards: cards);
                try
                {
                    CheckWindow(window, width, height);
                    foreach (bool distance in new[] {false, true})
                    {
                        if (distance) await Invoke(Named<Button>(window, "BoardModeDistance"));
                        string type = $"UX09 {width}×{height} {cards.Length} card(s) {(distance ? "distance" : "one-page")}";
                        Add(type, model.BoardDistanceActive == distance && CardButtons(window).Count() == cards.Length,
                            "The requested mode exposes the fixture cards in its first viewport.");
                        foreach (var button in CardButtons(window))
                        {
                            var assignment = (BoardCard)button.CommandParameter!;
                            var labels = VisibleText(button).ToArray();
                            var due = labels.FirstOrDefault(text => Text(text).Contains(assignment.BoardDeadline, StringComparison.Ordinal));
                            var groupLabels = labels.Where(text => Text(text).Contains("走班", StringComparison.Ordinal)).ToArray();
                            bool deadlineFits = due is not null && WholeTextFits(due, button, window);
                            bool groupFits = groupLabels.Length > 0 && groupLabels.All(group =>
                                InkFits(group, button, window) &&
                                (ReferenceEquals(group, due) || due is null || !InksOverlap(group, due, window)));
                            Add(type, deadlineFits && groupFits,
                                $"{assignment.SubjectId} card {BoundsIn(button, window)}; deadline {InkDescription(due, window)}; " +
                                $"group {string.Join("; ", groupLabels.Select(g => InkDescription(g, window)))}.");
                        }
                        if (configure is null && width == 840 && cards.Length == 2 && distance)
                            await Snapshot(window, output, "01-distance-840-long-groups.png");
                    }
                }
                finally { window.Close(); }
            }
        }

        async Task CheckReader()
        {
            string LongBody(string name) => string.Join('\n', Enumerable.Range(1, 100)
                .Select(number => $"{name}第 {number} 段。将电路图、两次测量的单位与仪表读数写清楚。")) +
                $"\n{name}尾行。";
            BoardCard first = new("reader-a", "物理", "走班实验甲", LongBody("甲"), "星期三 16:30 前",
                Group: "（走班实验第一和走班实验第二小组）", Bring: "黑色实验记录本", BringDate: "12 月 8 日");
            BoardCard second = new("reader-b", "物理", "走班实验乙", LongBody("乙"), "星期四 17:45 前",
                Group: "（走班实验第三小组）", Bring: "电流表", BringDate: "12 月 9 日");
            BoardCard shortWork = new("reader-c", "物理", "课堂练习", "完成课后第 8 题。", "星期五前",
                Group: "（走班实验第四小组）", Bring: "透明直尺", BringDate: "12 月 10 日");

            var (window, model) = await Open(Path.Combine(profile, "reader"), 1280, 720,
                BoardPresentation.Spread, trialCards: [first, second, shortWork]);
            try
            {
                CheckWindow(window, 1280, 720);
                var detail = Named<Grid>(window, "DetailOverlay");
                var reader = Named<ScrollViewer>(window, "DetailReader");
                var firstCard = FindCard(first);
                Add("UX10 preview", (AutomationProperties.GetName(firstCard) ?? "").Contains("预览", StringComparison.Ordinal) ||
                    VisibleText(firstCard).Any(label => Text(label).Contains("阅读全文", StringComparison.Ordinal)),
                    "The dense assignment is explicitly advertised as a preview.");
                await Invoke(firstCard);
                CheckFields(first);
                if (configure is null) await Snapshot(window, output, "02-preview-full-reader-metadata.png");

                await PressReaderKey(Key.Down, offset => offset > 0 && offset < reader.Viewport.Height);
                await PressReaderKey(Key.Up, offset => offset < 1);
                await PressReaderKey(Key.End, offset => Math.Abs(offset - (reader.Extent.Height - reader.Viewport.Height)) < 1);
                await PressReaderKey(Key.Home, offset => offset < 1);
                await PressReaderKey(Key.PageDown, offset => offset >= reader.Viewport.Height - 1);
                await PressReaderKey(Key.PageUp, offset => offset < 1);

                await ScrollDown();
                double original = reader.Offset.Y;
                await Close();
                await Invoke(FindCard(second));
                CheckFields(second);
                double reopening = reader.Offset.Y;
                Add("UX11 long to long", original > 250 && reopening <= 1,
                    $"Reader offset after scrolling A is {original:F1} DIP and opening B starts at {reopening:F1} DIP.");

                await ScrollDown();
                await Close();
                await Invoke(FindCard(shortWork));
                CheckFields(shortWork);
                Add("UX11 long to short", reader.Offset.Y <= 1,
                    $"Opening the short assignment starts at offset {reader.Offset.Y:F1} DIP.");
                if (configure is null) await Snapshot(window, output, "03-regular-full-reader-metadata.png");

                Button FindCard(BoardCard assignment) => CardButtons(window)
                    .Single(button => ((BoardCard)button.CommandParameter!).SubjectId == assignment.SubjectId);

                void CheckFields(BoardCard assignment)
                {
                    var labels = VisibleText(detail).Select(Text).ToArray();
                    string group = assignment.Group.Trim('（', '）');
                    bool containsGroup = labels.Any(value => value.Contains(group, StringComparison.Ordinal));
                    bool containsBring = labels.Any(value => value.Contains(assignment.Bring, StringComparison.Ordinal));
                    bool containsDate = labels.Any(value => value.Contains(assignment.BringDate, StringComparison.Ordinal));
                    var body = Named<TextBlock>(window, "FullAssignmentBody");
                    Add($"UX10 {assignment.SubjectId}", model.Detail == assignment && Text(body) == assignment.Body &&
                        containsGroup && containsBring && containsDate,
                        $"Full reader group={containsGroup}; bring item={containsBring}; carry date={containsDate}; intact body={Text(body) == assignment.Body}.");
                }

                async Task PressReaderKey(Key key, Func<double, bool> atExpectedOffset)
                {
                    var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
                    reader.RaiseEvent(args);
                    await WaitForLayout();
                    Add($"UX11 reader {key}", args.Handled && reader.IsFocused && atExpectedOffset(reader.Offset.Y),
                        $"Reading focus={reader.IsFocused}, offset={reader.Offset.Y:F1}, handled={args.Handled}.");
                }

                async Task ScrollDown()
                {
                    reader.Offset = new Vector(0, 320);
                    await WaitForLayout();
                }

                async Task Close() => await Invoke(detail.GetVisualDescendants().OfType<Button>()
                    .First(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, model.CloseDetailCommand)));
            }
            finally { window.Close(); }
        }

        async Task CheckMasthead()
        {
            const string className = "高一年级创新实验课程融合班";
            foreach ((int width, int height) in new[] {(840, 600), (1280, 720)})
            {
                string path = Path.Combine(profile, $"masthead-{width}");
                new SchoolNoticeProfile(path).Save(new("https://127.0.0.1/", "SAMPLE", "DISPLAY",
                    new("isolated-reading-fixture", "reading-fixture-binding", "reading-fixture-school", className)));
                using var http = new HttpClient(new ReadingUnavailableFeed());
                var (window, model) = await Open(path, width, height, BoardPresentation.Spread, new SchoolNoticeClient(http));
                try
                {
                    CheckWindow(window, width, height);
                    var spread = window.GetVisualDescendants().OfType<BoardSpread>().Single(control => control.IsEffectivelyVisible);
                    var date = spread.FindControl<TextBlock>("BoardMastheadDate") ??
                        throw new InvalidOperationException("The board date text is unavailable.");
                    var clock = spread.FindControl<TextBlock>("BoardClock") ??
                        throw new InvalidOperationException("The board clock text is unavailable.");
                    var classroom = spread.FindControl<TextBlock>("BoardClass") ??
                        throw new InvalidOperationException("The classroom label is unavailable.");
                    var one = Named<Button>(window, "BoardModeOnePage");
                    var distance = Named<Button>(window, "BoardModeDistance");
                    Rect time = BoundsIn(clock, window);
                    Rect primary = BoundsIn(one, window);
                    Rect secondary = BoundsIn(distance, window);
                    Rect screen = new(window.ClientSize);
                    bool modeButtons = one.IsEffectivelyEnabled && distance.IsEffectivelyEnabled &&
                        primary.Right <= secondary.Left + 1 && secondary.Right <= screen.Right + 1 &&
                        primary.Height >= 44 && secondary.Height >= 44 &&
                        !InkIntersects(date, primary, window) && !InkIntersects(date, secondary, window);
                    bool rightAligned = time.Left >= BoundsIn(date, window).Right && time.Right <= screen.Right && screen.Right - time.Right < 48 &&
                        !InksOverlap(clock, date, window);
                    bool dateFits = Text(date) == model.BoardDateText && Text(date).Contains("星期", StringComparison.Ordinal) &&
                        WholeTextFits(date, spread, window) && !InksOverlap(classroom, date, window);
                    bool classFits = classroom.IsEffectivelyVisible && Text(classroom).Length > 0 &&
                        InkFits(classroom, spread, window) && !InksOverlap(classroom, clock, window);
                    Add($"UX13 {width}×{height}", model.ClassName == className && dateFits && rightAligned && modeButtons && classFits,
                        $"Date {InkDescription(date, window)}; clock {time}; mode buttons {primary} and {secondary}; " +
                        $"date intact={dateFits}, rightAligned={rightAligned}, mode buttons clear={modeButtons}, class clear={classFits}.");
                    if (configure is null) await Snapshot(window, output, $"04-class-heading-{width}.png");
                }
                finally { window.Close(); }
            }
        }

        async Task CheckReaderRefresh()
        {
            string path = Path.Combine(profile, "reader-refresh");
            new SchoolNoticeProfile(path).Save(new("https://127.0.0.1/", "SAMPLE", "DISPLAY",
                new("isolated-reader-refresh", "reader-refresh-binding", "reader-refresh-school", "全文联验班")));
            using var feed = new ReadingRevisionFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (window, model) = await Open(path, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
            try
            {
                CheckWindow(window, 840, 600);
                await WaitForNotice(() => model.AllCards is [{ SubjectId: ReadingRevisionFeed.AssignmentId }]);
                await Invoke(CardButtons(window).Single());
                var reader = Named<ScrollViewer>(window, "DetailReader");
                reader.Offset = new Vector(0, 320);
                await WaitForLayout();
                double before = reader.Offset.Y;
                feed.Revision = 2;
                await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                model.RefreshNoticesCommand.Execute(null);
                await WaitForNotice(() => model.Detail?.Body == feed.CurrentBody);
                await WaitForLayout();
                var body = Named<TextBlock>(window, "FullAssignmentBody");
                Add("UX11 same ID refresh", model.Detail?.SubjectId == ReadingRevisionFeed.AssignmentId &&
                    Text(body) == feed.CurrentBody && before > 250 && Math.Abs(reader.Offset.Y - before) <= 1,
                    $"The updated body replaced the revision for the same ID and the reader stayed at {reader.Offset.Y:F1} of {before:F1} DIP.");
                if (configure is null) await Snapshot(window, output, "05-refreshed-reader-same-scroll.png");
            }
            finally { window.Close(); }
        }

        async Task CheckLedgerReading()
        {
            var stock = await Open(Path.Combine(profile, "ledger-stock"), 1280, 720, BoardPresentation.Ledger);
            try
            {
                CheckWindow(stock.Window, 1280, 720);
                var cards = CardButtons(stock.Window).ToArray();
                var clipped = cards.Select(button => (Button: button, Assignment: (BoardCard)button.CommandParameter!))
                    .Where(item => !LedgerBodyFits(item.Button, item.Assignment, stock.Window))
                    .Select(item => item.Assignment.Subject).ToArray();
                Add("Ledger stock 1280×720", cards.Length == 6 && clipped.Length == 0,
                    $"The six sample bodies fit in the first Ledger viewport; clipped body: {string.Join("、", clipped)}.");
                if (configure is null) await Snapshot(stock.Window, output, "06-ledger-six-full-assignments.png");
            }
            finally { stock.Window.Close(); }

            const string ending = "长作业唯一末行。";
            string longBody = string.Join('\n', Enumerable.Range(1, 28).Select(number =>
                $"第 {number} 段，完成本章练习。按要求写出推导依据，再用另一种方法核对所求结果。")) + $"\n{ending}";
            var extreme = await Open(Path.Combine(profile, "ledger-preview"), 1280, 720, BoardPresentation.Ledger,
                trialCards: TrialBoard.Cards.Select(card => card.IsFeatured ? card with { Body = longBody } : card).ToArray());
            try
            {
                CheckWindow(extreme.Window, 1280, 720);
                var cards = CardButtons(extreme.Window).ToArray();
                var featured = cards.Single(button => ((BoardCard)button.CommandParameter!).IsFeatured);
                var action = VisibleText(featured).FirstOrDefault(label => Text(label).Contains("阅读全文", StringComparison.Ordinal));
                bool preview = action is not null && WholeTextFits(action, featured, extreme.Window) &&
                    !LedgerBodyFits(featured, (BoardCard)featured.CommandParameter!, extreme.Window);
                bool others = cards.Length == 6 && cards.Where(button => button != featured)
                    .All(button => LedgerBodyFits(button, (BoardCard)button.CommandParameter!, extreme.Window));
                Add("Ledger deliberate preview 1280×720", longBody.Length >= 900 && preview && others,
                    $"The {longBody.Length}-character assignment has a visible full-reader entry; preview={preview}, other five complete={others}.");
                if (configure is null) await Snapshot(extreme.Window, output, "07-ledger-deliberate-preview.png");

                await Invoke(featured);
                var full = Named<TextBlock>(extreme.Window, "FullAssignmentBody");
                var reader = Named<ScrollViewer>(extreme.Window, "DetailReader");
                reader.ScrollToEnd();
                await WaitForLayout();
                Rect readerBounds = BoundsIn(reader, extreme.Window);
                Rect lastLine = Ink(full, extreme.Window).Last();
                Add("Ledger full body has the unique final line", extreme.Model.Detail?.Body == longBody && Text(full) == longBody &&
                    Text(full).EndsWith(ending, StringComparison.Ordinal) && reader.Offset.Y > 0 &&
                    lastLine.Top >= readerBounds.Top - 1 && lastLine.Bottom <= readerBounds.Bottom + 1,
                    $"The in-window full reader scrolls to the unique tail at offset {reader.Offset.Y:F1} DIP.");
                if (configure is null) await Snapshot(extreme.Window, output, "08-ledger-preview-full-tail.png");
            }
            finally { extreme.Window.Close(); }
        }

        static bool LedgerBodyFits(Button card, BoardCard assignment, Window window)
        {
            var labels = VisibleText(card).ToArray();
            return labels.Any(label => Text(label) == assignment.Body && WholeTextFits(label, card, window)) ||
                assignment.Body.Split("\n\n").All(paragraph =>
                    labels.Any(label => Text(label) == paragraph && WholeTextFits(label, card, window)));
        }

        void CheckWindow(Window window, int width, int height)
        {
            if (configure is null && window.TryGetPlatformHandle() is not { Handle: not 0 })
                throw new InvalidOperationException("The board has no native Win32 window handle.");
            if (Math.Abs(window.ClientSize.Width - width) > 1 || Math.Abs(window.ClientSize.Height - height) > 1)
                throw new InvalidOperationException($"Expected {width}×{height} DIP but got {window.ClientSize}.");
        }
    }

    private static IEnumerable<TextBlock> VisibleText(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && Text(text).Length > 0);

    private static string Text(TextBlock element) =>
        element.Inlines is { Count: > 0 } inlines ? inlines.Text ?? "" : element.Text ?? "";

    private static Rect BoundsIn(Visual element, Visual root) =>
        new(element.TranslatePoint(default, root) ??
            throw new InvalidOperationException("The control is disconnected from the board."), element.Bounds.Size);

    private static IEnumerable<Rect> Ink(TextBlock text, Visual root)
    {
        var origin = text.TranslatePoint(new Point(text.Padding.Left, text.Padding.Top), root) ??
            throw new InvalidOperationException("The text is disconnected from the board.");
        double y = origin.Y;
        foreach (var line in text.TextLayout.TextLines)
        {
            if (line.Width > 0)
                yield return new Rect(origin.X + line.Start, y, line.Width, line.Height);
            y += line.Height;
        }
    }

    private static bool WholeTextFits(TextBlock text, Visual boundary, Window window) =>
        text.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
        text.TextLayout.TextLines.Sum(line => line.Length) >= Text(text).Length &&
        InkFits(text, boundary, window);

    private static bool InkFits(TextBlock text, Visual boundary, Window window)
    {
        Rect clip = BoundsIn(boundary, window).Intersect(new Rect(window.ClientSize));
        clip = clip.Intersect(BoundsIn(text, window));
        foreach (var ancestor in text.GetVisualAncestors())
            if (ancestor != window && ancestor.ClipToBounds)
                clip = clip.Intersect(BoundsIn(ancestor, window));
        var lines = Ink(text, window).ToArray();
        return lines.Length > 0 && lines.All(line =>
            line.Left >= clip.Left - 1 && line.Right <= clip.Right + 1 &&
            line.Top >= clip.Top - 1 && line.Bottom <= clip.Bottom + 1);
    }

    private static bool InksOverlap(TextBlock first, TextBlock second, Window window) =>
        Ink(second, window).Any(bounds => InkIntersects(first, bounds, window));

    private static bool InkIntersects(TextBlock text, Rect bounds, Window window) => Ink(text, window).Any(line =>
    {
        var overlap = line.Intersect(bounds);
        return overlap.Width > 1 && overlap.Height > 1;
    });

    private static string InkDescription(TextBlock? text, Window window) => text is null
        ? "(missing)"
        : $"{string.Join(" / ", Ink(text, window))} in {BoundsIn(text, window)}";

    private sealed class ReadingUnavailableFeed : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.IsLoopback != true)
                throw new InvalidOperationException("The reading fixture must stay on loopback.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    private sealed class ReadingRevisionFeed : HttpMessageHandler
    {
        public const string AssignmentId = "reading-revision-demo";
        private readonly string _body = string.Join('\n', Enumerable.Range(1, 70)
            .Select(number => $"第 {number} 段。完成练习册，写出每道题的主要步骤和对应依据。"));
        public int Revision { get; set; } = 1;
        public bool Withdrawn { get; set; }
        public bool Forbidden { get; set; }
        public DateTimeOffset? Deadline { get; set; }
        public string Title { get; set; } = "物理作业";
        public string Prefix { get; set; } = "";
        private string? _day;
        public bool FailLatest { get; set; }
        public TaskCompletionSource? HoldHistory { get; set; }
        public bool HistoryWaiting { get; private set; }
        public string CurrentBody => $"{Prefix}{_body}\n版本 {Revision} 的独立末尾。";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.IsLoopback != true)
                throw new InvalidOperationException("The reading fixture must stay on loopback.");
            const string publication = "/api/v2/classroom-screens/publications/" + AssignmentId;
            if (request.RequestUri.AbsolutePath == publication)
            {
                if (FailLatest) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                return Respond(new
                {
                    id = AssignmentId, type = "ASSIGNMENT", status = "PUBLISHED", boardDate = _day,
                    subjectId = "same-assignment", revision = Revision, content = CurrentBody, title = Title,
                    targets = new[] { new { workspaceId = "reader-scope" } }, updatedAt = DateTimeOffset.UtcNow
                });
            }
            if (request.RequestUri.AbsolutePath == publication + "/revisions")
            {
                int before = int.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["beforeRevision"]!);
                return DelayedPage(new
                {
                    items = Enumerable.Range(1, before - 1).Reverse().Select(revision => new
                    {
                        publicationId = AssignmentId, revision, action = "UPDATE", createdAt = DateTimeOffset.UtcNow,
                        snapshot = new
                        {
                            type = "ASSIGNMENT", status = "PUBLISHED", boardDate = _day, subjectId = "same-assignment",
                            targetWorkspaceIds = new[] { "reader-scope" }, content = $"原版 {revision}\n{_body}",
                            purged = before >= 3 && revision == 1
                        }
                    }), nextBeforeRevision = (int?)null
                });
            }
            async Task<HttpResponseMessage> DelayedPage(object data)
            {
                if (HoldHistory is { } hold)
                {
                    HistoryWaiting = true;
                    await hold.Task;
                    HistoryWaiting = false;
                }
                return await Respond(data);
            }

            static Task<HttpResponseMessage> Respond(object data) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data }) });

            if (request.RequestUri.AbsolutePath != "/api/v2/classroom-screens/feed")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (Forbidden) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            string boardDate = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["boardDate"] ??
                throw new InvalidOperationException("The fixture feed requires a board date.");
            _day = boardDate;
            DateTimeOffset generatedAt = DateTimeOffset.UtcNow;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                success = true,
                data = new
                {
                    boardDate, generatedAt, workspaceIds = new[] {"reader-scope"}, nextAfterId = (string?)null,
                    items = Withdrawn ? [] : new[] {new
                    {
                        id = AssignmentId, type = "ASSIGNMENT", status = "PUBLISHED", boardDate, revision = Revision,
                        title = Title, dueAt = Deadline, content = CurrentBody, publishAt = generatedAt.AddMinutes(-5),
                        subject = new {id = "same-assignment", name = "物理"},
                        targets = new[] {new {workspaceId = "reader-scope", workspace = new {type = "ADMIN_CLASS", name = "全文联验班"}}}
                    }}
                }
            }) });
        }
    }
}
