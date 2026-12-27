using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private string? _onePageOutcome;
    private static readonly LeafTemplate CompactSixTemplate = new("compact-3c", [3, 3]);
    private static readonly int[] CompactSixColumnShares = [50, 60, 40];
    private static readonly Density[] OnePageDensities =
    [
        new(22, 19, 8, 7, 12), new(22, 10, 5, 3, 12),
        new(20, 12, 6, 4, 12), new(20, 9, 4, 3, 12),
        new(18, 9, 6, 3, 12), new(18, 8, 4, 2, 12)
    ];

    private Layout? FindOnePage(IReadOnlyList<BoardCard> cards, double width, double height, double reserve, bool sharesWithNotice = false, bool preserveOrder = false)
    {
        // A readable subject heading needs at least 18 DIP, even before its margin or deadline.
        if (height < 64 || width < 120 || cards.Count > 3 * Math.Floor(height / 18)) return null;
        bool distance = _model!.BoardDistanceActive;
        if (!preserveOrder && ComposeSubjects(cards, width, height, reserve, distance) is { } composed)
        {
            _onePageOutcome = composed.Cards.Any(IsShortened) ? "preview" : "full";
            return composed;
        }
        int longest = LongestIndex(cards);
        string? previous = _lastReplayKey is { OnePage: true } key && key.Distance == distance &&
            _lastReplayPages is { Count: 1 } previousPages ? previousPages[0].Template : null;
        var grids = LeafTemplates.Get(cards.Count, width, longest).ToArray();
        var templates = grids.Concat(LeafTemplates.Get(cards.Count, width + 2 * reserve, longest).Where(t => t.Id == previous))
            .DistinctBy(t => t.Id)
            .OrderBy(t => t.Id != previous)
            .ToArray();
        var densities = distance
            ? LeafDistance.Select(d => d with { MetadataFloor = 12 }).ToArray() : OnePageDensities;
        bool canMeasureReference = cards.Count == 6 && width >= 940 && cards.Any(c => c.IsFeatured) &&
            cards.All(c => c.Body.Length <= 4096);

        if (!distance && FitSparseBoard(cards, templates[0], width, height, reserve, sharesWithNotice) is { } sparseBoard)
        {
            _onePageOutcome = "full";
            return sparseBoard;
        }

        var widerRow = PickWiderRow(cards, templates.Max(t => t.RowSizes.Max()), width, densities[0]);
        bool fillBoard = !sharesWithNotice && !preserveOrder && !cards.Any(IsOverMeasureBudget);
        var fullSizes = GrowType(densities, width, height, cards.Count, fillBoard);
        bool schoolSpread = !distance && !preserveOrder && _model.ShowSchoolNoticeBoard &&
            cards.Count is >= 3 and <= 6 && !canMeasureReference && width >= 1000 && height >= 400;
        // Try intermediate sizes before falling back to the general-purpose densities.
        if (schoolSpread && !fillBoard)
        {
            int high = Math.Min(36, 2 * (int)Math.Floor(Math.Min(width / 40, height / 16) / 2));
            var extra = Enumerable.Range(0, Math.Max(0, (high - (int)fullSizes.First().Body) / 2))
                .Select(i => new Density(high - 2 * i, 19, 13, 10, 14));
            fullSizes = extra.Concat(fullSizes);
        }
        bool leadColumn = schoolSpread && cards.Count is 4 or 5 && longest == 0 &&
            !cards.Any(IsOverMeasureBudget) &&
            FindSingleOutlier(cards, Math.Floor(width / 2), densities[0]) is not null;
        // Do not multiply the search for each notice size or each emergency overflow prefix.
        var adaptive = sharesWithNotice || preserveOrder ? null : ColumnPlan.Create(cards, grids[0]);
        var span = adaptive is null ? null : PlanSpan(cards, width, height);
        if (!distance && adaptive is not null && width >= 1000 && height >= 400)
        {
            // Give the whole board the same breathing room before using dense presets.
            Density[] comfortable = [new(22, 14, 8, 7, 12), new(20, 14, 8, 7, 12), new(18, 14, 8, 7, 12)];
            if (span is not null) comfortable = [new(23, 14, 8, 7, 12), .. comfortable];
            fullSizes = fullSizes.Concat(comfortable).OrderByDescending(d => d.Body).ThenByDescending(d => d.Inset);
        }
        var candidates = fullSizes.Distinct().ToArray();
        if (SearchFullSizes(candidates, densities[0].Body, FitComplete) is { } completePage)
        {
            _onePageOutcome = "full";
            return completePage;
        }

        Layout? FitComplete(Density density, bool lastAtSize)
        {
            if (leadColumn && TryLeadColumn(cards, density, width, height, reserve) is { } split)
                return split;
            // Preserve the approved six-subject composition if the complete content fits.
            if (canMeasureReference && Place(cards, density, [], width, height - reserve, referenceOnly: true) is { } reference)
            {
                return reference with { Cards = reference.Cards.Select(slot => slot.Bounds.Bottom >= height - reserve - .01
                    ? slot with { Bounds = new(slot.Bounds.X, slot.Bounds.Y, slot.Bounds.Width, slot.Bounds.Height + reserve) }
                    : slot).ToArray() };
            }
            OnePageCandidate? full = null;
            foreach (var template in templates)
            {
                double column = schoolSpread && template.Id == "lead-full" ? Math.Max(810, width * .78) : 810;
                full = TryOnePageRows(cards, template, density, width, height, reserve, OnePageDetail.Full, column);
                if (full is null && width > column && template.RowSizes.Contains(1))
                    full = TryOnePageRows(cards, template, density, width, height, reserve, OnePageDetail.Full, double.PositiveInfinity);
                if (full is not null) break;
            }
            if (widerRow is not null)
            {
                var wider = TryOnePageRows(cards, widerRow, density, width, height, reserve, OnePageDetail.Full, 810);
                if (wider is null && full is null && !distance && density == densities[^1])
                {
                    // Let a slim margin recover a complete page before falling back to previews.
                    var compact = density with { Vertical = Math.Max(2, density.Vertical - 2) };
                    wider = TryOnePageRows(cards, widerRow, compact, width, height, reserve, OnePageDetail.Full, 810);
                }
                if (wider is not null && (full is null || PreferWiderRow(full.Layout, wider.Layout, previous)))
                    full = wider;
            }
            if (full is not null) return full.Layout;
            if (span is not null && (density.Inset == 14 || lastAtSize && density.Body > 23) &&
                FitSpan(cards, span, density, width, height, reserve) is { } across)
                return across;
            return adaptive is not null && (lastAtSize || density.Inset == 14)
                ? FitColumns(cards, adaptive, density, width, height, reserve) : null;
        }

        bool compactSix = !distance && cards.Count == 6 && width is >= 750 and < 940;
        if (compactSix && !cards.Any(IsOverMeasureBudget))
        {
            foreach (var density in densities)
            {
                var full = TryOnePageRows(cards, CompactSixTemplate, density, width, height, reserve, OnePageDetail.Full, 810);
                if (full is null || !KeepsSixSubjectMetadata(full.Layout)) continue;
                _onePageOutcome = "full";
                return full.Layout;
            }
            foreach (int leftPercent in CompactSixColumnShares)
            {
                var full = TryOnePageColumns(cards, densities[^1], width, height, reserve, OnePageDetail.Full, leftPercent);
                if (full is null || !KeepsSixSubjectMetadata(full.Layout)) continue;
                _onePageOutcome = "full";
                return full.Layout;
            }
        }
        LeafTemplate[] previewTemplates = compactSix ? [..templates, CompactSixTemplate] : templates;

        OnePageCandidate? best = null;
        Layout? bestPrepared = null;
        OnePageDetail bestDetail = default;
        foreach (var detail in new[] { OnePageDetail.TwoLinePreview, OnePageDetail.OneLinePreview, OnePageDetail.SubjectAndDeadline })
        {
            foreach (var density in densities)
            {
                var options = previewTemplates.Select(template => (Candidate:
                    TryOnePageRows(cards, template, density, width, height, reserve, detail, double.PositiveInfinity),
                    Compact: template == CompactSixTemplate));
                if (compactSix && density == densities[^1])
                    options = options.Concat(CompactSixColumnShares.Select(leftPercent => (Candidate:
                        TryOnePageColumns(cards, density, width, height, reserve, detail, leftPercent), Compact: true)));
                foreach (var (option, compact) in options)
                {
                    // Keep the richer preview and the earlier density/template when the full-text count ties.
                    if (option is null || best is not null && option.Cut >= best.Cut) continue;
                    // Keep readable excerpts when a title-only layout would shorten most of the board.
                    if (detail == OnePageDetail.SubjectAndDeadline && best is not null &&
                        bestDetail != detail && option.Cut > cards.Count / 2) continue;
                    var prepared = compact ? FillOnePagePreviews(cards, option, reserve) : null;
                    if (prepared is not null && !KeepsSixSubjectMetadata(prepared)) continue;
                    best = option;
                    bestPrepared = prepared;
                    bestDetail = detail;
                    // The complete-page search already failed. A single shortened card is optimal.
                    if (option.Cut <= 1) return ShowPreviews(option, detail, prepared);
                }
            }
        }
        return best is null ? null : ShowPreviews(best, bestDetail, bestPrepared);

        Layout ShowPreviews(OnePageCandidate candidate, OnePageDetail detail, Layout? prepared)
        {
            _onePageOutcome = candidate.Cut == 0 ? "full" :
                detail == OnePageDetail.SubjectAndDeadline ? "overview" : "preview";
            return prepared ?? FillOnePagePreviews(cards, candidate, reserve);
        }
    }

    // Keep the original reading order. Only give the first assignment a full column
    // if it really needs the height and every other assignment fits at this same size.
    private Layout? TryLeadColumn(IReadOnlyList<BoardCard> cards, Density density, double width, double height, double reserve)
    {
        var rest = cards.Skip(1).ToArray();
        var template = new LeafTemplate("lead-column", cards.Count == 4 ? [1, 1, 1] : [2, 2]);
        // If either side overflows at the familiar split, give that side one more
        // chance before reducing the type across all four or five subjects.
        double share = .55;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            double left = Math.Floor(width * share);
            var lead = MeasureCompleteSlot(cards[0], density, left, double.PositiveInfinity, height - reserve);
            if (lead is null) { share = .60; continue; }
            if (lead.Value.Height < height * .4) return null;
            var right = TryOnePageRows(rest, template, density, width - left, height, reserve, OnePageDetail.Full, double.PositiveInfinity);
            if (right is null) { share = .50; continue; }
            var slots = new List<Placement> { Put(lead.Value, 0, 0, left, height) };
            slots.AddRange(right.Layout.Cards.Select(s => s with { Bounds = s.Bounds.Translate(new Avalonia.Vector(left, 0)) }));
            return new(slots, template.Id);
        }
        return null;
    }

    private Layout? FitSparseBoard(IReadOnlyList<BoardCard> cards, LeafTemplate template, double width, double height,
        double reserve, bool sharesWithNotice, double minimum = 0)
    {
        if (cards.Count > 2 || width < 680 || cards.Any(IsOverMeasureBudget)) return null;
        bool single = cards.Count == 1;
        var regular = single ? new Density(28, 26, 14, 8, 14, FillReadingColumn: true) : new Density(25, 22, 12, 7, 13);
        double textHeight = sharesWithNotice ? double.PositiveInfinity :
            minimum > 0 ? height * .70 : Math.Min(height * .52, single ? 230 : 210);
        double large = Math.Min(single ? 58 : 48, 2 * Math.Floor(Math.Min(width / (single ? 29 : 35), height / 10) / 2));
        var sizes = GrowType([regular], width, height, cards.Count);
        if (large > regular.Body)
            sizes = sizes.Prepend(regular with { Body = large, Gap = Math.Ceiling(large * .32) });
        if (minimum > 0)
        {
            double target = Math.Max(DistanceDensities[0].Body, large + (_model!.BoardDistanceLargeActive ? 6 : 3));
            sizes = sizes.Prepend(regular with { Body = target, Gap = Math.Ceiling(target * .32) });
        }
        foreach (var size in sizes)
        {
            if (size.Body < minimum) break;
            var sparse = TryOnePageRows(cards, template, size, width, height, reserve, OnePageDetail.Full, 690, textHeight);
            if (sparse is null) continue;
            // Move the writing and its actions together, keeping the full cell as a reading target.
            double free = sparse.Layout.Cards.Min(slot => slot.Bounds.Height - reserve -
                Math.Ceiling(((Control)slot.Button.Content!).DesiredSize.Height + 2 * size.Vertical + 4));
            double top = Math.Floor(Math.Max(0, free) / 3);
            return sparse.Layout with { Cards = sparse.Layout.Cards.Select(s => s with { TopInset = top }).ToArray() };
        }
        return null;
    }

    private static bool KeepsSixSubjectMetadata(Layout layout) => layout.Cards.All(slot =>
    {
        var card = (BoardCard)slot.Button.CommandParameter!;
        var labels = HomeworkLabels(slot.Button).Where(label => !label.IsBody && label.Complete)
            .Select(label => label.Text).ToHashSet(StringComparer.Ordinal);
        return (string.IsNullOrWhiteSpace(card.Group) || labels.Contains(card.Group)) &&
            (!card.HasDeadline || labels.Contains(card.BoardDeadline)) &&
            (string.IsNullOrWhiteSpace(card.Bring) || labels.Contains(card.BoardBring));
    });

    private OnePageCandidate? TryOnePageColumns(IReadOnlyList<BoardCard> cards, Density density,
        double width, double height, double reserve, OnePageDetail detail, int leftPercent)
    {
        double leftWidth = Math.Floor(width * leftPercent / 100);
        double[] widths = [leftWidth, width - leftWidth];
        double available = height - reserve;
        var full = cards.Select((card, i) => MeasureCompleteSlot(card, density, widths[i % 2],
            double.PositiveInfinity, available)).ToArray();
        var previews = detail == OnePageDetail.Full ? [] : cards.Select((card, i) =>
            MeasureCard(card, density, true, widths[i % 2], previewLines: (int)detail)).ToArray();
        var chosen = new Measured[cards.Count];
        var tops = new double[cards.Count];
        int bestMask = -1;
        int bestCut = cards.Count + 1;
        double bestHeight = double.PositiveInfinity;
        int combinations = detail == OnePageDetail.Full ? 1 : 1 << cards.Count;
        for (int mask = 0; mask < combinations; mask++)
        {
            int cut = BitOperations.PopCount((uint)mask);
            if (cut > bestCut || !MeasurePositions(mask, out double used) || used > available ||
                cut == bestCut && used >= bestHeight) continue;
            bestMask = mask;
            bestCut = cut;
            bestHeight = used;
        }
        if (bestMask < 0) return null;
        MeasurePositions(bestMask, out _);

        // Allocate spare height to the rows while keeping each column joined from top to bottom.
        double extraPerRow = Math.Floor((height - bestHeight) / 3);
        for (int i = 2; i < tops.Length; i++) tops[i] += i / 2 * extraPerRow;
        var slots = new Placement[cards.Count];
        var shortened = new bool[cards.Count];
        for (int i = 0; i < slots.Length; i++)
        {
            int column = i % 2;
            double bottom = i + 2 < tops.Length ? tops[i + 2] : height;
            slots[i] = Put(chosen[i], column * leftWidth, tops[i], widths[column], bottom - tops[i]);
            shortened[i] = (bestMask & (1 << i)) != 0;
        }
        return new(new(slots, $"split-columns-{leftPercent}"), density, shortened, bestCut);

        bool MeasurePositions(int mask, out double used)
        {
            used = 0;
            for (int i = 0; i < cards.Count; i++)
            {
                var item = (mask & (1 << i)) != 0 ? previews[i] : full[i];
                if (item is not { } measured) return false;
                chosen[i] = measured;
                // Stay below the previous card in this column and preserve top-to-bottom reading order.
                if (i >= 2)
                    tops[i] = Math.Max(tops[i - 2] + chosen[i - 2].Height, tops[i - 1] + (i % 2 == 0 ? 1 : 0));
                used = Math.Max(used, tops[i] + measured.Height);
            }
            return true;
        }
    }

    private LeafTemplate? PickWiderRow(IReadOnlyList<BoardCard> cards, int columns, double width, Density density)
    {
        if (cards.Count is < 4 or > 8 || columns < 2 ||
            FindSingleOutlier(cards, Math.Floor(width / columns), density) is not { } longest ||
            IsOverMeasureBudget(longest)) return null;

        for (int i = 1; i < cards.Count - 1; i++)
            if (ReferenceEquals(cards[i], longest)) return LeafTemplates.WidenMiddleRow(cards.Count, columns, i);
        return null;
    }

    private static bool PreferWiderRow(Layout standard, Layout wider, string? previous)
    {
        int standardTails = CountShortSoftWraps(standard);
        int widerTails = CountShortSoftWraps(wider);
        if (previous == wider.Template) return widerTails <= standardTails + 1;
        return widerTails + (previous == standard.Template ? 1 : 0) < standardTails;
    }

    private static int CountShortSoftWraps(Layout layout)
    {
        int count = 0;
        foreach (var slot in layout.Cards)
        {
            if (slot.Button.Content is not StackPanel content) continue;
            foreach (var paragraph in content.Children.OfType<TextBlock>())
            {
                if (!paragraph.Classes.Contains("homework-paragraph") || paragraph.Text is not { } text ||
                    paragraph.TextLayout.TextLines is not [.., var before, var last]) continue;
                int start = last.FirstTextSourceIndex;
                if (start > 0 && start < text.Length && text[start - 1] is not ('\n' or '\r') &&
                    last.Width < Math.Min(paragraph.FontSize * 3, before.Width / 4))
                    count++;
            }
        }
        return count;
    }

    private OnePageCandidate? TryOnePageRows(IReadOnlyList<BoardCard> cards, LeafTemplate template,
        Density density, double width, double height, double reserve, OnePageDetail detail, double readingWidth,
        double maximumCardHeight = double.PositiveInfinity)
    {
        // Reject impossible stacks before creating controls. Every non-empty assignment needs
        // a heading and at least one line of body or a reading link, even in the smallest preview.
        double remaining = height - reserve;
        if (template.RowSizes.Length > 1 && cards.All(c => !c.NoHomework &&
            !string.IsNullOrWhiteSpace(c.Subject) && !string.IsNullOrWhiteSpace(c.Body)))
        {
            // Round down for fractional scaling. This applies only to standard, ungrouped rows.
            double heading = Math.Floor(density.Body * 1.04 * 1.34);
            double line = detail == OnePageDetail.SubjectAndDeadline ? 18 : Math.Floor(density.Body * 1.25);
            double minimum = heading + density.Gap + line + density.Vertical * 2 + 4;
            if (detail != OnePageDetail.SubjectAndDeadline && cards.All(c => !string.IsNullOrWhiteSpace(c.Title)))
                minimum += Math.Floor((density.Body - 2) * 1.34) + density.Gap;
            if (template.RowSizes.Length * minimum > remaining) return null;
        }
        var fullRows = new List<Measured?[]>();
        var shorterRows = new List<Measured[]>();
        var limits = new List<OnePageMeasure[]>();
        int previewLines = (int)detail;
        int offset = 0;
        foreach (int columns in template.RowSizes)
        {
            double slotWidth = Math.Floor(width / columns);
            double SlotWidth(int index) => index == columns - 1 ? width - index * slotWidth : slotWidth;
            var row = cards.Skip(offset).Take(columns).ToArray();
            double maxWidth = columns == 1 && width > readingWidth ? readingWidth : double.PositiveInfinity;
            var complete = new Measured?[columns];
            for (int i = 0; i < columns; i++)
            {
                complete[i] = MeasureCompleteSlot(row[i], density, SlotWidth(i), maxWidth,
                    Math.Min(detail == OnePageDetail.Full ? remaining : height - reserve, maximumCardHeight));
                if (detail == OnePageDetail.Full && complete[i] is null) return null;
            }
            var shorter = detail == OnePageDetail.Full ? [] : row.Select((c, i) =>
                MeasureCard(c, density, true, SlotWidth(i), maxWidth, previewLines)).ToArray();
            var measure = complete.Select((c, i) => new OnePageMeasure(c?.Height ?? double.PositiveInfinity,
                shorter.Length > 0 ? shorter[i].Height : double.PositiveInfinity)).ToArray();
            fullRows.Add(complete);
            shorterRows.Add(shorter);
            remaining -= measure.Max(item => Math.Min(item.Full, item.Preview));
            if (remaining < 0) return null;
            limits.Add(measure);
            offset += columns;
        }

        bool[]? useShorter = OnePagePacking.Choose(limits, height - reserve);
        if (useShorter is null) return null;
        offset = 0;
        var chosen = new List<(Measured[] Items, double Minimum)>();
        for (int r = 0; r < fullRows.Count; r++)
        {
            var row = fullRows[r].Select((c, i) => useShorter[offset + i] ? shorterRows[r][i] : c!.Value).ToArray();
            chosen.Add((row, row.Max(c => c.Height)));
            offset += row.Length;
        }
        var layout = ArrangeLeafRows(chosen, template, cards.Count, width, height, reserve);
        if (layout is null) return null;
        return new(layout, density, useShorter, useShorter.Count(cut => cut));
    }

    private Layout FillOnePagePreviews(IReadOnlyList<BoardCard> cards, OnePageCandidate selected, double reserve) =>
        selected.Layout with { Cards = selected.Layout.Cards.Select((slot, i) =>
        {
            if (!selected.Shortened[i]) return slot;
            return FitPreviewInSlot(cards[i], selected.Density, slot, reserve);
        }).ToArray() };

    private Placement FitPreviewInSlot(BoardCard card, Density density, Placement slot, double reserve)
    {
        double width = Math.Floor(slot.Bounds.Width);
        double height = slot.Bounds.Height - reserve;
        if (MeasureCompleteSlot(card, density, width, double.PositiveInfinity, height) is { } complete)
            return slot with { Button = complete.Button };

        // On shallow tiles spend surplus padding on the excerpt before reducing type.
        if (height < density.Body * (string.IsNullOrWhiteSpace(card.Title) ? 4 : 5))
            density = density with { Vertical = 2, Gap = 2 };
        else if (height < density.Body * 8)
            density = density with { Inset = Math.Min(10, density.Inset), Vertical = Math.Min(5, density.Vertical),
                Gap = Math.Min(3, density.Gap) };
        var copy = new FittedPreview("", false, string.IsNullOrWhiteSpace(card.Bring) ? PreviewCarry.None : PreviewCarry.Items);
        Measured Measure(FittedPreview preview) => MeasureCard(card, density, true, width, fittedPreview: preview);
        Measured minimum = Measure(copy);
        if (minimum.Height > height && copy.Carry == PreviewCarry.Items)
        {
            copy = copy with { Carry = PreviewCarry.InReader };
            minimum = Measure(copy);
        }
        if (minimum.Height > height) return slot;

        if (!string.IsNullOrWhiteSpace(card.Title))
        {
            var withTitle = copy with { ShowTitle = true };
            var measured = Measure(withTitle);
            if (measured.Height <= height)
            {
                copy = withTitle;
                minimum = measured;
            }
        }

        double bodySize = density.Body;
        double lineHeight = Math.Ceiling(bodySize * 1.34);
        bool disclose = HiddenFieldsLink(card, copy) is null;
        double bodyHeight = disclose
            ? height - Measure(copy with { Body = "…" }).Height + lineHeight
            : height - minimum.Height - density.Gap;
        if (bodyHeight < lineHeight || string.IsNullOrWhiteSpace(card.Body))
            return slot with { Button = minimum.Button };

        // Spend the assigned height once, after the choice of template and density is final.
        double bodyWidth = Math.Max(20, width - density.Inset * 2 - 4 - (disclose ? DisclosureWidth : 0));
        string source = FirstTextElements(card.Body, 4096);
        var ends = MeasurePreviewLineEnds(source, bodySize, bodyWidth, bodyHeight, density.Gap);

        if (ends.Count == 0) return slot with { Button = minimum.Button };
        int[] elements = StringInfo.ParseCombiningCharacters(source);
        // Reserve space for the omission mark without throwing away a whole line.
        foreach (int end in ends.TakeLast(2).Reverse())
        {
            int cutoff = end == source.Length ? end : PreferSentenceEnding(source, end);
            int index = Array.BinarySearch(elements, cutoff);
            if (index < 0) index = cutoff == source.Length ? elements.Length : ~index - 1;
            for (int attempt = 0; attempt < 3 && index > 0; attempt++, index--)
            {
                cutoff = index == elements.Length ? source.Length : elements[index];
                string excerpt = source[..cutoff].TrimEnd();
                if (excerpt.Length == 0) break;
                if ((cutoff < source.Length || source != card.Body) && !excerpt.EndsWith('…')) excerpt += "…";
                var fitted = Measure(copy with { Body = excerpt });
                if (fitted.Height <= height) return slot with { Button = fitted.Button };
            }
        }
        return slot with { Button = minimum.Button };
    }

    private static List<int> MeasurePreviewLineEnds(string source, double size, double width, double budget, double gap)
    {
        var ends = new List<int>();
        for (int start = 0; start < source.Length && budget > 0;)
        {
            int boundary = source.IndexOf("\n\n", start, StringComparison.Ordinal);
            int end = boundary < 0 ? source.Length : boundary;
            var paragraph = Label(source[start..end], size, Ink, FontWeight.Normal);
            paragraph.Measure(new Size(width, double.PositiveInfinity));
            foreach (var line in paragraph.TextLayout.TextLines)
            {
                budget -= line.Height;
                if (budget < -.01 || line.HasOverflowed) return ends;
                int lineEnd = Math.Min(end, start + line.FirstTextSourceIndex + line.Length - line.NewLineLength);
                if (lineEnd > start) ends.Add(lineEnd);
            }
            if (boundary < 0) break;
            start = boundary + 2;
            budget -= gap;
        }
        return ends;
    }

    private static int PreferSentenceEnding(string text, int end)
    {
        for (int i = end - 1; i >= Math.Max(0, end - 80); i--)
        {
            char current = text[i];
            if (current is '。' or '！' or '？' or '\n' ||
                ((current is '.' or ';' or '!' or '?') &&
                 (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1]) || ClosesSentence(text[i + 1]))))
            {
                int boundary = i + 1;
                while (boundary < end && ClosesSentence(text[boundary]))
                    boundary++;
                return boundary;
            }
        }
        return end;

        static bool ClosesSentence(char value) => value is '”' or '’' or '」' or '』' or '）' or '】' or '"' or ')';
    }

    private Measured? MeasureCompleteSlot(BoardCard card, Density density, double width,
        double readingWidth, double availableHeight)
    {
        if (card.Body.Length > 4096)
        {
            // An already overflowing measured prefix can rule out an enormous entry.
            // Leave two lines of slack because the final line can reflow when the suffix is added.
            // Measurements are keyed by card identity. Reuse one prefix per original for this plan.
            _measurementPrefixes ??= new(ReferenceEqualityComparer.Instance);
            if (!_measurementPrefixes.TryGetValue(card, out var prefix))
                _measurementPrefixes[card] = prefix = card with { Body = FirstTextElements(card.Body, 4096) };
            if (prefix.Body.Length < card.Body.Length &&
                MeasureCard(prefix, density, false, width, readingWidth).Height >
                    availableHeight + 2 * Math.Ceiling(density.Body * 1.42))
                return null;
        }
        var complete = MeasureCard(card, density, false, width, readingWidth);
        return complete.Height <= availableHeight ? complete : null;
    }

    private enum OnePageDetail { Full = -1, SubjectAndDeadline = 0, OneLinePreview = 1, TwoLinePreview = 2 }
    private enum PreviewCarry { None, Items, InReader }
    private sealed record FittedPreview(string Body, bool ShowTitle, PreviewCarry Carry);
    private sealed record OnePageCandidate(Layout Layout, Density Density, bool[] Shortened, int Cut);
}
