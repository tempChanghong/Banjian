namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    // Length only nominates widths. The actual controls decide whether the board fits,
    // including forced line breaks, stacked deadlines and room for the editing actions.
    private sealed record ColumnPlan(int[] RowSizes, double[][] Shared, double[][] Individual)
    {
        public static ColumnPlan? Create(IReadOnlyList<BoardCard> cards, LeafTemplate grid)
        {
            if (cards.Count is < 2 or > MaximumPagedCards || grid.RowSizes.Any(n => n < 2) ||
                cards.Any(IsOverMeasureBudget)) return null;

            var demand = cards.Select(c => (double)Math.Max(1, c.Body.Length + c.Title.Length +
                c.Correction.Length + c.Optional.Length + c.Submission.Length + c.Bring.Length)).ToArray();
            var rows = new double[grid.RowSizes.Length][];
            int offset = 0;
            for (int r = 0; r < rows.Length; r++)
            {
                int count = grid.RowSizes[r];
                rows[r] = demand[offset..(offset + count)];
                offset += count;
            }
            if (rows.All(row => row.Max() < 1.25 * row.Min())) return null;

            // Only pool rows with the same number of cells. Soften the influence of
            // a single long entry on the shared dividers before trying independent rows.
            var shared = rows.GroupBy(row => row.Length).ToDictionary(group => group.Key, group =>
                Enumerable.Range(0, group.Key).Select(i => Math.Pow(group.Sum(row => row[i]), 2d / 3)).ToArray());
            return new(grid.RowSizes, rows.Select(row => shared[row.Length]).ToArray(), rows);
        }

        // Pin short entries to a readable minimum and split the remainder proportionally.
        public static double[] Allocate(double[] weights, double width, double minimum, bool wide)
        {
            double fraction = weights.Length == 3 ? (wide ? .18 : .23) : (wide ? .28 : .36);
            double floor = Math.Max(minimum, Math.Floor(width * fraction));
            double remaining = width;
            double total = weights.Sum();
            var widths = new double[weights.Length];
            foreach (int i in Enumerable.Range(0, weights.Length).OrderBy(i => weights[i]))
            {
                widths[i] = Math.Max(floor, Math.Floor(remaining * weights[i] / total));
                remaining -= widths[i];
                total -= weights[i];
            }
            widths[^1] += remaining;
            return widths;
        }
    }

    private Layout? FitColumns(IReadOnlyList<BoardCard> cards, ColumnPlan plan, Density density,
        double width, double height, double reserve)
    {
        // Leave at least eight body characters across even in the larger distance preset.
        double minimum = Math.Max(210, Math.Ceiling(8 * density.Body + 2 * density.Inset + 4));
        if (minimum * plan.RowSizes.Max() > width) return null;
        var shared = plan.Shared.Select(row => ColumnPlan.Allocate(row, width, minimum, false)).ToArray();
        var aligned = Fit(shared);
        if (aligned is not null) return aligned;

        var independent = Fit(null);
        if (independent is null) return null;

        // A particularly tall row can dictate better shared dividers than the average.
        // Try its actual widths once before accepting a staggered two-row layout.
        if (plan.RowSizes is [var first, var second] && first == second)
        {
            var tallest = independent.Cards[0].Bounds.Height >= independent.Cards[first].Bounds.Height ? 0 : first;
            var cells = independent.Cards.Skip(tallest).Take(first).Select(s => s.Bounds.Width).ToArray();
            if (!cells.SequenceEqual(shared[0]) && Fit([cells, cells]) is { } straight) return straight;
        }
        return independent;

        Layout? Fit(double[][]? fixedWidths)
        {
            double remaining = height - reserve;
            var chosen = new List<(Measured[] Items, double Minimum)>();
            var widths = new double[plan.RowSizes.Length][];
            int start = 0;
            for (int r = 0; r < widths.Length; r++)
            {
                Measured[]? best = null;
                double limit = remaining;
                Consider(fixedWidths?[r] ?? shared[r]);
                if (fixedWidths is null)
                {
                    var balanced = ColumnPlan.Allocate(plan.Individual[r], width, minimum, false);
                    var wide = ColumnPlan.Allocate(plan.Individual[r], width, minimum, true);
                    if (!balanced.SequenceEqual(shared[r])) Consider(balanced);
                    if (!wide.SequenceEqual(balanced) && !wide.SequenceEqual(shared[r])) Consider(wide);
                }
                if (best is null) return null;
                chosen.Add((best, limit));
                remaining -= limit;
                start += best.Length;

                void Consider(double[] cells)
                {
                    var items = new Measured[cells.Length];
                    double tallest = 0;
                    for (int i = 0; i < cells.Length; i++)
                    {
                        if (MeasureCompleteSlot(cards[start + i], density, cells[i], double.PositiveInfinity, limit) is not { } item)
                            return;
                        items[i] = item;
                        tallest = Math.Max(tallest, item.Height);
                    }
                    if (best is not null && tallest >= limit) return;
                    if (items.Any(item => HomeworkLabels(item.Button).Any(label => !label.Complete))) return;
                    best = items;
                    limit = tallest;
                    widths[r] = cells;
                }
            }
            var template = new LeafTemplate(fixedWidths is null ? "adaptive-rows" : "aligned-columns", plan.RowSizes);
            return ArrangeLeafRows(chosen, template, cards.Count, width, height, reserve, widths);
        }
    }
}
