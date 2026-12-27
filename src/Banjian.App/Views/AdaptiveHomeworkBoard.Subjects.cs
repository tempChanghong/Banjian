using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private static bool IsShortened(Placement slot) => slot.Button is HomeworkCardButton { IsExcerpt: true };

    private static string? HiddenFieldsLink(BoardCard card, FittedPreview copy)
    {
        var hidden = new List<string>();
        if (card.HasCorrection) hidden.Add("更正");
        if (card.Optional.Length > 0) hidden.Add("选做");
        if (copy.Carry == PreviewCarry.InReader) hidden.Add("需带");
        if (card.Submission.Length > 0) hidden.Add("提交");
        return hidden.Count == 0 ? null : $"另有{string.Join("、", hidden)} ›";
    }

    // Only break a run of individually numbered lines. Never infer exercises from prose.
    internal static int CountQuestions(string body)
    {
        if (body.Length is < 24 or > 12000 || !body.Contains('\n')) return 0;
        int count = 0;
        foreach (var line in body.AsSpan().TrimEnd().EnumerateLines())
        {
            var text = line.Trim();
            int separator = text.IndexOfAny("．.、)）");
            if (separator is < 1 or > 3 || text.Length > 120 || text[(separator + 1)..].Trim().IsEmpty ||
                !int.TryParse(text[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out int n) ||
                n != ++count || count > 100) return 0;
        }
        return count >= 8 ? count : 0;
    }

    private static Grid QuestionColumns(string body, Density density)
    {
        string[] lines = body.TrimEnd().ReplaceLineEndings("\n").Split('\n');
        int split = density.SingleColumn ? density.Questions : (density.Questions + 1) / 2;
        var grid = new Grid { ColumnDefinitions = new(density.SingleColumn ? "*" : "*,*"), ColumnSpacing = density.Body };
        for (int column = 0; column < grid.ColumnDefinitions.Count; column++)
        {
            int start = column == 0 ? 0 : split;
            int count = column == 0 ? split : density.Questions - split;
            var text = Label(string.Join("\n", lines, start, count), density.Body, Ink, FontWeight.Normal);
            text.Classes.Add("homework-paragraph");
            text.Classes.Add("question-column");
            text.LineHeight = Math.Ceiling(density.Body * 1.22);
            SetColumn(text, column);
            grid.Children.Add(text);
        }
        return grid;
    }

    // A subject is just a layout constraint. Each publication keeps its own button,
    // tool targets, reading anchor, deadline and full unmodified command parameter.
    private Layout? ComposeSubjects(IReadOnlyList<BoardCard> cards, double width, double height, double reserve,
        bool distance, double minimumBody = 0)
    {
        if (cards.Count is 0 or > MaximumPagedCards || width < 570 || height < 205) return null;
        var lists = cards.Where(c => c.Body.Contains('\n')).Select(c => (Card: c, Count: CountQuestions(c.Body)))
            .Where(item => item.Count > 0).ToArray();
        bool useList = lists.Length == 1 && cards.Count <= 3 && width >= 760;
        bool school = cards.All(c => !string.IsNullOrEmpty(c.CourseId));
        if (!school && !useList) return null;
        var groups = cards.GroupBy(c => c.CourseId ?? c.RecordId).Select(g => g.ToArray()).ToArray();
        bool shortened = cards.Any(c => c.Optional.Length > MeasurementLimit);
        bool detailed = cards.Count == 4 && cards.Any(c =>
            c.Optional.Length > 0 && c.Bring.Length > 0 && c.Submission.Length > 0);
        if (!useList && (groups.Length > 6 || (groups.Length == cards.Count && !shortened && !detailed))) return null;
        if (cards.Any(c => c.Title.Length > 180 || c.Group.Length > 24 || c.Subject.Length > 8 ||
            c.Bring.Length + c.Submission.Length + c.Correction.Length > 600 ||
            c.Body.Length > MeasurementLimit && !(useList && c == lists[0].Card))) return null;

        int floor = distance ? (int)Math.Max(minimumBody, DistanceDensities[^1].Body) : 18;
        int cap = Math.Max(floor, (int)Math.Min(Math.Min(width / 36, height / 14), 46));
        if (distance) cap = Math.Max(cap, (int)DistanceDensities[0].Body);
        for (int size = cap; size >= floor; size -= size == floor + 1 ? 1 : 2)
        {
            var fit = TrySize(size);
            if (fit is null) continue;
            // A grouped subject must keep every publication. Refine only a full fit,
            // never trade a question or an optional task for one more DIP.
            if (!useList && size < cap && !fit.Cards.Any(IsShortened) &&
                TrySize(size + 1) is { } larger && !larger.Cards.Any(IsShortened))
                return larger;
            return fit;
        }
        return null;

        Layout? TrySize(int size)
        {
            var density = new Density(size, Math.Ceiling(size * .56), Math.Ceiling(size * (useList ? .26 : .36)),
                Math.Ceiling(size * (useList ? .16 : .22)), Math.Max(13, size * .56));
            // Preserve the largest readable size first. Spend spare height on rhythm before
            // falling back to compact spacing at that same size.
            return useList ? FitQuestionSheet(cards, lists[0].Card, lists[0].Count, density, width, height, reserve, distance)
                : FitGroups(groups, density with { Vertical = Math.Ceiling(size * .65), Gap = Math.Ceiling(size * .32) },
                    width, height, reserve) ?? FitGroups(groups, density, width, height, reserve);
        }
    }

    private Layout? FitQuestionSheet(IReadOnlyList<BoardCard> cards, BoardCard list, int count,
        Density density, double width, double height, double reserve, bool distance)
    {
        var others = cards.Where(c => c != list).ToArray();
        double cell = Math.Floor(width / Math.Max(1, others.Length));
        var below = others.Select(c => MeasureCard(c, density with { InlineGroup = true }, false, cell)).ToArray();
        double lower = below.Length == 0 ? 0 : below.Max(m => m.Height) + reserve;
        double top = height - lower;
        if (top < density.Body * 6) return null;
        // For a long list keep a readable floor for the excerpt. Recheck actual wrapping,
        // including the omitted-count link, rather than estimating from character counts.
        // A narrow half-column tends to leave the final few characters of every exercise stranded.
        bool single = width < 920;
        Measured Measure(int shown) => MeasureCard(list,
            density with { Questions = shown, Remaining = count - shown, SingleColumn = single }, false, width);
        var sheet = Measure(count);
        if (sheet.Height + reserve > top)
        {
            double excerptSize = single ? 20 : Math.Clamp(Math.Floor(width / 57), 18, 32);
            if (density.Body > excerptSize || (!single && count < 24) || distance) return null;
            int step = single ? 1 : 2;
            int lo = 4, hi = count / step;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                var cut = Measure(mid * step);
                if (cut.Height + reserve <= top)
                {
                    sheet = cut;
                    lo = mid + 1;
                }
                else hi = mid - 1;
            }
            if (sheet.Height + reserve > top) return null;
        }
        var slots = new List<Placement> { Put(sheet, 0, 0, width, top) };
        for (int i = 0; i < below.Length; i++)
            slots.Add(Put(below[i], i * cell, top, i == below.Length - 1 ? width - i * cell : cell, lower));
        return new(slots, single ? "question-list" : "question-columns");
    }

    private sealed record GroupPair(Measured Left, Measured Right, double LeftWidth)
    {
        public double Height => Math.Max(Left.Height, Right.Height);
    }

    private Layout? FitGroups(BoardCard[][] groups, Density density, double width, double height, double reserve)
    {
        // Measure each group at its actual column width. Pack the longest group beside
        // a wide double assignment with two shorter subjects underneath when possible.
        var ordered = groups.OrderByDescending(group => group.Sum(c =>
            25 + c.Body.Length + c.Title.Length + Math.Min(c.Optional.Length, 60) + c.Bring.Length +
            c.Submission.Length + c.Correction.Length + c.Group.Length)).ToArray();
        var slots = new List<Placement>();
        // Compare source instants, not the minute-only text shown on the board.
        static bool ShareDeadline(BoardCard[] group) => group.Length == 2 &&
            group[0].Group.Length > 0 && group[1].Group.Length > 0 && group[0].Group != group[1].Group &&
            group[0].DueAt is { } due && due == group[1].DueAt;

        Measured[] Measure(BoardCard[] group, double w)
        {
            bool numbered = group.Length > 1 && group.All(c => string.IsNullOrWhiteSpace(c.Group));
            bool sharedConflict = numbered && group.All(c => c.ConflictingHomework);
            return group.Select((c, i) => MeasureCard(c, density with
            {
                Entry = group.Length > 1 ? i + 1 : 0, Numbered = numbered, SharedConflict = sharedConflict,
                CommonDeadline = ShareDeadline(group),
                ShortOptional = c.Optional.Length > MeasurementLimit
            }, false, Math.Floor(w))).ToArray();
        }

        // Keep both publications as independent hit targets. Only split when each group is identifiable
        // and both columns fit at the current body size, including dates, notes and teacher actions.
        GroupPair? Across(BoardCard[] group, double w)
        {
            if (group.Length != 2 || string.IsNullOrWhiteSpace(group[0].Group) ||
                string.IsNullOrWhiteSpace(group[1].Group) || group[0].Group.Trim() == group[1].Group.Trim() ||
                w < Math.Max(560, density.Body * 20)) return null;
            bool commonDeadline = ShareDeadline(group);
            Measured Column(int index, double width, double header = 0) => MeasureCard(group[index], density with
            {
                Entry = index + 1, Across = true, HeaderHeight = header, CommonDeadline = commonDeadline,
                ShortOptional = group[index].Optional.Length > MeasurementLimit
            }, false, Math.Floor(width));
            static double Header(Measured item) => ((StackPanel)item.Button.Content!).Children[0].DesiredSize.Height;
            GroupPair Pair(double left)
            {
                var a = Column(0, left);
                var b = Column(1, w - left);
                // Either deadline can wrap under the subject. Align both class names below the taller header.
                if (Header(a) < Header(b)) a = Column(0, left, Header(b));
                else if (Header(b) < Header(a)) b = Column(1, w - left, Header(a));
                return new(a, b, left);
            }
            GroupPair? best = null;
            foreach (double ratio in new[] { .5, .55, .45, .6 })
            {
                double left = Math.Floor(w * ratio);
                var candidate = Pair(left);
                if (best is null || candidate.Height < best.Height) best = candidate;
            }
            return best;
        }

        double Minimum(Measured[] items) => items.Sum(m => m.Height + reserve);
        bool PlaceGroup(Measured[] items, Rect area, GroupPair? pair = null)
        {
            if (pair is not null && pair.Height + reserve <= area.Height)
            {
                double half = pair.LeftWidth;
                slots.Add(Put(pair.Left, area.X, area.Y, half, area.Height) with { JoinRight = true });
                slots.Add(Put(pair.Right, area.X + half, area.Y, area.Width - half, area.Height));
                return true;
            }
            if (Minimum(items) > area.Height) return false;
            double extra = Math.Min(density.Body * .42, (area.Height - Minimum(items)) / items.Length);
            double y = area.Top;
            for (int i = 0; i < items.Length; i++)
            {
                bool join = i + 1 < items.Length;
                double h = join ? items[i].Height + reserve + Math.Floor(extra) : area.Bottom - y;
                slots.Add(Put(items[i], area.X, y, area.Width, h) with { JoinBelow = join });
                y += h;
            }
            return true;
        }

        if (groups.Length == 4 && width >= 780)
        {
            foreach (double share in new[] { .38, .36, .4, .33 })
            {
                double left = Math.Floor(width * share), right = width - left, half = Math.Floor(right / 2);
                var lead = Measure(ordered[0], left);
                if (Minimum(lead) > height) continue;
                var upper = Measure(ordered[1], right);
                var lowerA = Measure(ordered[2], half);
                var lowerB = Measure(ordered[3], right - half);
                double bottom = Math.Max(Minimum(lowerA), Minimum(lowerB));
                var pair = Across(ordered[1], right);
                double top = pair is not null && pair.Height + reserve <= height - bottom
                    ? pair.Height + reserve : Minimum(upper);
                if (top > height - bottom) continue;
                double split = Math.Clamp(Math.Floor(height * .60), top, height - bottom);
                if (!PlaceGroup(lead, new(0, 0, left, height)) ||
                    !PlaceGroup(upper, new(left, 0, right, split), pair) ||
                    !PlaceGroup(lowerA, new(left, split, half, height - split)) ||
                    !PlaceGroup(lowerB, new(left + half, split, right - half, height - split)))
                {
                    slots.Clear();
                    continue;
                }
                return new(slots, "subject-spread");
            }
        }

        int columns = groups.Length == 1 ? 1 : groups.Length >= 5 && width >= 1060 ? 3 : 2;
        foreach (double share in columns == 2 ? new[] { .5, .57, .43 } : new[] { 1d / columns })
        {
            slots.Clear();
            double x = 0;
            int start = 0;
            for (int col = 0; col < columns; col++)
            {
                int end = ordered.Length * (col + 1) / columns;
                double w = col == columns - 1 ? width - x : Math.Floor(width * share);
                var stack = ordered[start..end].Select(group =>
                {
                    var items = Measure(group, w);
                    var pair = Across(group, w);
                    double min = pair is null ? Minimum(items) : Math.Min(Minimum(items), pair.Height + reserve);
                    return (Items: items, Pair: pair, Minimum: min);
                }).ToArray();
                double spare = height - stack.Sum(group => group.Minimum);
                if (spare < 0) break;
                double y = 0;
                foreach (var group in stack)
                {
                    double h = group == stack[^1] ? height - y : group.Minimum + Math.Floor(spare / stack.Length);
                    if (!PlaceGroup(group.Items, new(x, y, w, h), group.Pair)) return null;
                    y += h;
                }
                x += w;
                start = end;
            }
            if (start == ordered.Length) return new(slots, "subject-columns");
        }
        return null;
    }
}
