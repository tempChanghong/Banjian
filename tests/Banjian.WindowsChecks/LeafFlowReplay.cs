using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int RunLeafReplay(string output, bool compareModes = false)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource();
        var runs = new List<LeafRun>();
        var checks = new List<string>();
        string? failure = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var samples = LayoutSamples().ToArray();
                (int Width, int Height)[] sizes = [(1280, 720), (840, 600)];
                foreach (var (width, height) in sizes)
                {
                    foreach (var sample in samples)
                    {
                        bool leafFirst = runs.Count / 2 % 2 != 0;
                        foreach (bool leaf in new[] { leafFirst, !leafFirst })
                        {
                            string engine = compareModes ? (leaf ? "one-page" : "adaptive") : (leaf ? "leaf" : "current");
                            var (window, _) = await Open(Path.Combine(profile, sample.Name, width.ToString(), engine),
                                width, height, BoardPresentation.Spread, trialCards: sample.Cards,
                                startReplay: compareModes || leaf, layoutModes: compareModes ? leaf : null);
                            try
                            {
                                var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                                var replay = board.CaptureLayoutReplay();
                                var slots = replay.Pages.SelectMany(page => page.Slots).ToArray();
                                var canvas = CanvasBounds(window);
                                if (!slots.Select(s => s.Subject).Order().SequenceEqual(sample.Cards.Select(c => c.SubjectId).Order()))
                                    throw new InvalidOperationException($"{sample.Name}/{engine}: item missing or repeated.");
                                if ((leaf || compareModes) && sample.Cards.Length > 0 && !CoversCanvas(window))
                                    throw new InvalidOperationException($"{sample.Name}/{width}: placements leave a seam or overlap.");

                                var texts = CardButtons(window).SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>()
                                    .Where(text => text.IsEffectivelyVisible && text.Classes.Contains("homework-paragraph"))).ToArray();
                                double? minBody = texts.Length == 0 ? null : texts.Min(t => t.FontSize);
                                if ((leaf || compareModes) && minBody < 18)
                                    throw new InvalidOperationException($"{sample.Name}/{width}: body size below the replay floor.");
                                int unexpectedLines = UnexpectedBodyBreaks(window);
                                if ((leaf || compareModes) && unexpectedLines > 0)
                                    throw new InvalidOperationException($"{sample.Name}/{width}: a planned full assignment was clipped.");
                                int fullOnFirstPage = replay.Pages[0].Slots.Count(s => !s.Preview);
                                runs.Add(new(sample.Name, sample.Daily, engine, width, height, window.RenderScaling,
                                    replay.PlanMilliseconds, replay.Pages.Length, fullOnFirstPage,
                                    slots.Count(s => s.Preview), minBody, unexpectedLines, canvas.Width, canvas.Height,
                                    replay.Pages.Select(p => p.Template).ToArray(),
                                    slots.Length == 0 ? 0 : slots.Average(s => s.Page + (s.Preview ? 1 : 0)),
                                    slots.Length == 0 ? 0 : slots.Max(s => s.Page + (s.Preview ? 1 : 0)), replay.OnePageOutcome));
                                bool narrowMixedSix = compareModes && leaf && width == 840 && sample.Name == "daily-6-mixed";
                                bool narrowShortSix = compareModes && leaf && width == 840 && sample.Name == "daily-6-short";
                                if (sample.Capture || narrowMixedSix || narrowShortSix)
                                    await Snapshot(window, output, $"{sample.Name}-{width}-{engine}.png");
                                if (compareModes && leaf && sample.Name == "daily-six")
                                    Require(replay.Pages.Length == 1 && fullOnFirstPage >= (width == 840 ? 4 : 6),
                                        $"Daily six-subject one-page layout preserves its full-text count at {width} DIP", checks);
                                if (narrowShortSix)
                                    Require(replay.Pages.Length == 1 && fullOnFirstPage == 6 && minBody >= 18,
                                        "840×600 keeps all six short assignments complete at 18 DIP or larger", checks);
                                if (narrowMixedSix)
                                {
                                    var expectedOrder = sample.Cards.Select(card => card.SubjectId);
                                    var displayedOrder = CardButtons(window).Select(button => ((BoardCard)button.CommandParameter!).SubjectId);
                                    Require(replay.Pages.Length == 1 && slots.Select(slot => slot.Subject).SequenceEqual(expectedOrder) &&
                                            displayedOrder.SequenceEqual(expectedOrder),
                                        "840×600 six-subject mixed work keeps the original reading order on a single page", checks);
                                    Require(fullOnFirstPage >= 4 && minBody >= 18,
                                        $"840×600 six-subject mixed work keeps at least four full assignments at 18 DIP or larger (observed {fullOnFirstPage})",
                                        checks);
                                    window.Width += 1 / window.RenderScaling;
                                    await WaitForLayout();
                                    var nudged = board.CaptureLayoutReplay();
                                    Require(nudged.Pages is [{ Slots: var resized }] && CoversCanvas(window) &&
                                            resized.Select(slot => (slot.Subject, slot.Preview))
                                                .SequenceEqual(slots.Select(slot => (slot.Subject, slot.Preview))),
                                        "One physical pixel of resize preserves the six-subject reading order and full-text choices", checks);
                                }
                                if (!compareModes && leaf && sample.Name == "one-long" && width == 1280)
                                    Require(replay.Pages.Length == 1 && slots.Count(s => s.Preview) == 1 &&
                                            replay.Pages[0].Slots.Count(s => !s.Preview) == 5,
                                        "One outlier keeps five complete subjects on the same page", checks);
                                if (!compareModes && leaf && sample.Name == "multi-long" && width == 1280)
                                    Require(replay.Pages.Length == 1 && slots.Count(s => s.Preview) == 3 &&
                                            replay.Pages[0].Slots.Count(s => !s.Preview) == 3,
                                        "Three records that cannot fit individually share the board with the three complete subjects", checks);
                                if (!compareModes && leaf && sample.Name == "many-subjects" && width == 840)
                                    Require(replay.Pages.Length > 1 && slots.Select(s => s.Subject)
                                            .SequenceEqual(sample.Cards.Select(c => c.SubjectId)),
                                        "Manual pages preserve every subject in order", checks);
                                if (!compareModes && leaf && sample.Name == "multi-long-readable" && width == 1280)
                                    Require(replay.Pages.Length <= 2 && slots.Length == 6 && slots.All(slot => !slot.Preview),
                                        "The original four-paragraph assignments stay complete in at most two pages", checks);
                                if (!compareModes && leaf && sample.Name == "multi-long-page-turn" && width == 1280)
                                {
                                    Require(replay.Pages.Length == 2 && slots.All(slot => !slot.Preview),
                                        "Three moderately long assignments use two pages with no preview", checks);
                                    await CheckRenderedLeafPages(window, replay, output, checks);
                                }
                                if (leaf && sample.Name == "long-token")
                                {
                                    var body = texts.Single();
                                    int wordStart = body.Text!.IndexOf("ReadingBuddy", StringComparison.Ordinal);
                                    int offset = 0;
                                    bool intact = false;
                                    foreach (var line in body.TextLayout.TextLines)
                                    {
                                        int end = offset + line.Length;
                                        intact |= wordStart >= offset && wordStart + "ReadingBuddy".Length <= end;
                                        offset = end;
                                    }
                                    Require(intact && body.Text.Contains("/ABC27", StringComparison.Ordinal) && unexpectedLines == 0,
                                        $"The word stays intact and the entire long URL is laid out at {width} DIP", checks);
                                }
                            }
                            finally { window.Close(); }
                        }
                    }
                }

                if (compareModes)
                {
                    await CheckOnePageBoundary(profile, output, checks);
                    await CheckOnePageComposition(profile, output, checks);
                }
                else await CheckLeafLiveChanges(profile, output, checks);
            }
            catch (Exception error)
            {
                failure = error.ToString();
                Console.Error.WriteLine(failure);
            }
            finally
            {
                File.WriteAllText(Path.Combine(output, "replay.json"), JsonSerializer.Serialize(new
                {
                    status = failure is null ? "PASSED" : "FAILED", failure, checks, runs,
                    timing = "Planning measurements on live Win32/Avalonia, excluding capture, network, and window creation."
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return failure is null ? 0 : 1;
    }

    private static int UnexpectedBodyBreaks(Window window)
    {
        // A primary edit action can now represent either a complete assignment or a preview.
        var layout = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single().CaptureLayoutReplay();
        var previews = layout.Pages[layout.CurrentPage].Slots.Where(slot => slot.Preview).Select(slot => slot.Subject).ToHashSet();
        return CardButtons(window).Where(button => !previews.Contains(((BoardCard)button.CommandParameter!).RecordId))
            .SelectMany(button => button.GetVisualDescendants().OfType<TextBlock>())
            .Count(text => text.IsEffectivelyVisible && text.Classes.Contains("homework-paragraph") &&
                (!IsCompleteText([text], text.Text!) || text.TextLayout.Height > text.Bounds.Height + 1 ||
                    text.TextLayout.TextLines.Any(line => line.Width > text.Bounds.Width + 2)));
    }

    private static async Task CheckRenderedLeafPages(Window window, LayoutReplay replay, string output, List<string> checks)
    {
        for (int page = 0; page < replay.Pages.Length; page++)
        {
            var subjectIds = CardButtons(window).Select(button => ((BoardCard)button.CommandParameter!).SubjectId);
            Require(subjectIds.SequenceEqual(replay.Pages[page].Slots.Select(slot => slot.Subject)) &&
                    CoversCanvas(window) && UnexpectedBodyBreaks(window) == 0,
                $"Long assignment page {page + 1} renders all planned subjects and keeps their full text", checks);
            if (page + 1 < replay.Pages.Length)
                await Invoke(Named<Button>(window, "NextBoardPage"));
        }
        var firstSubject = CardButtons(window).First();
        string subject = ((BoardCard)firstSubject.CommandParameter!).SubjectId;
        await Invoke(firstSubject);
        await Invoke(window.GetVisualDescendants().OfType<Button>().First(button =>
            button.IsEffectivelyVisible && ReferenceEquals(button.Command, ((BoardViewModel)window.DataContext!).CloseDetailCommand)));
        Require(CardButtons(window).First().CommandParameter is BoardCard returned && returned.SubjectId == subject,
            "Returning from an assignment reader retains its board page", checks);
        await Snapshot(window, output, "multi-long-page-turn-1280-leaf-page-two.png");
    }

    private static async Task CheckLeafLiveChanges(string profile, string output, List<string> checks)
    {
        var (window, model) = await Open(Path.Combine(profile, "stability"), 840, 600, BoardPresentation.Spread,
            trialCards: LayoutSamples().Single(s => s.Name == "many-subjects").Cards, startReplay: true);
        try
        {
            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            await Invoke(Named<Button>(window, "NextBoardPage"));
            LayoutReplay previous = board.CaptureLayoutReplay();
            for (int sequence = 1; sequence <= 10; sequence++)
            {
                bool stable = true;
                for (int revision = 1; revision <= 3; revision++)
                {
                    string title = revision == 2 ? $"通知修订 {sequence} · " + new string('测', 230) :
                        $"通知 {sequence} · " + (revision == 1 ? "明早交周练" : "明早交订正后的周练");
                    string priority = revision == 2 && sequence % 2 == 0 ? "URGENT" : "NORMAL";
                    var feed = Enumerable.Range(1, sequence).Select(i => new SchoolNotice($"notice-{sequence}-{i}", revision,
                        i == 1 ? title : $"其他通知 {i}", "原文保留。", i == 1 ? priority : "NORMAL",
                        "离线样本", "全班", default, null)).ToArray();
                    model.SetLayoutReplayNotices(feed);
                    await WaitForLayout();
                    LayoutReplay next = board.CaptureLayoutReplay();
                    string headline = priority == "URGENT" ? "紧急 · " + title : title;
                    bool visible = window.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                        t.IsEffectivelyVisible && t.Classes.Contains("board-front-title") && t.Text == headline);
                    stable &= visible && next.Builds == previous.Builds && next.CurrentPage == previous.CurrentPage &&
                        next.Pages[next.CurrentPage].Slots.SequenceEqual(previous.Pages[previous.CurrentPage].Slots);
                }
                Require(stable, $"Notice sequence {sequence} updates three real headlines without moving subjects or replanning", checks);
            }
            await Snapshot(window, output, "notice-revisions-page-two.png");
            await Invoke(Named<Button>(window, "DockNotices"));
            Require(model.NoticeCenterOpen && model.Notices.Count == 10 && model.SelectedNotice?.Content == "原文保留。",
                "Ten replay notices remain available with their original text", checks);
            await Invoke(Named<Button>(window, "CloseNotices"));

            string anchor = previous.Pages[previous.CurrentPage].Slots.First().Subject;
            double baseWidth = window.Width;
            double physicalPixel = 1 / window.RenderScaling;
            for (int i = 0; i < 8; i++)
            {
                window.Width = baseWidth + (i % 2 == 0 ? physicalPixel : 0);
                await WaitForLayout();
                var actual = board.CaptureLayoutReplay();
                Require(actual.Pages[actual.CurrentPage].Slots.Any(s => s.Subject == anchor) &&
                        actual.Pages.Length == previous.Pages.Length &&
                        actual.Pages.Select(p => p.Template).SequenceEqual(previous.Pages.Select(p => p.Template)) &&
                        UnexpectedBodyBreaks(window) == 0,
                    $"One-pixel viewport change {i + 1} retains the reading anchor, template and full text", checks);
            }
        }
        finally { window.Close(); }

        var boundary = await Open(Path.Combine(profile, "column-boundary"), 1150, 720, BoardPresentation.Spread,
            trialCards: LayoutSamples().Single(s => s.Name == "daily-5-short").Cards, startReplay: true);
        try
        {
            var board = boundary.Window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            double pixel = 1 / boundary.Window.RenderScaling;
            // Isolate the actual planner breakpoint from proportional window margins and rounding.
            board.Width = 1080 + pixel;
            await WaitForLayout();
            var wide = board.CaptureLayoutReplay();
            double aboveWidth = board.Bounds.Width;
            board.Width = 1080 - pixel;
            await WaitForLayout();
            double belowWidth = board.Bounds.Width;
            var narrow = board.CaptureLayoutReplay();
            Require(aboveWidth >= 1080 && belowWidth < 1080 && wide.Pages[0].Template == "grid-3c" &&
                    narrow.Pages[0].Template == wide.Pages[0].Template && UnexpectedBodyBreaks(boundary.Window) == 0,
                "A small move across the actual two-to-three column breakpoint retains the readable template", checks);
        }
        finally { boundary.Window.Close(); }
    }

    private static IEnumerable<LeafSample> LayoutSamples()
    {
        var standard = TrialBoard.Cards;
        const string shortTask = "订正课堂练习，写清解题过程。明天带作业本。";
        const string bilingualTask = "完成 Reading B。圈画第 2–4 段的转折词，写两句 summary，再核对词汇 1–18。";
        const string paragraph = "先在课本上找出原文，再把原因写在记录本上。核对题号、计量单位和提交顺序，找出一处可以补充的证据。";
        BoardCard[] Multi(int count, int lines, bool mixed = false) => Enumerable.Range(0, count).Select(i =>
            new BoardCard($"subject-{i}", new[] { "语文", "数学", "英语", "物理", "化学", "历史", "地理", "生物" }[i % 8],
                "", string.Join("\n\n", Enumerable.Repeat(mixed && i % 2 == 1 ? bilingualTask : shortTask, 1 + (i + lines) % lines)),
                i % 2 == 0 ? "明早 08:00 前" : "", Bring: i % 4 == 0 ? "尺和笔记本" : "")).ToArray();
        yield return new("daily-six", true, standard, true);
        yield return new("daily-one", true, [standard[1]], true);
        yield return new("daily-two", true, [standard[1], standard[3]]);
        yield return new("daily-three", true, [standard[0], standard[1], standard[3]]);
        yield return new("daily-four", true, [standard[1], standard[2], standard[3], standard[5]]);
        yield return new("daily-five", true, standard[..5]);
        yield return new("daily-one-mixed", true, [standard[2] with { Body = bilingualTask }]);
        yield return new("daily-one-option", true, [standard[0] with { Body = shortTask }]);
        for (int count = 2; count <= 7; count++)
        {
            yield return new($"daily-{count}-short", true, Multi(count, 2));
            yield return new($"daily-{count}-mixed", true, Multi(count, 4, true));
        }
        yield return new("empty", false, []);
        yield return new("one-long", false, standard.Select(c => c.SubjectId == "math"
            ? c with { Body = string.Join("\n\n", Enumerable.Repeat(paragraph, 135)) + "\n原文末行" } : c).ToArray(), true);
        yield return new("multi-long", false, Multi(6, 2).Select((c, i) => i < 3
            ? c with { Body = string.Join("\n\n", Enumerable.Repeat(paragraph, 10)) } : c).ToArray(), true);
        yield return new("multi-long-readable", false, Multi(6, 2).Select((c, i) => i < 3
            ? c with { Body = string.Join("\n\n", Enumerable.Repeat(paragraph, 4)) } : c).ToArray(), true);
        // The slimmer notice band now leaves room for four paragraphs. Still exercise manual paging.
        yield return new("multi-long-page-turn", false, Multi(6, 2).Select((c, i) => i < 3
            ? c with { Body = string.Join("\n\n", Enumerable.Repeat(paragraph, 5)) } : c).ToArray(), true);
        yield return new("many-subjects", false, Enumerable.Range(1, 15).Select(i =>
            new BoardCard($"many-{i}", $"科目 {i}", "", shortTask, "周一上课前")).ToArray());
        string longLink = "https://example.invalid/" + new string('W', 117) + "/ABC27";
        yield return new("long-token", false, [standard[2] with
        {
            Body = string.Concat(Enumerable.Repeat("核对", 22)) + " ReadingBuddy。\n" + longLink + "\n原文末行"
        }]);
    }

    private sealed record LeafSample(string Name, bool Daily, BoardCard[] Cards, bool Capture = false);
    private sealed record LeafRun(string Sample, bool Daily, string Engine, int Width, int Height, double Scale,
        double PlanMilliseconds, int Pages, int FullOnFirstPage, int Previews, double? MinBody, int UnexpectedLines,
        double CanvasWidth, double CanvasHeight, string[] Templates, double MeanStepsToFullText, int MaxStepsToFullText,
        string? Outcome);
}
