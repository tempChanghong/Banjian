using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static async Task CheckDistanceProgression(string profile, string output, List<string> checks)
    {
        foreach (var (sample, width, height, maxPages) in new[]
        {
            ("daily-one", 1280, 720, 1), ("daily-two", 1706, 1018, 1), ("daily-5-mixed", 1706, 1018, 1),
            ("daily-three", 840, 600, 2), ("daily-6-short", 840, 600, 3)
        })
        {
            var cards = LayoutSamples().Single(s => s.Name == sample).Cards;
            var (window, model) = await Open(Path.Combine(profile, "distance-" + sample), width, height,
                BoardPresentation.Spread, trialCards: cards, startReplay: true);
            try
            {
                var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                if (sample == "daily-5-mixed")
                {
                    // Simulate fresh content arriving in distance mode before the
                    // overview has been measured. The cached plan may be smaller.
                    model.BoardDistanceCommand.Execute(null);
                    board.StartLayoutReplay(true);
                    await WaitForLayout();
                    await WaitForNotice(() => !board.IsBoardAnimating);
                    model.BoardOnePageCommand.Execute(null);
                    await WaitForLayout();
                    await WaitForNotice(() => !board.IsBoardAnimating);
                }
                var initial = ReadTypography(window);
                var overview = await ReadPages("overview");
                model.BoardDistanceCommand.Execute(null);
                var standard = await ReadPages("standard");
                model.UseLargeBoardDistanceTextCommand.Execute(null);
                var large = await ReadPages("large");
                Require(overview.All(p => standard[p.Key] >= p.Value && large[p.Key] >= standard[p.Key]) &&
                        (sample != "daily-one" || large.Values.Single() > standard.Values.Single()),
                    $"{sample}: every publication keeps or increases its body size, including across page breaks", checks);
                model.UseStandardBoardDistanceTextCommand.Execute(null);
                var again = await ReadPages("standard-again");
                Require(standard.All(p => again[p.Key] == p.Value),
                    $"{sample}: returning to standard restores its type sizes", checks);
                model.BoardOnePageCommand.Execute(null);
                await WaitForLayout();
                await WaitForNotice(() => !board.IsBoardAnimating);
                var returned = ReadTypography(window);
                Require(initial.Slots.SequenceEqual(returned.Slots) && initial.BodySizes.SequenceEqual(returned.BodySizes),
                    $"{sample}: changing presets preserves the original overview", checks);

                async Task<Dictionary<string, double>> ReadPages(string mode)
                {
                    await WaitForLayout();
                    await WaitForNotice(() => !board.IsBoardAnimating);
                    var plan = board.CaptureLayoutReplay();
                    var sizes = new Dictionary<string, double>();
                    for (int i = 0; i < plan.Pages.Length; i++)
                    {
                        int page = (plan.CurrentPage + i) % plan.Pages.Length;
                        while (board.CaptureLayoutReplay().CurrentPage != page)
                        {
                            int before = board.CaptureLayoutReplay().CurrentPage;
                            bool next = before < page;
                            await Invoke(Named<Button>(window, next ? "NextBoardPage" : "PreviousBoardPage"));
                            await WaitForNotice(() => !board.IsBoardAnimating && board.CaptureLayoutReplay().CurrentPage != before);
                        }
                        Require(ReadTypography(window).InkFits && CoversCanvas(window),
                            $"{sample} {mode} page {page + 1} fits the board", checks);
                        foreach (var button in CardButtons(window))
                            sizes.Add(((BoardCard)button.CommandParameter!).RecordId, VisibleText(button)
                                .Where(t => t.Classes.Contains("homework-paragraph")).Min(t => t.FontSize));
                        if (sample == "daily-one" && mode != "standard-again")
                            await Snapshot(window, output, $"distance-single-{mode}.png");
                    }
                    Require(plan.Pages.Length <= maxPages && plan.Pages.SelectMany(p => p.Slots).All(s => !s.Preview) &&
                            sizes.Keys.ToHashSet().SetEquals(cards.Select(c => c.RecordId)),
                        $"{sample} {mode}: full text in {plan.Pages.Length} page(s), minimum {sizes.Values.Min()} DIP", checks);
                    return sizes;
                }
            }
            finally { window.Close(); }
        }
    }

    private static async Task CheckOnePageBoundary(string profile, string output, List<string> checks)
    {
        await CheckDistanceProgression(profile, output, checks);
        OnePageMeasure[][] measured = [[new(65, 20), new(62, 21)], [new(55, 15)]];
        Require(OnePagePacking.Choose(measured, 85) is [false, false, true] &&
                OnePagePacking.Choose(measured, 34) is null,
            "Packing reduces the fewest subjects and rejects a physically impossible height", checks);

        await CheckPreviewTierPriority(profile, output, checks);

        var subjects = LayoutSamples().Single(s => s.Name == "multi-long-readable").Cards;
        // The spanning layout now fits the former six-paragraph preview in full.
        string five = LayoutSamples().Single(s => s.Name == "multi-long-page-turn").Cards[0].Body;
        string paragraph = five.Split("\n\n")[0];
        var longAssignment = subjects[0] with
        {
            Body = five + "\n\n" + paragraph,
            BringDate = "12 月 1 日"
        };
        subjects[0] = longAssignment;
        var formerLimit = await Open(Path.Combine(profile, "variable-boundary"), 1280, 720, BoardPresentation.Spread,
            trialCards: subjects, startReplay: true, layoutModes: true);
        try
        {
            var plan = formerLimit.Window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single().CaptureLayoutReplay();
            await Snapshot(formerLimit.Window, output, "variable-boundary.png");
            Require(plan.OnePageOutcome == "full" && plan.Pages is [{ Slots.Length: 6 }] &&
                    plan.Pages[0].Slots.All(s => !s.Preview) && CoversCanvas(formerLimit.Window) &&
                    UnexpectedBodyBreaks(formerLimit.Window) == 0,
                "The former preview boundary shows all six paragraphs and the neighboring subjects", checks);
        }
        finally { formerLimit.Window.Close(); }

        // Keep a genuinely longer entry for excerpt and reader focus coverage.
        subjects = subjects.ToArray();
        longAssignment = longAssignment with { Body = longAssignment.Body + "\n\n" + paragraph };
        subjects[0] = longAssignment;
        var (window, model) = await Open(Path.Combine(profile, "mode-switch"), 1280, 720, BoardPresentation.Spread,
            trialCards: subjects, startReplay: true, layoutModes: true);
        try
        {
            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            var one = board.CaptureLayoutReplay();
            Require(one.OnePageOutcome == "preview" && one.Pages is [{ Slots.Length: 6 }] &&
                    one.Pages[0].Slots.Count(s => s.Preview) is > 0 and < 6,
                "One-page mode keeps all subject headings and shortens only the subjects needed to fit", checks);
            Require(CardButtons(window).All(button => button.CommandParameter is BoardCard card &&
                    (!card.HasDeadline || button.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.Text == card.BoardDeadline && text.FontSize >= 12 && IsCompleteText([text], card.BoardDeadline)))),
                "One-page previews retain the fully visible deadline at its type floor", checks);

            Button WidePreview() => CardButtons(window).Single(button => Equals(button.CommandParameter, longAssignment));
            var preview = WidePreview();
            var previewLabels = VisibleText(preview).ToArray();
            var bodyLabels = previewLabels.Where(text => text.Classes.Contains("homework-paragraph")).ToArray();
            var excerpt = string.Join("\n\n", bodyLabels.Select(Text)).TrimEnd('…');
            bool FitsPreview(TextBlock text) => text.TranslatePoint(default, preview) is { } origin &&
                origin.Y >= -1 && origin.Y + text.TextLayout.Height <= preview.Bounds.Height + 1 &&
                text.TextLayout.Height <= text.Bounds.Height + 1 &&
                text.TextLayout.TextLines.All(line => !line.HasCollapsed && line.Width <= text.Bounds.Width + 2);
            Require(one.Pages[0].Slots.Single(slot => slot.Subject == longAssignment.SubjectId).Preview &&
                    bodyLabels.Sum(text => text.TextLayout.TextLines.Count) > 3 && bodyLabels.All(FitsPreview) &&
                    excerpt.EndsWith('。') && longAssignment.Body.StartsWith(excerpt, StringComparison.Ordinal),
                "The wide long-work preview fills spare height with more than three fitted lines of complete original text", checks);
            Require(previewLabels.Any(text => Text(text).Contains(longAssignment.Bring, StringComparison.Ordinal) && FitsPreview(text)) &&
                    previewLabels.Any(text => Text(text) == longAssignment.BoardBring && FitsPreview(text)) &&
                    HasReadingCue(preview),
                "The wide long-work preview keeps its fully visible carry item, carry date and reader entry", checks);
            await Snapshot(window, output, "same-board-one-page.png");

            string refreshedTitle = "临时通知 · " + new string('测', 230);
            model.SetLayoutReplayNotices([new SchoolNotice("leaf-preview-notice", 1, refreshedTitle, "请阅读原文。", "URGENT",
                "离线样本", "全班", default, null)]);
            await WaitForLayout();
            Require(board.CaptureLayoutReplay().Pages[0].Slots.SequenceEqual(one.Pages[0].Slots) &&
                    VisibleText(window).Any(text => text.Text == "紧急 · " + refreshedTitle),
                "A long urgent notice refresh preserves the long-work preview and all neighboring slots", checks);
            preview = WidePreview();
            var read = ReaderFor(window, preview);
            Require(read.Focus(), "The expanded preview remains a keyboard focus target", checks);
            await Invoke(read);
            Require(Named<TextBlock>(window, "FullAssignmentBody").Text == longAssignment.Body,
                "The expanded preview opens the exact original in the reader", checks);
            await Invoke(Named<Button>(window, "ReturnFromAssignmentDetail"));
            Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), ReaderFor(window, WidePreview())) &&
                    board.CaptureLayoutReplay().Pages[0].Slots.SequenceEqual(one.Pages[0].Slots),
                "Closing the reader returns focus to the same preview without moving the board", checks);
            await Invoke(Named<Button>(window, "BoardModeDistance"));
            var adaptable = board.CaptureLayoutReplay();
            Require(model.OnePageLayoutReplay == false && adaptable.OnePageOutcome is null && adaptable.Pages.Length > 1 &&
                    adaptable.Pages.SelectMany(page => page.Slots).All(slot => !slot.Preview),
                "The actual mode switch preserves complete bodies on manual pages", checks);
            await Snapshot(window, output, "same-board-adaptive.png");
            await Invoke(Named<Button>(window, "BoardModeOnePage"));
            Require(model.OnePageLayoutReplay == true && board.CaptureLayoutReplay().OnePageOutcome == "preview",
                "Switching back restores the one-page decision", checks);
        }
        finally { window.Close(); }

        var compactText = new BoardCard("compact-text", "英语", "", new string('i', 1800), "明早上课前");
        var countBoundary = await Open(Path.Combine(profile, "measured-not-counted"), 1280, 720, BoardPresentation.Spread,
            trialCards: [compactText], startReplay: true, layoutModes: true);
        try
        {
            var board = countBoundary.Window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            Require(board.CaptureLayoutReplay().OnePageOutcome == "full" && UnexpectedBodyBreaks(countBoundary.Window) == 0,
                "More than 1600 characters stay in full when their measured glyphs fit", checks);
        }
        finally { countBoundary.Window.Close(); }

        var fixedLines = compactText with
        {
            Body = string.Join('\n', Enumerable.Range(1, 15).Select(i => $"第 {i} 项。完成练习，标出证据与页码。"))
        };
        var edge = await Open(Path.Combine(profile, "height-boundary"), 1280, 850, BoardPresentation.Spread,
            trialCards: [fixedLines], startReplay: true, layoutModes: true);
        try
        {
            var board = edge.Window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            async Task<string?> AtHeight(double height)
            {
                edge.Window.Height = height;
                await WaitForLayout();
                return board.CaptureLayoutReplay().OnePageOutcome;
            }
            double shortHeight = 540, tallHeight = 850;
            Require(await AtHeight(shortHeight) == "preview" && await AtHeight(tallHeight) == "full",
                "The same source crosses from full text to an explicit preview as real canvas height falls", checks);
            while (tallHeight - shortHeight > 1)
            {
                double height = (tallHeight + shortHeight) / 2;
                if (await AtHeight(height) == "full") tallHeight = height;
                else shortHeight = height;
            }
            Require(await AtHeight(tallHeight) == "full" && UnexpectedBodyBreaks(edge.Window) == 0,
                $"Just above the measured cutoff ({edge.Window.ClientSize.Height:F1} DIP window) the original remains complete", checks);
            var body = CardButtons(edge.Window).Single().GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Classes.Contains("homework-paragraph"));
            Require(body.FontSize == 18, "The last complete layout uses the readable 18 DIP prototype floor", checks);
            await Snapshot(edge.Window, output, "cutoff-full.png");
            Require(await AtHeight(shortHeight) == "preview",
                $"Just below the measured cutoff ({edge.Window.ClientSize.Height:F1} DIP window) mode uses a marked preview", checks);
            await Snapshot(edge.Window, output, "cutoff-preview.png");
            await Invoke(ReaderFor(edge.Window, CardButtons(edge.Window).Single()));
            Require(Named<TextBlock>(edge.Window, "FullAssignmentBody").Text == fixedLines.Body,
                "The cutoff preserves the exact full text in its reader", checks);
        }
        finally { edge.Window.Close(); }

        var crowded = await Open(Path.Combine(profile, "heading-overflow"), 840, 600, BoardPresentation.Spread,
            trialCards: Enumerable.Range(0, 80).Select(i => new BoardCard($"item-{i}", $"科目 {i + 1}", "", "请核对作业。",
                "明早 08:00 前")).ToArray(), startReplay: true, layoutModes: true);
        try
        {
            var board = crowded.Window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            var replay = board.CaptureLayoutReplay();
            Require(replay.OnePageOutcome == "overflow-pages" && replay.Pages.Length > 1 &&
                    replay.Pages.SelectMany(p => p.Slots).Count() == 80 &&
                    HasPageCounter(crowded.Window, replay.Pages.Length),
                "When subject headings cannot fit, explicit overflow pages retain every subject", checks);
            await Snapshot(crowded.Window, output, "one-page-overflow.png");
        }
        finally { crowded.Window.Close(); }
    }

    private static async Task CheckPreviewTierPriority(string profile, string output, List<string> checks)
    {
        static string Lines(int count) => string.Join('\n', Enumerable.Range(1, count).Select(i => $"第 {i} 项。核对页码。"));

        BoardCard[] cards =
        [
            new("tier-language", "语文", "", Lines(7), ""),
            new("tier-math", "数学", "", Lines(7), ""),
            new("tier-english", "英语", "", "读完这段课文。", ""),
            new("tier-physics", "物理", "", Lines(30), "")
        ];
        var (window, _) = await Open(Path.Combine(profile, "preview-tier"), 840, 590, BoardPresentation.Spread,
            trialCards: cards, startReplay: true, layoutModes: true);
        try
        {
            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            var replay = board.CaptureLayoutReplay();
            Require(replay.Pages is [{ Slots: var slots }] &&
                    slots.Select(slot => slot.Subject).SequenceEqual(cards.Select(card => card.SubjectId)) &&
                    slots.Select(slot => slot.Preview).SequenceEqual(new[] { false, false, false, true }) &&
                    CoversCanvas(window) && UnexpectedBodyBreaks(window) == 0,
                "A compact preview keeps the other three assignments complete and in order on the narrow board", checks);
            var preview = CardButtons(window).Single(button => Equals(button.CommandParameter, cards[^1]));
            Require(HasReadingCue(preview),
                "The compact preview keeps a visible full-text action", checks);
            await Snapshot(window, output, "preview-tier-narrow.png");
            await Invoke(ReaderFor(window, preview));
            Require(Named<TextBlock>(window, "FullAssignmentBody").Text == cards[^1].Body,
                "The narrow preview opens its unchanged full assignment", checks);
        }
        finally { window.Close(); }
    }

    private static async Task CheckOnePageComposition(string profile, string output, List<string> checks)
    {
        BoardCard[] compact =
        [
            new("sparse-language", "语文", "", "熟读课文，圈出转折句。", "明早上课前"),
            new("sparse-science", "物理", "", "完成第 3 题，写清单位。", "周一上课前")
        ];
        const string paragraph = "先在课本上找出原文，再把原因写在记录本上。核对题号、计量单位和提交顺序，找出一处可以补充的证据。";
        var longCard = new BoardCard("expanded-middle", "英语", "", string.Join("\n\n", Enumerable.Repeat(paragraph, 3)),
            "明早上课前");
        BoardCard[] mixed =
        [
            compact[0], compact[1], longCard,
            new("sparse-math", "数学", "", "订正第 2 题。", ""),
            new("sparse-history", "历史", "", "抄写小结。", "")
        ];
        var failures = new List<string>();
        void Record(bool passed, string description)
        {
            if (passed) Require(true, description, checks);
            else failures.Add(description);
        }

        foreach (var (width, height) in new[] { (1280, 720), (840, 600) })
        {
            var fullCanvas = await Capture("composition-empty", width, height, []);
            foreach (int count in new[] { 1, 2 })
            {
                var shortWork = await Capture($"composition-short-{count}", width, height, compact[..count]);
                Record(shortWork.Canvas == fullCanvas.Canvas && shortWork.FillsCanvas &&
                        shortWork.Pages is [{ Slots: var slots }] && slots.Length == count && slots.All(s => !s.Preview) &&
                        shortWork.SmallestBody > 22 && shortWork.BodyFits,
                    $"{width} DIP with {count} short subjects uses larger full text on the unchanged canvas (observed {shortWork.SmallestBody:g} DIP)");
            }

            var dense = await Capture("composition-middle", width, height, mixed);
            var middleSlot = dense.Pages.SelectMany(page => page.Slots).Single(slot => slot.Subject == longCard.SubjectId);
            Record(dense.Canvas == fullCanvas.Canvas && dense.FillsCanvas && dense.BodyFits &&
                    dense.Pages is [{ Slots: var ordered }] && ordered.All(s => !s.Preview) &&
                    ordered.Select(slot => slot.Subject).SequenceEqual(mixed.Select(card => card.SubjectId)),
                $"{width} DIP keeps the long middle subject and its neighbors complete in reading order");
            if (width == 840)
                Record(middleSlot.Bounds.Width >= dense.Canvas.Width * .9,
                    $"840 DIP grants the third subject a wider row (observed {middleSlot.Bounds.Width:g} of {dense.Canvas.Width:g} DIP)");
        }

        var singleLong = await Capture("composition-long-single", 1280, 720,
            [longCard with { Body = string.Join("\n\n", Enumerable.Repeat(paragraph, 5)) }]);
        Record(singleLong.Pages is [{ Slots: [{ Preview: false }] }] && singleLong.FillsCanvas &&
                singleLong.BodyFits && singleLong.SmallestBody <= 22 && singleLong.WidestBody <= singleLong.Canvas.Width * .8,
            "Long single-subject text stays complete at a restrained size and reading width");

        if (failures.Count > 0)
            throw new InvalidOperationException("Composition regressions:\n" + string.Join("\n", failures));

        async Task<(Rect Canvas, bool FillsCanvas, ReplayPage[] Pages, bool BodyFits, double SmallestBody, double WidestBody)>
            Capture(string scenario, int width, int height, BoardCard[] cards)
        {
            string name = $"{scenario}-{width}";
            var (window, _) = await Open(Path.Combine(profile, name), width, height, BoardPresentation.Spread,
                trialCards: cards, startReplay: true, layoutModes: true);
            try
            {
                var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
                var buttons = CardButtons(window).ToArray();
                var paragraphs = buttons.SelectMany(VisibleText)
                    .Where(text => text.Classes.Contains("homework-paragraph")).ToArray();
                bool deadlinesFit = buttons.All(button => button.CommandParameter is BoardCard card &&
                    (!card.HasDeadline || IsCompleteText(VisibleText(button), card.BoardDeadline)));
                if (cards.Length > 0) await Snapshot(window, output, name + ".png");
                if (scenario == "composition-short-1" && width == 1280)
                {
                    var button = buttons.Single();
                    Record(paragraphs.Min(p => p.FontSize) >= 38 &&
                            button.Content is Control content && BoundsIn(content, button).Top / button.Bounds.Height is > .18 and < .42,
                        "A short single subject uses larger type and shares the free space above and below");
                    var deadline = button.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("board-deadline"));
                    Record(VisibleText(deadline).Any(t => t.Text == cards[0].BoardDeadline) &&
                            button.Content is StackPanel column && column.Bounds.Width is > 640 and <= 691 &&
                            deadline.TranslatePoint(default, column) is { } position &&
                            Math.Abs(position.X + deadline.Bounds.Width - column.Bounds.Width) <= 2,
                        "The single-subject deadline aligns to the bounded reading column");
                }
                var replay = board.CaptureLayoutReplay();
                var result = (CanvasBounds(window), CoversCanvas(window), replay.Pages,
                    deadlinesFit && UnexpectedBodyBreaks(window) == 0,
                    paragraphs.Select(text => text.FontSize).DefaultIfEmpty().Min(),
                    paragraphs.Select(text => text.Bounds.Width).DefaultIfEmpty().Max());
                if (scenario == "composition-middle" && width == 840)
                {
                    double before = board.Bounds.Width;
                    window.Width -= 1 / window.RenderScaling;
                    await WaitForLayout();
                    var after = board.CaptureLayoutReplay();
                    Record(board.Bounds.Width < before && after.Pages is [{ Slots: var slots }] &&
                            after.Pages[0].Template == replay.Pages[0].Template &&
                            slots.All(slot => !slot.Preview) &&
                            slots.Select(slot => slot.Subject).SequenceEqual(cards.Select(card => card.SubjectId)) &&
                            UnexpectedBodyBreaks(window) == 0,
                        "One physical pixel of resize keeps the wider middle row and every full subject in order");
                }
                return result;
            }
            finally { window.Close(); }
        }
    }
}
