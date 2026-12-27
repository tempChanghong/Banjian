using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int ReviewLeafBoard(string output)
    {
        Directory.CreateDirectory(output);
        string root = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        AppBuilder.Configure(() => new App { Profile = root }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        var clock = new MidnightClock();
        int sample = 0;
        bool passed = false;
        using var http = new HttpClient(new EntryReceiptFeed
        {
            ReportedClassName = "高二（4）班",
            BoardResponse = date => Sheet(date, sample)
        });
        new SchoolNoticeProfile(root).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
            new("token-original", "original", "school", "原试验屏")));
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                Require(AdaptiveHomeworkBoard.CountQuestions(string.Join('\n', Enumerable.Range(1, 8).Select(n => $"{n}．题目"))) == 8 &&
                    AdaptiveHomeworkBoard.CountQuestions("1．甲\n2．乙\n3．丙\n5．丁\n6．戊\n7．己\n8．庚\n9．辛") == 0 &&
                    AdaptiveHomeworkBoard.CountQuestions(string.Join('\n', Enumerable.Repeat("不拆自然段落", 18))) == 0,
                    "only consecutive numbered lines qualify for a question sheet", checks);
                var (window, model) = await Open(root, 1280, 720, BoardPresentation.Spread,
                    new SchoolNoticeClient(http, clock), schoolClock: clock);
                try { await Inspect(window, model); }
                finally { window.Close(); }
                passed = true;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { stop.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return passed ? 0 : 1;

        async Task Inspect(MainWindow window, BoardViewModel model)
        {
            await WaitForNotice(() => model.AllCards.Count == 6);
            var surface = Named<ContentControl>(window, "BoardSurface");
            var spread = (BoardSpread)surface.Content!;
            var board = spread.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            var canvas = new Canvas();
            surface.Content = canvas;
            canvas.Children.Add(spread);
            var fourSubjects = new Dictionary<int, double>();
            for (int i = 0; i < 12; i++)
            {
                if (i != 0)
                {
                    sample = i;
                    await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                    model.RefreshNoticesCommand.Execute(null);
                    await WaitForNotice(() => model.AllCards.Any(c => c.RecordId == $"scene-{i}"));
                }
                foreach (var (w, h) in new[] { (840, 600), (1280, 720), (1700, 935) })
                {
                    spread.Width = w - 2;
                    spread.Height = h - 46;
                    await WaitForLayout();
                    await WaitForNotice(() => !board.IsBoardAnimating);
                    if (i == 0 && w >= 1280)
                    {
                        var plane = spread.FindControl<Viewbox>("Flight")!;
                        Require(plane.IsEffectivelyVisible && Math.Abs(BoundsIn(plane, spread).Center.X - spread.Bounds.Width / 2) < 1,
                            $"{w}: the wide masthead keeps the plane centered after resizing", checks);
                    }
                    var replay = board.CaptureLayoutReplay();
                    var slots = replay.Pages.SelectMany(page => page.Slots).ToArray();
                    var bodies = VisibleText(board).Where(t => t.Classes.Contains("homework-paragraph")).ToArray();
                    var columns = bodies.Where(t => t.Classes.Contains("question-column")).ToArray();
                    string key = $"sample-{i}-{w}";
                    Console.WriteLine($"{key}: {replay.Pages[0].Template}, {slots.Count(s => !s.Preview)}/{slots.Length} full, " +
                        $"{bodies.Min(t => t.FontSize)} DIP, {bodies.Sum(t => t.TextLayout.TextLines.Count)} lines, {replay.PlanMilliseconds:F1} ms");
                    using var bitmap = new RenderTargetBitmap(new PixelSize(w - 2, h - 46));
                    bitmap.Render(spread);
                    bitmap.Save(Path.Combine(output, key + ".png"), new PngBitmapEncoderOptions());
                    Require(slots.Select(s => s.Subject).Order().SequenceEqual(model.AllCards.Select(c => c.RecordId).Order()) &&
                        UnexpectedBodyBreaks(window) == 0 && CoversCanvas(window), key + " covers the board and preserves publication IDs", checks);
                    if (i is 10 or 11)
                    {
                        double body = bodies.Min(t => t.FontSize);
                        Require(replay.Pages.Length == 1 && slots.All(s => !s.Preview) && body >= (w == 840 ? 20 : 28),
                            key + " keeps one long assignment and short subjects legible on one page", checks);
                        if (i == 10) fourSubjects[w] = body;
                        else Require(Math.Abs(fourSubjects[w] - body) <= 2,
                            key + " adding a short fifth subject costs at most one type step", checks);
                        if (w == 1280)
                            Require(slots.Single(s => s.Subject == "e").Bounds.Height >= board.Bounds.Height - 2,
                                key + " keeps the long assignment in a full-height column", checks);
                    }
                    if (i == 0 || i is >= 6 and <= 9)
                    {
                        Require(slots.All(s => !s.Preview) && VisibleText(board).Count(t => Text(t) == "数学") == 1 &&
                            VisibleText(board).Count(t => Text(t) == "物理") == 1 &&
                            VisibleText(board).Any(t => Text(t).Contains("第 7 题改为第 8 题")) &&
                            VisibleText(board).Any(t => Text(t) == "实验 A 班") && VisibleText(board).Any(t => Text(t) == "实验 B 班"),
                            "one heading per course with separate tasks and groups", checks);
                        // The feed sorts dated assignments first, so the B-only scenario starts with B.
                        var physics = model.AllCards.Where(c => c.CourseId == "物理").ToArray();
                        var a = slots.Single(s => s.Subject == physics[0].RecordId).Bounds;
                        var b = slots.Single(s => s.Subject == physics[1].RecordId).Bounds;
                        var labels = VisibleText(board).ToArray();
                        bool sideBySide = a.Right <= b.Left && Math.Abs(a.Top - b.Top) < 1;
                        Require(w >= 1280 ? sideBySide : a.Bottom <= b.Top,
                            key + " switches between two columns and stacked groups at the same body size", checks);
                        static bool InDeadline(TextBlock label) => label.Parent is StackPanel p && p.Classes.Contains("board-deadline");
                        if (sideBySide)
                            Require(Math.Abs(BoundsIn(labels.Single(t => Text(t) == "实验 A 班" && !InDeadline(t)), board).Y -
                                BoundsIn(labels.Single(t => Text(t) == "实验 B 班" && !InDeadline(t)), board).Y) <= 1,
                                key + " keeps both group labels aligned", checks);
                        var deadlines = physics.Select(card =>
                        {
                            var button = CardButtons(window).Single(b => Equals(b.CommandParameter, card));
                            var times = VisibleText(button).Where(InDeadline).Select(Text).ToArray();
                            return (card, times);
                        }).ToArray();
                        if (i == 7)
                        {
                            int header = sideBySide ? 1 : 0;
                            Require(deadlines[1 - header].times.Length == 0 && deadlines[header].times.Contains("共同") &&
                                deadlines[header].times.Contains(physics[header].Deadline), key + " shares one identical deadline", checks);
                        }
                        else
                            Require(deadlines.All(item => !item.card.HasDeadline ? item.times.Length == 0 :
                                item.times.Contains(item.card.Deadline) && (item.times.Contains(item.card.Group) ||
                                !sideBySide && item.card == physics[1])),
                                key + " names the correct group on each deadline without changing its publication", checks);
                        Require(labels.Where(t => t.Classes.Contains("publication-index")).Select(Text).SequenceEqual(["1.", "2."]) &&
                            labels.Any(t => Text(t) == "第1条") && !labels.Any(t => Text(t) == "第 2 项"),
                            key + " numbers both math tasks and identifies which is due", checks);
                    }
                    if (i == 2)
                    {
                        var labels = VisibleText(board).ToArray();
                        var warning = labels.Single(t => t.Classes.Contains("homework-conflict"));
                        Require(model.AllCards.Count(c => c.ConflictingHomework) == 2 &&
                            Text(warning).Contains("请核对") && labels.Any(t => Text(t).Contains("实验手册")) &&
                            new[] { "订正第 3 题。", "今日无作业" }.All(value =>
                                BoundsIn(labels.Single(t => Text(t) == value), board).Y > BoundsIn(warning, board).Y),
                            key + " puts one shared warning above both original records and preserves the preparation", checks);
                    }
                    else Require(!VisibleText(board).Any(t => t.Classes.Contains("homework-conflict")),
                        key + " does not report a conflict on independent records", checks);
                    if (i == 3)
                    {
                        var optional = CardButtons(window).Single(b => b.CommandParameter is BoardCard { Subject: "数学" });
                        var labels = VisibleText(optional).Select(Text).ToArray();
                        Require(slots.Count(s => s.Preview) == 1 && labels.Any(t => t.Contains("选做节选")) &&
                            labels.Single(t => t.Contains("阅读全文")) == "阅读全文 →" &&
                            AutomationProperties.GetName(optional)?.EndsWith("选做节选，阅读全文", StringComparison.Ordinal) == true,
                            key + " identifies the optional excerpt with one full reading action", checks);
                    }
                    if (i is 4 or 5)
                    {
                        string shown = string.Join('\n', columns.Select(Text));
                        string body = model.AllCards.Single(c => c.CourseId == "数学").Body;
                        int remaining = body.Split('\n').Length - shown.Split('\n').Length;
                        Require(columns.Length == (w == 840 ? 1 : 2) && (i == 4 && w >= 1280 ? shown == body && slots.All(s => !s.Preview) :
                            remaining > 0 && body.StartsWith(shown + "\n", StringComparison.Ordinal) &&
                            VisibleText(board).Any(t => Text(t) == $"另有 {remaining} 题 · 阅读全文 →") &&
                            CardButtons(window).Any(b => AutomationProperties.GetName(b)?.Contains($"另有 {remaining} 题，阅读全文") == true)),
                            $"left then right in full question order, {remaining} remaining", checks);
                    }
                }
                if (i == 3)
                {
                    Button Optional() => CardButtons(window).Single(b => b.CommandParameter is BoardCard { Subject: "数学" });
                    await Invoke(Optional());
                    var reader = Named<ScrollViewer>(window, "DetailReader");
                    reader.Offset = new Vector(0, 368);
                    await WaitForLayout();
                    await Invoke(Named<Button>(window, "CloseAssignmentDetail"));
                    await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                    await Invoke(Optional());
                    await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                    Require(Math.Abs(reader.Offset.Y - 368) < 2 && model.Detail?.Optional.Length == 6000,
                        "the same publication restores its reading position and full optional text", checks);
                    await Invoke(Named<Button>(window, "CloseAssignmentDetail"));
                    await WaitForLayout();
                }
                if (i == 1)
                {
                    model.BoardDistanceCommand.Execute(null);
                    model.UseLargeBoardDistanceTextCommand.Execute(null);
                    await WaitForLayout();
                    await Invoke(CardButtons(window).Single(b => b.CommandParameter is BoardCard { Subject: "生物" }));
                    Require(Named<TextBlock>(window, "DetailBring").FontSize >= 28 &&
                        Named<TextBlock>(window, "DetailSubmission").FontSize >= 28, "distance notes respect large display setting", checks);
                    model.CloseDetailCommand.Execute(null);
                    model.BoardOnePageCommand.Execute(null);
                    await WaitForLayout();
                }
            }
        }

        object Sheet(string date, int scene)
        {
            object TaskRow(string id, string subject, string body, string title = "", string group = "room",
                object? notes = null, int? hour = null) => new
            {
                id, type = "ASSIGNMENT", status = "PUBLISHED", boardDate = date, title, content = body, contentJson = notes,
                subject = new { id = subject, name = subject }, publishAt = clock.Now.AddMinutes(-2),
                dueAt = hour.HasValue ? clock.Now.AddHours(hour.Value) : (DateTimeOffset?)null,
                targets = group.Split(',').Select(g => new { workspaceId = g, workspace = new
                    { type = g == "room" ? "ADMIN_CLASS" : "COURSE_GROUP", name = g == "room" ? "高二（4）班" : $"实验 {g} 班" } })
            };
            string id = $"scene-{scene}";
            var chinese = TaskRow("y", "语文", "", "背诵《赤壁赋》第三段", hour: 56);
            var physics = TaskRow("p", "物理", "画出小车的速度与时间关系图。", group: "A",
                notes: new { preparation = new { date, text = "直尺、记录本" } }, hour: scene is 6 or 9 ? null : 57);
            var marker = TaskRow("z", "化学", "本日该科目无作业。", "今日无作业",
                notes: new { kind = "NO_HOMEWORK", version = 1, preparation = new { date, text = "实验手册" } });
            string optional = scene == 3 ? string.Concat(Enumerable.Repeat("尝试用图像说明结论，比较不同解法的适用条件。", 300))[..6000] : "试用图像解释第 9 题。";
            string mathBody = scene is not (4 or 5) ? "完成练习册第 82–83 页，第 8 题写出解题过程。" :
                string.Join('\n', Enumerable.Range(1, scene == 4 ? 18 : 30).Select(n => $"{n}．完成第 {81 + n} 页的第 3、5、8 题，写出关键步骤。"));
            var math = TaskRow(id, "数学", mathBody, notes: new { optionalContent = optional, correctionReason = "第 7 题改为第 8 题。" }, hour: 8);
            object[] items = scene switch
            {
                10 or 11 => new[]
                {
                    TaskRow(id, "语文", "熟读课文，圈出转折句。"),
                    TaskRow("p", "物理", "完成第 3 题，写清单位。"),
                    TaskRow("e", "英语", string.Concat(Enumerable.Repeat(
                        "先在课本上找出原文，再把原因写在记录本上。核对题号、计量单位和提交顺序，找出一处可以补充的证据。", 3))),
                    TaskRow("m", "数学", "订正第 2 题。"),
                    TaskRow("h", "历史", "抄写小结。")
                }[..(scene == 10 ? 4 : 5)],
                0 or >= 6 => [math, chinese, TaskRow("m2", "数学", "整理本周错题。", notes: new { submission = "周一交给组长" }),
                    marker, physics, TaskRow("q", "物理", "订正实验报告，补充误差分析。", group: "B",
                        hour: scene switch { 6 or 7 => 57, 8 => 59, _ => null })],
                1 => [TaskRow(id, "生物", "完成观察记录，标出细胞结构。", "显微镜实验", notes: new {
                    optionalContent = "比较两种细胞的结构。", preparation = new { date, text = "铅笔、橡皮" },
                    submission = "实验前交记录本" }, hour: 58), chinese, physics, TaskRow("e", "英语", "完成 Unit 5 阅读，摘录 5 个短语。")],
                2 => [marker, TaskRow(id, "化学", "订正第 3 题。"), chinese, TaskRow("p2", "物理", "预习光的折射。", group: "A,B")],
                _ => [chinese, physics, math]
            };
            return new { boardDate = date, generatedAt = clock.Now, workspaceIds = new[] { "room", "A", "B" },
                nextAfterId = (string?)null, includesPreparations = true, total = items.Length, items };
        }
    }
}
