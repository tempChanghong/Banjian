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
    private static int CheckCrowdedReading(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure(() => new App { Profile = output }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        var windows = new List<object>();
        string? error = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                const string seed = "完成练习册第八十二页的基础题并写出解题过程核对错题后整理笔记明天带上练习册交给组长";
                var mixed = new[] { 18, 80, 120, 24, 38, 200, 40 }
                    .Select(n => string.Concat(Enumerable.Repeat(seed, 6))[..n]).ToArray();
                await CheckUnevenWork("uneven", mixed[..6], 22);
                await CheckUnevenWork("seven", mixed, 18);
                await CheckUnevenWork("classroom", [
                    "背诵《赤壁赋》第三段，明早默写。",
                    "完成练习册第 82–83 页基础题，第 8 题写出两种解法。整理本周错题，标出第一步出错的位置，写清原因。周一早读前交给组长，选做最后一道探究题。",
                    "复习第三单元词汇，重点区分 affect 和 effect。完成阅读理解第二篇，在原文中划出每道题对应的依据，订正时说明其他选项为什么不合适。\n选做：以学校社团活动为题，写一封邀请信，交代活动时间、地点和报名方式。",
                    "画出小车的速度与时间关系图，标明单位和坐标原点。",
                    "订正实验报告，补充误差分析。预习下一节，写出配制溶液的主要操作步骤。",
                    "阅读教材中关于工业革命的两则材料，完成一份城市生活变化的对照表。分别从工作时间、家庭分工、居住条件三个角度，各找一处能说明变化的细节，注明材料出处。\n思考：假如你是当时的一名工人，你会怎样看待工厂制度？请选择一个角度，结合两条史实写一段短评。注意区分材料中的事实和自己的判断，不要只抄教材结论。\n下节课小组交流，每组推选一人发言，其他同学各准备一个问题。",
                ], 23);
                await CheckSize(840, 600);
                await CheckSize(1280, 720);
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", os = Environment.OSVersion.VersionString,
                    checks, windows, error
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task CheckUnevenWork(string key, string[] bodies, double floor)
        {
            string profile = Path.Combine(output, $"{key}-{Guid.NewGuid():N}");
            new SchoolNoticeProfile(profile).Save(new("https://127.0.0.1/", "SYNTHETIC", "capacity",
                new("fixture", "binding", "school", "高二 4 班")));
            string[] subjects = ["语文", "数学", "英语", "物理", "化学", "历史", "生物"];
            var rows = bodies.Select((body, i) => new NoticeReadingFeed.HomeworkRow($"item-{i}", subjects[i], body,
                WithPreparation: true)).ToArray();
            using var feed = new NoticeReadingFeed { Rows = [new("one", "值日安排", "明天请值日生提前到校。", "NORMAL")], Homework = rows };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (window, model) = await Open(profile, 1280, 720, BoardPresentation.Spread, new SchoolNoticeClient(http));
            try
            {
                await WaitForNotice(() => model.AllCards.Count == rows.Length);
                await WaitForLayout();
                var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                var plan = board.CaptureLayoutReplay();
                await Snapshot(window, output, key + ".png");
                var slots = plan.Pages[0].Slots;
                var buttons = CardButtons(window).ToArray();
                Require(plan.OnePageOutcome == "full" && plan.Pages.Length == 1 && slots.All(s => !s.Preview) &&
                        slots.Select(s => s.Subject).SequenceEqual(rows.Select(r => r.Id)) &&
                        buttons.Length == rows.Length && CoversCanvas(window) && UnexpectedBodyBreaks(window) == 0,
                    $"{key} keeps {rows.Length} complete assignments in order without gaps or overlaps", checks);
                if (key == "classroom")
                {
                    var summary = window.GetVisualDescendants().OfType<PreparationSummaryPanel>().Single();
                    var original = (TextBlock)summary.Children[0];
                    var total = (TextBlock)summary.Children[1];
                    Require(model.PreparationCount == 6 && model.PreparationLabel == "本板需带提醒 6 条" &&
                            original.Bounds.Width > 0 && total.Bounds.Width == 0 &&
                            Text(original).Contains("本板需带提醒") && Text(original).Contains("实验记录本") &&
                            !Text(original).Contains('·') && Text(VisibleText(Named<Button>(window, "OpenPreparations")).Single()) == "6 条",
                        "Identical reminders retain the limited scope and six-record badge", checks);
                    summary.MaxWidth = original.Bounds.Width - 8;
                    await WaitForLayout();
                    Require(total.Bounds.Width > 0 && original.Bounds.Width == 0 && Text(total).Contains("本板有 6 条需带提醒"),
                        "A short slot switches to a complete count instead of clipping original text", checks);
                    summary.MaxWidth = 40;
                    await WaitForLayout();
                    Require(total.Bounds.Width == 0 && original.Bounds.Width == 0 && Named<Button>(window, "OpenPreparations").IsEffectivelyEnabled,
                        "When neither summary fits the full list stays reachable", checks);
                    summary.ClearValue(Control.MaxWidthProperty);
                    await WaitForLayout();
                    Require(original.Bounds.Width > 0, "Widening the slot restores the complete reminder", checks);
                    var boxes = slots.Select(s => s.Bounds).ToArray();
                    Require(boxes[0].X == boxes[3].X && boxes[3].X == boxes[4].X &&
                            boxes[0].Bottom == boxes[3].Y && boxes[3].Bottom == boxes[4].Y &&
                            boxes[1].X == boxes[5].X && boxes[2].Right == boxes[5].Right &&
                            boxes[1].Bottom == boxes[5].Y && boxes[2].Bottom == boxes[5].Y,
                        "Three short assignments share the left column and history spans the two upper assignments", checks);
                }
                for (int i = 0; i < buttons.Length; i++)
                {
                    var button = buttons[i];
                    var card = (BoardCard)button.CommandParameter!;
                    var labels = VisibleText(button).ToArray();
                    var paragraphs = labels.Where(t => t.Classes.Contains("homework-paragraph")).ToArray();
                    if (key is "classroom" or "uneven")
                    {
                        var title = labels.Single(t => Text(t) == card.Subject);
                        var due = labels.Single(t => Text(t) == card.BoardDeadline);
                        var y = title.TranslatePoint(default, button)!.Value.Y;
                        var date = due.TranslatePoint(default, button)!.Value;
                        Require(date.Y >= y - 1 && date.Y + due.Bounds.Height <= y + title.Bounds.Height + 1 &&
                                Math.Abs(date.X + due.Bounds.Width - button.Bounds.Width + button.Padding.Right) < 3,
                            $"{key} {card.Subject} keeps the deadline beside the heading in the top right", checks);
                        if (key == "classroom")
                            Require(button.Padding is { Left: >= 14, Right: >= 14, Top: >= 8, Bottom: >= 8 } &&
                                    button.Content is StackPanel { Spacing: >= 7 },
                                $"{card.Subject} uses comfortable spacing throughout the spanning board", checks);
                    }
                    Require(card.RecordId == rows[i].Id && string.Join("\n\n", paragraphs.Select(Text)) == bodies[i] &&
                            paragraphs.All(t => t.FontSize >= floor) && card.HasDeadline && card.Bring.Length > 0 &&
                            IsCompleteText(labels, card.BoardDeadline) &&
                            IsCompleteText(labels, card.BoardBring) && labels.All(t =>
                                t.TextLayout.Height <= t.Bounds.Height + 1 && t.TextLayout.TextLines.All(l => !l.HasCollapsed && !l.HasOverflowed) &&
                                t.TranslatePoint(default, button) is { } p && p.Y >= -1 && p.Y + t.Bounds.Height <= button.Bounds.Height + 1 &&
                                p.X >= -1 && p.X + t.Bounds.Width <= button.Bounds.Width + 1),
                        $"{key} {card.Subject} retains the original paragraphs at {floor} DIP or larger, deadline and carry item", checks);
                }
                windows.Add(new { key, plan.PlanMilliseconds, slots = slots.Select(s => s.Bounds.ToString()) });
                if (key == "classroom")
                {
                    var revision = rows[0] with { Body = rows[0].Body.Replace("明早", "明天早读时") };
                    feed.Homework = [revision, .. rows.Skip(1)];
                    await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                    model.RefreshNoticesCommand.Execute(null);
                    await WaitForNotice(() => model.AllCards[0].Body == revision.Body);
                    await WaitForLayout();
                    var updated = board.CaptureLayoutReplay();
                    Require(updated.Pages is [{ Slots: var after }] && after.SequenceEqual(slots) &&
                            IsCompleteText(VisibleText(CardButtons(window).First()), revision.Body) &&
                            CoversCanvas(window) && UnexpectedBodyBreaks(window) == 0,
                        "A minor same-day edit updates the visible text without moving the six subjects", checks);
                    await Invoke(Named<Button>(window, "BoardModeDistance"));
                    await Invoke(Named<Button>(window, "BoardModeOnePage"));
                    Require(board.CaptureLayoutReplay().Pages[0].Slots.SequenceEqual(slots) &&
                            IsCompleteText(VisibleText(CardButtons(window).First()), revision.Body),
                        "Returning from distance mode restores the revised spanning board", checks);
                }
                window.Width += 1 / window.RenderScaling;
                await WaitForLayout();
                var resized = board.CaptureLayoutReplay();
                Require(resized.Pages.Length == 1 && resized.Pages[0].Template == plan.Pages[0].Template &&
                        resized.Pages[0].Slots.Select(s => (s.Subject, s.Preview)).SequenceEqual(slots.Select(s => (s.Subject, s.Preview))) &&
                        CoversCanvas(window) && UnexpectedBodyBreaks(window) == 0,
                    $"{key} stays complete and in order after a one-pixel resize", checks);
                if (key == "uneven")
                {
                    window.Width = 1536;
                    window.Height = 864;
                    await WaitForLayout();
                    await Invoke(Named<Button>(window, "BoardModeDistance"));
                    CheckDistance(23);
                    model.UseLargeBoardDistanceTextCommand.Execute(null);
                    await WaitForLayout();
                    CheckDistance(26);
                    await Snapshot(window, output, "uneven-distance-large.png");
                }

                void CheckDistance(int minimum)
                {
                    var distance = board.CaptureLayoutReplay();
                    var current = CardButtons(window).ToArray();
                    Require(model.BoardDistanceActive && distance.Pages.Length == 1 &&
                            distance.Pages[0].Slots.All(s => !s.Preview) && CoversCanvas(window) && UnexpectedBodyBreaks(window) == 0 &&
                            current.Select(b => ((BoardCard)b.CommandParameter!).RecordId).SequenceEqual(rows.Select(r => r.Id)) &&
                            current.All(b => VisibleText(b).Any(t => t.Classes.Contains("homework-paragraph") && t.FontSize >= minimum)),
                        $"The uneven assignments fit one distance page at {minimum} DIP or larger", checks);
                }
            }
            finally { window.Close(); }
        }

        async Task CheckSize(int width, int height)
        {
            string size = $"{width}x{height}";
            string profile = Path.Combine(output, $"crowded-{size}-{Guid.NewGuid():N}");
            new SchoolNoticeProfile(profile).Save(new("https://127.0.0.1/", "SYNTHETIC", "crowded-reading",
                new("crowded-fixture", "crowded-binding", "crowded-school", "高二 4 班")));
            string[] subjects = ["语文", "数学", "英语", "物理", "化学", "历史",
                "生物", "地理", "政治", "信息技术", "音乐", "美术"];
            string[] titles = ["实验资料收交流程及各班补交材料安排", "期末复习周自习教室和分组时间调整",
                "实验室开放时段与各年级预约办法", "图书馆专题资料汇总与借阅安排", "校园开放日各班展板、沿线布置与交接时间"];
            string[] actions = ["明早交实验记录本。", "周三到新教室自习。", "预约前核对分组信息。",
                "借阅时出示班级证明。", "周五把展板送至一楼。"];
            var notices = titles.Select((title, index) => new NoticeReadingFeed.NoticeRowData($"notice-{index:00}", title,
                actions[index] + "\n\n" + string.Join("\n\n", Enumerable.Range(1, 22)
                    .Select(step => $"第 {step} 项，按照{title}里的顺序核对本班的登记信息，遇到变更请联系教务处。")),
                index switch { 0 => "URGENT", 1 => "IMPORTANT", _ => "NORMAL" })).ToArray();
            string veryLongBody = string.Join("\n", Enumerable.Range(1, 72)
                .Select(line => $"第 {line} 项，写清记录条件并核对整理后的数据，再与课堂示例逐项比对。"));
            var homework = subjects.Select((subject, index) => new NoticeReadingFeed.HomeworkRow($"work-{index:00}",
                subject, index == 0 ? veryLongBody : string.Join("\n", Enumerable.Range(1, 5)
                    .Select(step => $"{subject}第 {step} 项，把课堂记录分组，写清依据并核对每一项结论。")), false)).ToArray();
            using var feed = new NoticeReadingFeed { Rows = notices, Homework = homework[..6] };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (window, model) = await Open(profile, width, height, BoardPresentation.Spread, new SchoolNoticeClient(http));
            try
            {
                Require(window.TryGetPlatformHandle() is { Handle: not 0 } &&
                        Math.Abs(window.ClientSize.Width - width) < 2 && Math.Abs(window.ClientSize.Height - height) < 2,
                    $"{size} live Win32 board matches the requested viewport", checks);
                await WaitForNotice(() => model.AllCards.Count == 6 && model.Notices.Count == notices.Length);
                await WaitForLayout();
                var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                LayoutReplay Plan() => board.CaptureLayoutReplay();
                var onePage = Plan();
                var highlights = window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible &&
                    button.GetVisualAncestors().OfType<NoticeStrip>().Any() && button.CommandParameter is SchoolNotice).ToArray();
                var archive = Named<Button>(window, "OpenNotices");
                Require(model.BoardOnePageActive && onePage.Pages is [{ Slots.Length: 6 }] &&
                        onePage.Pages[0].Slots.Select(slot => slot.Subject).SequenceEqual(model.AllCards.Select(card => card.SubjectId)) &&
                        onePage.Pages[0].Slots.Any(slot => slot.Preview),
                    $"{size} One Page keeps all six long assignments represented together and indicates previews", checks);
                await Snapshot(window, output, $"{size}-crowded-one-page.png");
                int readableCards = CardButtons(window).Count(button => VisibleText(button).Any(label =>
                    label.Classes.Contains("homework-paragraph") && Text(label).Length > 0));
                Require(readableCards >= 4, $"{size} at least four subjects keep readable text under dense One Page packing", checks);
                Require(highlights.Length == 3 && archive.IsEffectivelyEnabled && model.NoticeRemainingCount == 2 &&
                        archive.Content is string archiveText && archiveText == "全部 +2 ›" && AutomationProperties.GetName(archive) == model.NoticeArchiveLabel &&
                        ((SchoolNotice)highlights[0].CommandParameter!).Id == notices[0].Id &&
                        highlights.All(button => button.IsEffectivelyEnabled && button.Bounds.Width >= 44 &&
                            AutomationProperties.GetName(button) == ((SchoolNotice)button.CommandParameter!).DisplayTitle),
                    $"{size} three notice headlines are individually reachable, urgent comes first, and the archive advertises two more notices", checks);

                await Invoke(highlights[0]);
                await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                CheckOriginalNotice(notices[0], "The urgent headline opens its exact long notice");
                await CloseNotices();
                await Invoke(archive);
                await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                var rows = Named<ItemsControl>(window, "NoticeList").GetVisualDescendants().OfType<Button>()
                    .Where(button => button.CommandParameter is SchoolNotice).ToArray();
                Require(rows.Select(button => ((SchoolNotice)button.CommandParameter!).Id).ToHashSet().SetEquals(notices.Select(notice => notice.Id)),
                    $"{size} all five long notices remain reachable from the archive", checks);
                string archivedId = model.Notices.Last(notice => highlights.All(button =>
                    ((SchoolNotice)button.CommandParameter!).Id != notice.Id)).Id;
                var archived = notices.Single(notice => notice.Id == archivedId);
                var archivedRow = rows.Single(button => ((SchoolNotice)button.CommandParameter!).Id == archived.Id);
                archivedRow.BringIntoView();
                await WaitForLayout();
                await Invoke(archivedRow);
                await WaitForNotice(() => model.SelectedNotice?.Id == archived.Id);
                CheckOriginalNotice(archived, "The archived headline opens its exact long notice");
                await CloseNotices();
                Require(Plan().Pages is [{ Slots.Length: 6 }] && Plan().CurrentPage == 0,
                    $"{size} closing crowded notices returns to the same six subjects", checks);

                feed.Homework = homework;
                await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                model.RefreshNoticesCommand.Execute(null);
                await WaitForNotice(() => model.AllCards.Count == homework.Length);
                await WaitForLayout();
                var onePageDense = Plan();
                CheckCoverage(onePageDense, "One Page");
                Require(onePageDense.Pages.Length <= 3,
                    $"{size} overflow continues One Page packing instead of spreading twelve subjects over many full-text pages", checks);
                if (onePageDense.Pages.Length > 1)
                    Require(HasPageCounter(window, onePageDense.Pages.Length),
                        $"{size} the overflowing One Page mode explains how to continue without changing modes", checks);

                await Switch("BoardModeDistance");
                await CheckDistancePages(23, "standard");
                model.UseLargeBoardDistanceTextCommand.Execute(null);
                await WaitForLayout();
                var largeDistance = await CheckDistancePages(26, "large");
                await GoTo(PageOf(Plan(), homework[0].Id));
                var longCard = CardButtons(window).Single(button => ((BoardCard)button.CommandParameter!).SubjectId == homework[0].Id);
                Require(HasReadingCue(longCard),
                    $"{size} the long assignment has its own continuation in distance mode", checks);
                int previousPage = Plan().CurrentPage;
                await Invoke(longCard);
                await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                Require(Named<TextBlock>(window, "FullAssignmentBody").Text == veryLongBody,
                    $"{size} distance continuation presents the entire original assignment body", checks);
                await Invoke(Named<Button>(window, "ReturnFromAssignmentDetail"));
                await WaitForNotice(() => !model.HasDetail && !window.IsReadingOverlayAnimating);
                Require(Plan().CurrentPage == previousPage, $"{size} assignment continuation returns to its source page", checks);

                var target = onePageDense.Pages.SelectMany(page => page.Slots.Skip(1).Where(slot =>
                        PageOf(largeDistance, slot.Subject) != PageOf(largeDistance, page.Slots[0].Subject) &&
                        PageOf(largeDistance, slot.Subject) > 0))
                    .LastOrDefault() ?? throw new InvalidOperationException($"{size} fixture needs an anchor that moves to a different page than the first visible subject.");
                await Switch("BoardModeOnePage");
                await GoTo(PageOf(onePageDense, target.Subject));
                var selected = CardButtons(window).Single(button => ((BoardCard)button.CommandParameter!).SubjectId == target.Subject);
                window.AnimationPreference = () => true;
                var mark = Named<Border>(window, "BoardReadingMark");
                bool shown = false;
                mark.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Visual.OpacityProperty && mark.Opacity > 0) shown = true;
                };
                Require(selected.Focus(NavigationMethod.Tab), $"{size} a non-first subject accepts keyboard focus", checks);
                await Switch("BoardModeDistance");
                Require(Plan().CurrentPage == PageOf(largeDistance, target.Subject) &&
                        CardButtons(window).Any(button => ((BoardCard)button.CommandParameter!).SubjectId == target.Subject),
                    $"{size} moving focus to the mode button still follows the exact selected subject onto its distance page", checks);
                await WaitForNotice(() => !board.IsBoardAnimating);
                var destination = Plan().Pages[Plan().CurrentPage].Slots.Single(slot => slot.Subject == target.Subject);
                Require(shown && mark.Opacity == 0 && !mark.IsHitTestVisible &&
                        mark.RenderTransform is Avalonia.Media.TranslateTransform offset &&
                        destination.Bounds.Contains(new Point(offset.X, offset.Y)),
                    $"{size} only the moved reading target gets a temporary, non-interactive margin mark", checks);
                await Snapshot(window, output, $"{size}-distance-anchored.png");
                await Switch("BoardModeOnePage");
                Require(Plan().CurrentPage == PageOf(onePageDense, target.Subject) &&
                        CardButtons(window).Any(button => ((BoardCard)button.CommandParameter!).SubjectId == target.Subject),
                    $"{size} switching back keeps the same subject without moving focus back onto a card first", checks);

                windows.Add(new { size, viewport = WindowSize(window), notices = notices.Length, homework = homework.Length, readableCards,
                    onePagePages = onePageDense.Pages.Length, distancePages = largeDistance.Pages.Length, anchor = target.Subject });

                void CheckOriginalNotice(NoticeReadingFeed.NoticeRowData notice, string check) =>
                    Require(model.SelectedNotice?.Id == notice.Id && model.SelectedNotice.DisplayTitle == notice.Title &&
                            Named<TextBlock>(window, "NoticeBody").Text == notice.Body, $"{size} {check}", checks);

                async Task CloseNotices()
                {
                    await Invoke(Named<Button>(window, "CloseNotices"));
                    await WaitForNotice(() => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                }

                async Task Switch(string id)
                {
                    var header = Named<Button>(window, id);
                    Require(header.Focus(NavigationMethod.Tab), $"{size} the mode switch accepts keyboard focus", checks);
                    await Invoke(header);
                }

                async Task GoTo(int page)
                {
                    while (Plan().CurrentPage != page)
                    {
                        int current = Plan().CurrentPage;
                        await Invoke(Named<Button>(window, page < current ? "PreviousBoardPage" : "NextBoardPage"));
                        Require(Math.Abs(Plan().CurrentPage - current) == 1, $"{size} manually advanced exactly one page", checks);
                    }
                }

                void CheckCoverage(LayoutReplay plan, string mode) =>
                    Require(plan.Pages.SelectMany(page => page.Slots).Select(slot => slot.Subject)
                            .SequenceEqual(model.AllCards.Select(card => card.SubjectId)),
                        $"{size} {mode} keeps all {homework.Length} assignments once and in order", checks);

                async Task<LayoutReplay> CheckDistancePages(double floor, string preset)
                {
                    var plan = Plan();
                    Require(model.BoardDistanceActive && plan.Pages.Length > 1 &&
                            HasPageCounter(window, plan.Pages.Length),
                        $"{size} the {preset} distance layout has a distinct manual homework pager", checks);
                    CheckCoverage(plan, $"Distance {preset}");
                    List<double> bodies = [];
                    for (int page = 0; page < plan.Pages.Length; page++)
                    {
                        await GoTo(page);
                        bodies.AddRange(CardButtons(window).SelectMany(button => VisibleText(button))
                            .Where(label => label.Classes.Contains("homework-paragraph")).Select(label => label.FontSize));
                    }
                    Require(bodies.Count > 0 && bodies.Min() >= floor,
                        $"{size} {preset} distance body text stays at least {floor} DIP across all pages", checks);
                    return plan;
                }
            }
            finally { window.Close(); }
        }

        static int PageOf(LayoutReplay plan, string id) =>
            Array.FindIndex(plan.Pages, page => page.Slots.Any(slot => slot.Subject == id));
    }
}
