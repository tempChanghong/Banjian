namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private string? _onePageOutcome;
    private static readonly Density[] OnePageDensities =
    [
        new(22, 19, 8, 7, 12), new(22, 10, 5, 3, 12),
        new(20, 12, 6, 4, 12), new(20, 9, 4, 3, 12),
        new(18, 9, 6, 3, 12), new(18, 8, 4, 2, 12)
    ];

    private Layout? FindOnePage(IReadOnlyList<BoardCard> cards, double width, double height, double reserve)
    {
        // A readable subject heading needs at least 18 DIP, even before its margin or deadline.
        if (height < 64 || width < 120 || cards.Count > 3 * Math.Floor(height / 18)) return null;
        int longest = LongestIndex(cards);
        var templates = LeafTemplates.Get(cards.Count, width, longest).ToArray();
        var densities = _model!.BoardDistanceActive
            ? LeafDistance.Select(d => d with { MetadataFloor = 12 }).ToArray() : OnePageDensities;
        bool canMeasureReference = cards.Count == 6 && cards.All(c => c.Body.Length <= 4096) && width >= 940;

        foreach (var density in densities)
        {
            // Preserve the approved six-subject composition if the complete content fits.
            if (canMeasureReference && Place(cards, density, [], width, height - reserve, referenceOnly: true) is { } reference)
            {
                _onePageOutcome = "full";
                return reference with { Cards = reference.Cards.Select(slot => slot.Bounds.Bottom >= height - reserve - .01
                    ? slot with { Bounds = new(slot.Bounds.X, slot.Bounds.Y, slot.Bounds.Width, slot.Bounds.Height + reserve) }
                    : slot).ToArray() };
            }
            foreach (var template in templates)
            {
                var full = TryOnePageRows(cards, template, density, width, height, reserve, OnePageDetail.Full, 810);
                full ??= TryOnePageRows(cards, template, density, width, height, reserve, OnePageDetail.Full, double.PositiveInfinity);
                if (full is not null)
                {
                    _onePageOutcome = "full";
                    return full.Value.Layout;
                }
            }
        }

        foreach (var detail in new[] { OnePageDetail.TwoLinePreview, OnePageDetail.OneLinePreview, OnePageDetail.SubjectAndDeadline })
        {
            (Layout Layout, int Cut)? best = null;
            foreach (var density in densities)
            {
                foreach (var template in templates)
                {
                    var option = TryOnePageRows(cards, template, density, width, height, reserve, detail, double.PositiveInfinity);
                    if (option is not null && (best is null || option.Value.Cut < best.Value.Cut))
                        best = option;
                }
            }
            if (best is not null)
            {
                _onePageOutcome = detail == OnePageDetail.SubjectAndDeadline ? "overview" : "preview";
                return best.Value.Layout;
            }
        }
        return null;
    }

    private (Layout Layout, int Cut)? TryOnePageRows(IReadOnlyList<BoardCard> cards, LeafTemplate template,
        Density density, double width, double height, double reserve, OnePageDetail detail, double readingWidth)
    {
        var fullRows = new List<Measured?[]>();
        var shorterRows = new List<Measured[]>();
        var limits = new List<OnePageMeasure[]>();
        int previewLines = (int)detail;
        int offset = 0;
        foreach (int columns in template.RowSizes)
        {
            double slotWidth = Math.Floor(width / columns);
            var row = cards.Skip(offset).Take(columns).ToArray();
            bool rail = cards.Count == 1 && cards[0].IsFeatured && width >= 690;
            double maxWidth = columns == 1 ? readingWidth : double.PositiveInfinity;
            var complete = row.Select(c => MeasureCompleteSlot(c, density, slotWidth, rail, maxWidth, height - reserve)).ToArray();
            if (detail == OnePageDetail.Full && complete.Any(c => !c.HasValue)) return null;
            var shorter = detail == OnePageDetail.Full ? [] : row.Select(c =>
                MeasureCard(c, density, true, slotWidth, rail, maxWidth, previewLines)).ToArray();
            var measure = complete.Select((c, i) => new OnePageMeasure(c?.Height ?? double.PositiveInfinity,
                shorter.Length > 0 ? shorter[i].Height : double.PositiveInfinity)).ToArray();
            fullRows.Add(complete);
            shorterRows.Add(shorter);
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
        int cutCount = useShorter.Count(cut => cut);
        if (cutCount == 0) return (layout, 0);

        // Fill the space already granted to a preview. Other subjects and dividers stay in place.
        return (layout with { Cards = layout.Cards.Select((slot, i) =>
        {
            if (!useShorter[i]) return slot;
            bool rail = cards.Count == 1 && cards[0].IsFeatured && width >= 690;
            for (int lines = 3; lines > previewLines; lines--)
            {
                var longer = MeasureCard(cards[i], density, true, Math.Floor(slot.Bounds.Width), rail, readingWidth, lines);
                if (longer.Height <= slot.Bounds.Height - reserve) return slot with { Button = longer.Button };
            }
            return slot;
        }).ToArray() }, cutCount);
    }

    private Measured? MeasureCompleteSlot(BoardCard card, Density density, double width, bool rail,
        double readingWidth, double availableHeight)
    {
        if (card.Body.Length > 4096)
        {
            // An already overflowing measured prefix can rule out an enormous entry.
            // Leave two lines of slack because the final line can reflow when the suffix is added.
            string prefix = FirstTextElements(card.Body, 4096);
            if (prefix.Length < card.Body.Length &&
                MeasureCard(card with { Body = prefix }, density, false, width, rail, readingWidth).Height >
                    availableHeight + 2 * Math.Ceiling(density.Body * 1.42))
                return null;
        }
        var complete = MeasureCard(card, density, false, width, rail, readingWidth);
        return complete.Height <= availableHeight ? complete : null;
    }

    private enum OnePageDetail { Full = -1, SubjectAndDeadline = 0, OneLinePreview = 1, TwoLinePreview = 2 }
}
