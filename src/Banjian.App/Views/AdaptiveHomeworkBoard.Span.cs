namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private static readonly double[] LeftShares = [.255, .29, .33];

    // Three short assignments on the left, two above a longer assignment on the right.
    // Indices describe geometry only. Keep placements (and keyboard order) in feed order.
    private sealed record SpanPlan(int[] Left, int[] Upper, int Long, double Split);

    private SpanPlan? PlanSpan(IReadOnlyList<BoardCard> cards, double width, double height)
    {
        if (cards.Count != 6 || width < 1000 || height < 400 ||
            cards.Any(c => c.IsFeatured || IsOverMeasureBudget(c)) ||
            cards.Select(c => c.CourseId ?? c.RecordId).Distinct().Count() != 6) return null;

        static int Weight(BoardCard c) => c.Body.Length + c.Title.Length + c.Optional.Length +
            c.Submission.Length + c.Correction.Length + c.Bring.Length + 10 * c.Body.AsSpan().Count('\n');
        var weights = cards.Select(Weight).ToArray();
        // Scope changes clear the old pages. Keep the actual split across minor edits, but
        // always measure the new text. A rewritten assignment can change its role.
        if (_lastReplayPages is [{ Span: { } prior } previous] &&
            previous.Cards.Select((slot, i) => slot.Button.CommandParameter is BoardCard old &&
                old.RecordId == cards[i].RecordId && Math.Abs(Weight(old) - weights[i]) <= 10).All(same => same))
            return prior;
        var rank = Enumerable.Range(0, cards.Count).OrderBy(i => weights[i]).ToArray();
        if (weights[rank[3]] < 1.25 * weights[rank[2]] || weights[rank[5]] < 1.2 * weights[rank[4]] ||
            weights[rank[5]] < 60) return null;
        var upper = rank[3..5].Order().ToArray();
        double ratio = (double)weights[upper[0]] / Math.Max(1, weights[upper[0]] + weights[upper[1]]);
        return new(rank[..3].Order().ToArray(), upper, rank[5], Math.Clamp(Math.Round(ratio * 20) / 20, .4, .6));
    }

    private Layout? FitSpan(IReadOnlyList<BoardCard> cards, SpanPlan plan, Density density,
        double width, double height, double reserve)
    {
        density = density with { Inset = 14, Vertical = 8, Gap = 7, Spanning = true };
        double available = height - reserve;
        var items = new Measured[cards.Count];
        // Snap cuts to a four-DIP grid so small width changes don't shift every divider.
        static double Cut(double room, double fraction) => 4 * Math.Floor(room * fraction / 4);
        foreach (double fraction in LeftShares)
        {
            double left = Cut(width, fraction);
            double right = width - left;
            double used = 0;
            foreach (int i in plan.Left)
            {
                if (!Measure(i, left, available - used))
                {
                    used = double.PositiveInfinity;
                    break;
                }
                used += items[i].Height;
            }
            if (used > available || !Measure(plan.Long, right, available)) continue;

            double upperLimit = available - items[plan.Long].Height;
            int a = plan.Upper[0], b = plan.Upper[1];
            if (upperLimit <= 0) continue;
            for (int attempt = 0; attempt < (plan.Split == .5 ? 1 : 2); attempt++)
            {
                double split = attempt == 0 ? plan.Split : .5;
                double first = Cut(right, split);
                if (!Measure(a, first, upperLimit) || !Measure(b, right - first, upperLimit)) continue;
                double top = Math.Max(items[a].Height, items[b].Height);
                top += Math.Floor((height - top - items[plan.Long].Height) / 2);
                var slots = new Placement[cards.Count];
                double y = 0;
                double extra = Math.Floor((height - used) / plan.Left.Length);
                foreach (int i in plan.Left)
                {
                    double cell = i == plan.Left[^1] ? height - y : items[i].Height + extra;
                    slots[i] = Put(items[i], 0, y, left, cell);
                    y += cell;
                }
                slots[a] = Put(items[a], left, 0, first, top);
                slots[b] = Put(items[b], left + first, 0, right - first, top);
                slots[plan.Long] = Put(items[plan.Long], left, top, right, height - top);
                return new(slots, "three-left-span", Span: plan with { Split = split });
            }
        }
        return null;

        bool Measure(int i, double cell, double limit)
        {
            if (limit <= 0 || MeasureCompleteSlot(cards[i], density, cell, double.PositiveInfinity, limit) is not { } item ||
                item.Button is HomeworkCardButton { StackedDeadline: true } ||
                HomeworkLabels(item.Button).Any(label => !label.Complete)) return false;
            items[i] = item;
            return true;
        }
    }
}
