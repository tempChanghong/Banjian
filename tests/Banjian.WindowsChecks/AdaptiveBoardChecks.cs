using System.Net;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static async Task CheckExtremes(string profile, string output, List<string> checks)
    {
        var empty = await Open(Path.Combine(profile, "empty"), 1280, 720, BoardPresentation.Spread, trialCards: []);
        Rect emptyCanvas = CanvasBounds(empty.Window);
        try
        {
            Require(!CardButtons(empty.Window).Any() && empty.Window.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsEffectivelyVisible && text.Text == "今天还没有作业"),
                "Empty board has an explicit empty state without empty card frames", checks);
            await Snapshot(empty.Window, output, "10-empty.png");
        }
        finally { empty.Window.Close(); }

        var one = await Open(Path.Combine(profile, "one"), 1280, 720, BoardPresentation.Spread,
            trialCards: [TrialBoard.Cards.Single(card => card.SubjectId == "chinese")]);
        try
        {
            Require(CanvasBounds(one.Window) == emptyCanvas && CoversCanvas(one.Window) && CardButtons(one.Window).Count() == 1,
                "One short subject uses the whole page with no empty subject regions", checks);
            await Snapshot(one.Window, output, "11-one-subject.png");
        }
        finally { one.Window.Close(); }

        string uninterrupted = "https://example.invalid/" + new string('W', 117) + "/ABC27";
        const string wholeWord = "ReadingBuddy";
        string original = new string('课', 51) + " " + wholeWord + "。\n交作业时写下来源 " + uninterrupted + "。\n最后一行：保留全文。";
        BoardCard example = new("math", "数学", "长英文链接换行", original, "明早 08:00 前");
        var sparse = await Open(Path.Combine(profile, "sparse"), 1280, 720, BoardPresentation.Spread, trialCards: [example]);
        try
        {
            var card = CardButtons(sparse.Window).Single();
            var text = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == original);
            Require(CanvasBounds(sparse.Window) == emptyCanvas && CoversCanvas(sparse.Window) && CompleteAndWrapped(text, original),
                "One subject fills exactly the same canvas as the empty board and wraps long tokens in place", checks);
            int word = original.IndexOf(wholeWord, StringComparison.Ordinal);
            int offset = 0;
            var lines = text.TextLayout.TextLines;
            bool intact = false;
            for (int line = 0; line < lines.Count; line++)
            {
                int end = offset + lines[line].Length;
                if (line > 0 && word >= offset && word + wholeWord.Length <= end) intact = true;
                offset = end;
            }
            Require(intact, "An ordinary word at the line end moves intact onto the next line", checks);
            await Snapshot(sparse.Window, output, "11-one-card-token.png");
        }
        finally { sparse.Window.Close(); }

        string huge = string.Join('\n', Enumerable.Range(1, 135).Select(n => $"第 {n} 段，核对 82–83 页题号，注明取值范围。 {uninterrupted}")) + "\n唯一末尾 A19";
        BoardCard[] withLong = TrialBoard.Cards.Select(c => c.IsFeatured ? c with { Body = huge } : c).ToArray();
        var longWork = await Open(Path.Combine(profile, "very-long"), 1280, 720, BoardPresentation.Spread, trialCards: withLong);
        try
        {
            var cards = CardButtons(longWork.Window).ToArray();
            Require(CanvasBounds(longWork.Window) == emptyCanvas && CoversCanvas(longWork.Window),
                "The six subjects share the same full plane with no gaps or overlapping zones", checks);
            Require(cards.Length == 6 && cards.Count(c => (AutomationProperties.GetName(c) ?? "").Contains("预览", StringComparison.Ordinal)) == 1,
                "An extreme assignment alone becomes an explicit preview, leaving the five other subjects in full", checks);
            await Snapshot(longWork.Window, output, "12-only-long-card-preview.png");
            await Invoke(ReaderFor(longWork.Window, cards.Single(c => ((BoardCard)c.CommandParameter!).IsFeatured)));
            var full = Named<TextBlock>(longWork.Window, "FullAssignmentBody");
            Require(full.Text == huge && CompleteAndWrapped(full, huge) && full.GetVisualAncestors().OfType<ScrollViewer>()
                .Any(s => s.Extent.Height > s.Viewport.Height), "The full reader keeps the original including its unique tail and long tokens", checks);
            var scroller = full.GetVisualAncestors().OfType<ScrollViewer>().First();
            scroller.ScrollToEnd();
            await Snapshot(longWork.Window, output, "13-very-long-detail-tail.png");
        }
        finally { longWork.Window.Close(); }

        BoardCard[] many = Enumerable.Range(1, 15).Select(n => new BoardCard($"subject-{n}", $"科目 {n}",
            $"独立练习 {n}", $"完成练习第 {n} 页。写出完整过程并自查。", "周一前")).ToArray();
        var crowded = await Open(Path.Combine(profile, "crowded"), 840, 600, BoardPresentation.Spread, trialCards: many);
        try
        {
            var paths = new List<string>();
            Button next = Named<Button>(crowded.Window, "NextBoardPage");
            Button previous = Named<Button>(crowded.Window, "PreviousBoardPage");
            var pager = Named<Border>(crowded.Window, "HomeworkPager");
            var pageStatus = Named<TextBlock>(crowded.Window, "BoardPageStatus");
            var viewport = Named<Control>(crowded.Window, "HomeworkMotionViewport");
            Require(pager.TranslatePoint(new Point(pager.Bounds.Width, 0), crowded.Window) is { } pagerRight &&
                    viewport.TranslatePoint(new Point(viewport.Bounds.Width, viewport.Bounds.Height), crowded.Window) is { } viewportRight &&
                    pagerRight.X <= viewportRight.X + 1 && pagerRight.Y >= viewportRight.Y - 1 &&
                    next.Bounds.Size == previous.Bounds.Size && next.Bounds is { Width: >= 48, Height: >= 44 } &&
                    pager.Bounds.Height == 48 && !previous.IsEnabled && pageStatus.Text?.StartsWith("1 /", StringComparison.Ordinal) == true,
                "The right-aligned homework pager keeps its chevrons equally sized and below the board content", checks);
            Require(ChevronColor(previous) != ChevronColor(next) &&
                previous.Foreground is ISolidColorBrush previousInk && ChevronColor(previous) == previousInk.Color &&
                next.Foreground is ISolidColorBrush nextInk && ChevronColor(next) == nextInk.Color,
                "The disabled page arrow follows the subdued button foreground", checks);
            string first = ((BoardCard)CardButtons(crowded.Window).First().CommandParameter!).SubjectId;
            await Task.Delay(220);
            Require(((BoardCard)CardButtons(crowded.Window).First().CommandParameter!).SubjectId == first,
                "Crowded board stays on the same page until manually advanced", checks);
            await Snapshot(crowded.Window, output, "14-crowded-manual-pages.png");
            Require(next.Focus(NavigationMethod.Tab), "The next page is reachable from the keyboard", checks);
            while (true)
            {
                paths.AddRange(CardButtons(crowded.Window).Select(c => ((BoardCard)c.CommandParameter!).SubjectId));
                if (!next.IsEnabled) break;
                await Invoke(next);
            }
            Require(paths.SequenceEqual(many.Select(c => c.SubjectId)), "Every record appears once in the original order across manual pages", checks);
            Require(previous.IsFocused && previous.IsEnabled && !next.IsEnabled,
                "The last page leaves keyboard focus on the available previous page control", checks);
            await Snapshot(crowded.Window, output, "14b-last-page.png");
            while (previous.IsEnabled) await Invoke(previous);
            Require(next.IsFocused && next.IsEnabled && !previous.IsEnabled &&
                    crowded.Model.BoardDockDate == "11/30",
                "Returning to the first page leaves focus on Next and keeps the board date", checks);
        }
        finally { crowded.Window.Close(); }

        static Color ChevronColor(Button button) =>
            button.Content is ClassroomIcon { IsEffectivelyVisible: true, Foreground: ISolidColorBrush brush }
                ? brush.Color : throw new InvalidOperationException("Missing visible page chevron.");

        string noticeProfile = Path.Combine(profile, "long-notices");
        new SchoolNoticeProfile(noticeProfile).Save(new("https://127.0.0.1/", "SAMPLE", "DISPLAY",
            new("isolated-fixture", "fixture-binding", "fixture-school", "高二 4 班")));
        using var http = new HttpClient(new ExtremeNoticeFeed(huge, uninterrupted));
        var notices = await Open(noticeProfile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
        try
        {
            await WaitForNotice(() => notices.Model.Notices.Count == 11);
            var strip = notices.Window.GetVisualDescendants().OfType<NoticeStrip>()
                .Single(control => control.IsEffectivelyVisible);
            var previews = strip.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.CommandParameter is SchoolNotice).ToArray();
            Require(previews.Length == 3 &&
                    previews.Select(button => ((SchoolNotice)button.CommandParameter!).Id).Distinct().Count() == 3 &&
                    previews[0].CommandParameter is SchoolNotice { IsUrgent: true },
                "The notice band keeps three distinct shortcuts and leads with the urgent notice", checks);
            await Snapshot(notices.Window, output, "15-long-notice-preview.png");
            await Invoke(previews[0]);
            var body = Named<TextBlock>(notices.Window, "NoticeBody");
            Require(CompleteAndWrapped(body, huge) && notices.Model.Notices.Count == 11,
                "Direct preview opens exact full notice in the same window and retains all eleven notices", checks);
            await Snapshot(notices.Window, output, "16-long-notice-reader.png");
        }
        finally { notices.Window.Close(); }
    }

    private static Rect CanvasBounds(Window window)
    {
        var surface = Named<Canvas>(window, "HomeworkCanvas");
        return new Rect(surface.TranslatePoint(new Point(0, 0), window)!.Value, surface.Bounds.Size);
    }

    private static bool CoversCanvas(Window window)
    {
        Rect canvas = CanvasBounds(window);
        var zones = CardButtons(window).Select(button =>
            new Rect(button.TranslatePoint(new Point(0, 0), window)!.Value, button.Bounds.Size)).ToArray();
        return zones.Length > 0 && zones.All(zone =>
            zone.X >= canvas.X - 1 && zone.Y >= canvas.Y - 1 &&
            zone.Right <= canvas.Right + 1 && zone.Bottom <= canvas.Bottom + 1) &&
            zones.Sum(zone => zone.Width * zone.Height) >= canvas.Width * canvas.Height * .997 &&
            zones.SelectMany((zone, i) => zones.Skip(i + 1).Select(zone.Intersect))
                .All(overlap => overlap.Width <= 1 || overlap.Height <= 1);
    }
    private static bool CompleteAndWrapped(TextBlock text, string expected) =>
        text.IsEffectivelyVisible && text.Text == expected && text.TextLayout.TextLines.Count > 1 &&
        text.TextLayout.TextLines.Sum(line => line.Length) >= expected.Length &&
        text.TextLayout.TextLines.All(line => !line.HasCollapsed && line.Width <= text.Bounds.Width + 2);

    private sealed class ExtremeNoticeFeed(string content, string longToken) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.IsLoopback != true ||
                request.RequestUri.AbsolutePath != "/api/v2/classroom-screens/feed")
                throw new InvalidOperationException("Unexpected fixture address");
            string boardDate = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["boardDate"]
                ?? throw new InvalidOperationException("Missing fixture board date");
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    success = true,
                    data = new
                    {
                        boardDate, workspaceIds = new[] { "scope" }, generatedAt = now, nextAfterId = (string?)null,
                        items = Enumerable.Range(1, 11).Select(i => new
                        {
                            id = i.ToString(), type = "NOTICE", status = "PUBLISHED", revision = 1,
                            title = $"教务提醒 {i} " + longToken, content,
                            priority = i == 1 ? "URGENT" : "NORMAL", publishAt = now.AddMinutes(-i),
                            targets = new[] { new { workspaceId = "scope", workspace = new { name = "高二 4 班" } } }
                        })
                    }
                })
            };
            return Task.FromResult(response);
        }
    }
}
