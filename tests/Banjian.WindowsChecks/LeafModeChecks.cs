using Avalonia.Controls;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static async Task CheckOnePageBoundary(string profile, string output, List<string> checks)
    {
        OnePageMeasure[][] measured = [[new(65, 20), new(62, 21)], [new(55, 15)]];
        Require(OnePagePacking.Choose(measured, 85) is [false, false, true] &&
                OnePagePacking.Choose(measured, 34) is null,
            "Packing reduces the fewest subjects and rejects a physically impossible height", checks);

        var (window, model) = await Open(Path.Combine(profile, "mode-switch"), 1280, 720, BoardPresentation.Spread,
            trialCards: LayoutSamples().Single(s => s.Name == "multi-long-readable").Cards,
            startReplay: true, layoutModes: true);
        try
        {
            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            var one = board.CaptureLayoutReplay();
            Require(one.OnePageOutcome == "preview" && one.Pages is [{ Slots.Length: 6 }] &&
                    one.Pages[0].Slots.Count(s => s.Preview) is > 0 and < 6,
                "One-page mode keeps all subject headings and shortens only the subjects needed to fit", checks);
            Require(CardButtons(window).All(button => button.CommandParameter is BoardCard card &&
                    (!card.HasDeadline || button.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.Text == card.Deadline && text.FontSize >= 12 && IsCompleteText([text], card.Deadline)))),
                "One-page previews retain the fully visible deadline at its type floor", checks);
            await Snapshot(window, output, "same-board-one-page.png");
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
            await Invoke(CardButtons(edge.Window).Single());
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
                    crowded.Window.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                        t.IsEffectivelyVisible && (t.Text ?? "").StartsWith("一页放不下", StringComparison.Ordinal)),
                "When subject headings cannot fit, explicit overflow pages retain every subject", checks);
            await Snapshot(crowded.Window, output, "one-page-overflow.png");
        }
        finally { crowded.Window.Close(); }
    }
}
