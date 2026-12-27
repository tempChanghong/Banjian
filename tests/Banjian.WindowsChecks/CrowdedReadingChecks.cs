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
                int readableCards = CardButtons(window).Count(button => VisibleText(button).Any(label =>
                    label.Classes.Contains("homework-paragraph") && Text(label).Length > 0));
                Require(readableCards >= 4, $"{size} at least four subjects keep readable text under dense One Page packing", checks);
                Require(highlights.Length == 3 && archive.IsEffectivelyEnabled && model.NoticeRemainingCount == 2 &&
                        archive.Content is string archiveText && archiveText.Contains("另有 2 条", StringComparison.Ordinal) &&
                        ((SchoolNotice)highlights[0].CommandParameter!).Id == notices[0].Id &&
                        highlights.All(button => button.IsEffectivelyEnabled && button.Bounds.Width >= 44 &&
                            AutomationProperties.GetName(button) == ((SchoolNotice)button.CommandParameter!).DisplayTitle),
                    $"{size} three notice headlines are individually reachable, urgent comes first, and the archive advertises two more notices", checks);
                await Snapshot(window, output, $"{size}-crowded-one-page.png");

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
                    Require(VisibleText(Named<Border>(window, "HomeworkPager")).Any(label =>
                            Text(label) == (board.Bounds.Width < 900 ? "手动续页" : "一页放不下 · 手动续页")),
                        $"{size} the overflowing One Page mode explains how to continue without changing modes", checks);

                await Switch("BoardModeDistance");
                await CheckDistancePages(23, "standard");
                model.UseLargeBoardDistanceTextCommand.Execute(null);
                await WaitForLayout();
                var largeDistance = await CheckDistancePages(26, "large");
                await GoTo(PageOf(Plan(), homework[0].Id));
                var longCard = CardButtons(window).Single(button => ((BoardCard)button.CommandParameter!).SubjectId == homework[0].Id);
                Require(VisibleText(longCard).Any(label => Text(label).Contains("阅读全文", StringComparison.Ordinal)),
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
                            Text(Named<TextBlock>(window, "BoardPageStatus")).Contains("作业", StringComparison.Ordinal) &&
                            VisibleText(Named<Border>(window, "HomeworkPager")).Any(label =>
                                Text(label).Contains("手动续页", StringComparison.Ordinal)),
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
