using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Banjian.Core;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private const int MaximumPagedCards = 8;
    private bool _trackReplay;
    private bool _leafReplay;
    private BoardReadingScope? _readingScope;
    private string? _readingCardId;
    private ReplayKey? _lastReplayKey;
    private List<Layout>? _lastReplayPages;
    private Dictionary<MeasureKey, Measured>? _leafMeasures;
    private Dictionary<BoardCard, BoardCard>? _measurementPrefixes;
    private double _lastPlanMs;
    private int _replayPlans;
    private static readonly Density[] LeafDensities = [new(22, 19, 8, 7), new(20, 12, 6, 4), new(18, 9, 6, 3)];
    private static readonly Density[] LeafDistance = [new(27, 19, 8, 7), new(25, 15, 7, 5), new(23, 12, 6, 4)];
    private static readonly Density[] LeafDistanceLarge = [new(32, 19, 8, 7), new(29, 15, 7, 5), new(26, 12, 6, 4)];
    private Density[] DistanceDensities => _model!.BoardDistanceLargeActive ? LeafDistanceLarge : LeafDistance;

    internal void StartLayoutReplay(bool leafFlow)
    {
        _otherMode = null;
        _trackReplay = true;
        _leafReplay = leafFlow;
        _onePageOutcome = null;
        _lastReplayKey = null;
        _lastReplayPages = null;
        QueueRefresh();
    }

    internal LayoutReplay CaptureLayoutReplay()
    {
        var pages = _lastReplayPages ?? throw new InvalidOperationException("No replay layout has been measured.");
        return new(_page, _replayPlans, _lastPlanMs, pages.Select((page, index) => new ReplayPage(page.Template,
            page.Cards.Select(p => new ReplaySlot(((BoardCard)p.Button.CommandParameter!).RecordId, index, p.Bounds,
                IsShortened(p))).ToArray())).ToArray(), _onePageOutcome);
    }

    private bool UseLeafFlow => _trackReplay ? _leafReplay : _model?.UsesClassroomLayout == true;
    private bool PreferOnePage => _model?.OnePageLayoutReplay ?? (UseLeafFlow && _model is { BoardDistanceActive: false });

    private List<Layout> ReplayOrStandardPages(IReadOnlyList<BoardCard> cards, double width, double height, out string? anchorId)
    {
        anchorId = null;
        var scope = _model!.ReadingScope;
        if (_readingScope != scope)
        {
            _otherMode = null;
            _readingScope = scope;
            _readingCardId = null;
            _explicitReading = false;
            _page = 0;
            _lastReplayKey = null;
            _lastReplayPages = null;
        }

        if (!_trackReplay && !UseLeafFlow) return StandardPages(cards, width, height);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        SchoolNotice? notice = SelectInlineNotice();
        var key = new ReplayKey(cards, width, height, scale, _model!.BoardDistanceActive, PreferOnePage, notice?.Id,
            _model.BoardDistanceActive && _model.BoardDistanceLargeActive, cards.Count == 0 && !_model.HasBoardForSelectedDate);
        if (UseLeafFlow && _lastReplayKey == key && _lastReplayPages is { } unchanged) return unchanged;

        long start = Stopwatch.GetTimestamp();
        var previous = UseLeafFlow ? RememberMode(key) : null;
        _onePageOutcome = null;
        bool changingPreset = previous is not null && previous.Key.Distance && key.Distance &&
            previous.Key.LargeDistanceText != key.LargeDistanceText;
        // Keep the overview cached through a distance preset change. A larger
        // preset also inherits the actual size of each publication, even across pages.
        ModePlan? baseline = null;
        if (key.Distance && !key.OnePage && _model.OnePageLayoutReplay is null)
            baseline = changingPreset && !key.LargeDistanceText ? _otherMode : previous;
        var pages = UseLeafFlow
            ? (previous is null || changingPreset ? null : RestoreMode(key, notice, baseline)) ??
                PlanLeafPages(cards, width, height, scale, notice, baseline)
            : StandardPages(cards, width, height);
        if (!changingPreset) _otherMode = previous;
        _lastInlineCandidate = notice;
        _lastPlanMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _replayPlans++;
        if (UseLeafFlow && _lastReplayPages is { Count: > 0 } oldPages)
            (_page, anchorId) = FindReadingPage(oldPages, pages);
        _lastReplayKey = key;
        _lastReplayPages = pages;
        return pages;
    }

    private (int Page, string? AnchorId) FindReadingPage(IReadOnlyList<Layout> oldPages, IReadOnlyList<Layout> pages)
    {
        var destinationById = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < pages.Count; i++)
            foreach (var slot in pages[i].Cards)
                if (slot.Button.CommandParameter is BoardCard card)
                    destinationById.TryAdd(card.RecordId, i);

        int oldPage = Math.Clamp(_page, 0, oldPages.Count - 1);
        string? selectedId = _readingCardId;
        if (selectedId is not null && !oldPages[oldPage].Cards.Any(slot =>
                slot.Button.CommandParameter is BoardCard selected && selected.RecordId == selectedId))
            selectedId = null;
        if (selectedId is not null && destinationById.TryGetValue(selectedId, out int selectedPage))
            return (selectedPage, selectedId);

        var before = oldPages.SelectMany(page => page.Cards).Select(slot => ((BoardCard)slot.Button.CommandParameter!).RecordId).ToArray();
        int anchor = selectedId is null ? -1 : Array.IndexOf(before, selectedId);
        if (anchor < 0) anchor = oldPages.Take(oldPage).Sum(page => page.Cards.Count);
        // Locate the same record or its nearest surviving neighbor in the original order.
        for (int distance = 0; distance < before.Length; distance++)
        {
            int next = anchor + distance, previous = anchor - distance;
            if (next < before.Length && destinationById.TryGetValue(before[next], out int page)) return (page, before[next]);
            if (distance > 0 && previous >= 0 && previous < before.Length &&
                destinationById.TryGetValue(before[previous], out page)) return (page, before[previous]);
        }
        return (Math.Clamp(_page, 0, pages.Count - 1), null);
    }

    private List<Layout> PlanLeafPages(IReadOnlyList<BoardCard> cards, double width, double height, double scale,
        SchoolNotice? notice, ModePlan? baseline = null)
    {
        if (cards.Count == 0)
        {
            double noticeHeight = _model!.HasBoardForSelectedDate ? height : Math.Max(0, height - 94);
            return [new([], "empty", notice is null ? null : MakeNoticePlacement(notice,
                new Rect(0, 0, width, noticeHeight), side: true))];
        }
        _leafMeasures = new(ReferenceMeasurementComparer.Instance);
        try
        {
            double reserve = 1 / scale;
            if (PreferOnePage)
            {
                var one = FindOnePage(cards, width, height, reserve);
                if (one is not null)
                {
                    // Several readable long records deserve complete pages. A single outlier
                    // still shares the board with its neighbors. Explicit overview replay stays one page.
                    if (_model!.OnePageLayoutReplay is null && one.Cards.Any(IsShortened) &&
                        cards.Count <= MaximumPagedCards && cards.Count(c => c.Body.Length >= 180) >= 2)
                    {
                        var complete = PlanHomeworkPages(cards, width, height, reserve, LeafDensities);
                        if (complete.Count == 2 && complete.All(p => !p.Cards.Any(IsShortened)))
                        {
                            _onePageOutcome = "overflow-pages";
                            return complete;
                        }
                    }
                    return [notice is null ? one : TryFitInlineNotice(cards, one, notice, width, height, reserve) ?? one];
                }
                var overflow = PlanOnePageOverflow(cards, width, height, reserve);
                if (overflow is not null)
                {
                    _onePageOutcome = "overflow-pages";
                    return overflow;
                }
            }
            var densities = _model!.BoardDistanceActive ? DistanceDensities : LeafDensities;
            var floors = baseline?.BodySizes();
            var pages = PlanHomeworkPages(cards, width, height, reserve, densities, floors);
            // The overview may have found a complete arrangement (e.g. a spanning
            // subject) that the distance templates cannot reproduce at the same size.
            if (baseline is { Pages: [var single] } && (pages.Count > 1 || pages[0].Cards.Any(IsShortened)) &&
                single.Slots.All(s => !s.Spec.Preview && !s.Spec.Density.ShortOptional && s.Spec.Density.Remaining == 0 &&
                    s.Spec.Density.Body >= densities[^1].Body) &&
                Equals(baseline.Candidate, notice) && RebuildMode(baseline, notice) is { } intact)
                return intact;
            if (_model.BoardDistanceActive && !PreferOnePage && notice is not null)
            {
                double firstPageHeight = pages.Count > 1 ? height - PageBarHeight : height;
                pages[0] = TryFitDistanceNotice(pages[0], notice, width, firstPageHeight, reserve, densities, floors) ?? pages[0];
            }
            return pages;
        }
        finally
        {
            _leafMeasures = null;
            _measurementPrefixes = null;
        }
    }

    private List<Layout>? PlanOnePageOverflow(IReadOnlyList<BoardCard> cards, double width, double height, double reserve)
    {
        double pageHeight = Math.Max(0, height - PageBarHeight);
        var pages = new List<Layout>();
        for (int start = 0; start < cards.Count;)
        {
            Layout? page = null;
            int count = Math.Min(cards.Count - start, MaximumPagedCards);
            for (; count > 0; count--)
            {
                // A partial page must not regroup publications around a subject that continues
                // on the next page. Preserve the feed order and the reader's page anchor.
                page = FindOnePage(cards.Skip(start).Take(count).ToArray(), width, pageHeight, reserve, preserveOrder: true);
                if (page is not null) break;
            }
            if (page is null) return null;

            pages.Add(page);
            start += count;
        }
        return pages;
    }

    private static Density[] RespectBodySizes(IReadOnlyList<BoardCard> cards, Density[] densities,
        Dictionary<BoardCard, double>? floors)
    {
        if (floors is not { Count: > 0 }) return densities;
        double minimum = cards.Max(card => floors.GetValueOrDefault(card));
        if (minimum <= densities[^1].Body) return densities;
        // Only the records actually sharing this page constrain it. Try the
        // inherited size with compact spacing before splitting the page.
        return [.. densities.Where(d => d.Body >= minimum), densities[^1] with { Body = minimum }];
    }

    private List<Layout> PlanHomeworkPages(IReadOnlyList<BoardCard> cards, double width, double height, double reserve,
        Density[] densities, Dictionary<BoardCard, double>? floors = null)
    {
        var whole = RespectBodySizes(cards, densities, floors);
        if (_model!.BoardDistanceActive && ComposeSubjects(cards, width, height, reserve, distance: true,
                minimumBody: whole[^1].Body) is { } grouped)
            return [grouped];
        if (_model.BoardDistanceActive && cards.Count <= 2 && FitSparseBoard(cards,
                LeafTemplates.Get(cards.Count, width, LongestIndex(cards)).First(), width, height, reserve,
                sharesWithNotice: false, minimum: whole[0].Body) is { } sparse)
            return [sparse];
        var full = FindLeafLayout(cards, width, height, reserve, whole, [], adapt: _model.BoardDistanceActive);
        if (full is not null) return [full];

        double pageHeight = Math.Max(0, height - PageBarHeight);
        // A record that cannot fit even on a page of its own needs a reader.
        // Give neighboring records the remaining space instead of making an isolated preview page.
        var requiredPreviews = cards.Where(card => FindLeafLayout([card], width, pageHeight, reserve,
                RespectBodySizes([card], densities, floors), []) is null)
            .ToHashSet();
        if (requiredPreviews.Count > 0)
        {
            var mixed = FindLeafLayout(cards, width, height, reserve, whole, requiredPreviews);
            if (mixed is not null) return [mixed];
        }

        if (!_model!.OnePageLayoutReplay.HasValue && cards.Count(c => c.Body.Length >= 180) < 2 && requiredPreviews.Count == 0 && cards.Count is > 1 and <= MaximumPagedCards &&
            FindSingleOutlier(cards, width, densities[0]) is { } outlier)
        {
            var mostlyFull = FindLeafLayout(cards, width, height, reserve, whole, [outlier]);
            if (mostlyFull is not null) return [mostlyFull];
        }

        var pages = new List<Layout>();
        for (int start = 0; start < cards.Count;)
        {
            Layout? next = null;
            int count = Math.Min(cards.Count - start, MaximumPagedCards);
            for (; count > 0; count--)
            {
                var batch = cards.Skip(start).Take(count).ToArray();
                next = FindLeafLayout(batch, width, pageHeight, reserve, RespectBodySizes(batch, densities, floors),
                    requiredPreviews, fitLastSize: _model.BoardDistanceActive && count > 1);
                if (next is not null) break;
            }
            if (next is null)
            {
                var card = cards[start];
                var single = RespectBodySizes([card], densities, floors);
                next = FindLeafLayout([card], width, pageHeight, reserve, single, [card]);
                if (next is null)
                {
                    var button = MakeCard(card, single[^1], preview: true, linkOnly: true);
                    next = new([new(button, new(0, 0, width, pageHeight))], "full-text-link");
                }
                count = 1;
            }
            pages.Add(next);
            start += count;
        }
        return pages;
    }

    private Layout? TryFitDistanceNotice(Layout baseline, SchoolNotice notice, double width, double height, double reserve,
        Density[] densities, Dictionary<BoardCard, double>? floors)
    {
        var cards = baseline.Cards.Select(slot => (BoardCard)slot.Button.CommandParameter!).ToArray();
        var previews = baseline.Cards.Where(IsShortened)
            .Select(slot => (BoardCard)slot.Button.CommandParameter!).ToHashSet();
        // Spend at most one regular size step on an important notice. Keep the preset's readable floor and homework contents.
        double bodyFloor = Math.Min(densities[1].Body, SmallestHomeworkBody(baseline));
        densities = RespectBodySizes(cards, densities, floors);
        foreach (var bounds in ActionNoticeRegions(width, height))
        {
            var placement = MakeActionNoticePlacement(notice, bounds);
            if (placement is null) continue;
            var candidate = FindLeafLayout(cards, width, height - bounds.Height, reserve, densities, previews);
            if (candidate is null || SmallestHomeworkBody(candidate) < bodyFloor || !RetainsHomework(baseline, candidate)) continue;
            return WithInlineNotice(candidate, placement);
        }
        return null;
    }

    private Layout? FindLeafLayout(IReadOnlyList<BoardCard> cards, double width, double height, double reserve,
        Density[] densities, HashSet<BoardCard> previews, bool adapt = false, bool fitLastSize = false)
    {
        if (height < 64 || width < 120 || cards.Count > MaximumPagedCards ||
            cards.Any(card => IsOverMeasureBudget(card) && !previews.Contains(card))) return null;
        string? previousTemplate = _lastReplayPages?.ElementAtOrDefault(_page)?.Template;
        int longest = LongestIndex(cards);
        var templates = LeafTemplates.Get(cards.Count, width, longest)
            .Concat(LeafTemplates.Get(cards.Count, width + 2 * reserve, longest).Where(t => t.Id == previousTemplate))
            .DistinctBy(t => t.Id).ToArray();
        var adaptive = adapt ? ColumnPlan.Create(cards, templates[0]) : null;
        var span = adaptive is null ? null : PlanSpan(cards, width, height);
        var candidates = previews.Count == 0 ? GrowType(densities, width, height, cards.Count, fillBoard: adapt).ToArray() : densities;
        return SearchFullSizes(candidates, densities[0].Body, FitComplete);

        Layout? FitComplete(Density density, bool _)
        {
            var reference = Place(cards, density, previews, width, height - reserve, referenceOnly: true);
            if (reference is not null)
                reference = reference with { Cards = reference.Cards.Select(slot => slot.Bounds.Bottom >= height - reserve - .01
                    ? slot with { Bounds = new(slot.Bounds.X, slot.Bounds.Y, slot.Bounds.Width, slot.Bounds.Height + reserve) }
                    : slot).ToArray() };

            // Stop once the preferred template fits, otherwise keep the original fallback order.
            if (reference is not null && reference.Template == previousTemplate) return reference;
            foreach (var template in templates)
                if (template.Id == previousTemplate &&
                    PlaceLeafRows(cards, template, density, previews, width, height, reserve) is { } preferred)
                    return preferred;
            if (reference is not null) return reference;
            foreach (var template in templates)
                if (template.Id != previousTemplate &&
                    PlaceLeafRows(cards, template, density, previews, width, height, reserve) is { } fitted)
                    return fitted;
            if (span is not null && density.Body <= densities[0].Body &&
                FitSpan(cards, span, density, width, height, reserve) is { } across)
                return across;
            if (adaptive is not null && density.Body <= densities[0].Body &&
                FitColumns(cards, adaptive, density, width, height, reserve) is { } variable)
                return variable;
            // Only try additional cuts at the smallest allowed size. Prefixes
            // during pagination must not repeat the full-board size search.
            if ((fitLastSize || adapt) && density == densities[^1] && !cards.Any(previews.Contains))
            {
                if (fitLastSize && ColumnPlan.Create(cards, templates[0]) is { } columns &&
                    FitColumns(cards, columns, density, width, height, reserve) is { } divided)
                    return divided;
                var wide = PickWiderRow(cards, templates.Max(t => t.RowSizes.Max()), width, density);
                if (wide is not null)
                    return PlaceLeafRows(cards, wide, density, previews, width, height, reserve);
            }
            return null;
        }
    }

    // Probe enlarged sizes two DIP apart, then check the intervening size just
    // above the first fit. Never skip compact presets or different spacings at one size.
    private static Layout? SearchFullSizes(Density[] sizes, double regular, Func<Density, bool, Layout?> fit)
    {
        bool refine = false;
        for (int i = 0; i < sizes.Length; i++)
        {
            double body = sizes[i].Body;
            bool last = i + 1 == sizes.Length || sizes[i + 1].Body != body;
            if (!refine && body > regular && i > 0 && i + 1 < sizes.Length &&
                sizes[i - 1].Body == body + 1 && sizes[i + 1].Body == body - 1)
            {
                refine = true;
                continue;
            }
            if (fit(sizes[i], last) is { } page)
                return refine ? fit(sizes[i - 1], true) ?? page : page;
            refine = false;
        }
        return null;
    }

    private IEnumerable<Density> GrowType(Density[] baseSizes, double width, double height, int count,
        bool fillBoard = false)
    {
        var regular = baseSizes[0];
        // Only offer larger sizes when both dimensions have room. Measuring each candidate
        // against the actual wrapping and padding still decides whether it can be used.
        double room = Math.Min(width / 48, height / 25);
        double cap = Math.Clamp(room, regular.Body, regular.Body + (count <= 2 ? 14 : 10));
        int step = 2;
        // Only refine the complete board. Repeating this search for every overflow
        // prefix or notice size would multiply the cost of measuring long homework.
        if (fillBoard && count is >= 3 and <= 6 && width >= 1000 && height >= 400)
        {
            step = 1;
            double target = Math.Min(40, Math.Min(width / 43, height / 23));
            if (_model!.ShowSchoolNoticeBoard)
                target = Math.Max(target, Math.Min(36, Math.Min(width / 40, height / 16)));
            int increase = !_model.BoardDistanceActive ? 0 : _model.BoardDistanceLargeActive ? 2 : 1;
            cap = Math.Max(cap, target + increase);
        }
        for (double body = regular.Body + step * Math.Floor((cap - regular.Body) / step); body > regular.Body; body -= step)
        {
            double extra = body - regular.Body;
            yield return regular with { Body = body, Gap = regular.Gap + Math.Floor(extra / 4),
                Vertical = regular.Vertical + Math.Floor(extra / 3) };
        }
        foreach (var size in baseSizes) yield return size;
    }

    private Layout? PlaceLeafRows(IReadOnlyList<BoardCard> cards, LeafTemplate template, Density density,
        HashSet<BoardCard> previews, double width, double height, double reserve)
    {
        double remaining = height - reserve;
        var rows = new List<(Measured[] Items, double Minimum)>();
        int offset = 0;
        foreach (int columns in template.RowSizes)
        {
            double slotWidth = Math.Floor(width / columns);
            var measured = cards.Skip(offset).Take(columns).Select(card => MeasureCard(card, density, previews.Contains(card),
                slotWidth,
                readingWidth: columns == 1 ? 810 : double.PositiveInfinity)).ToArray();
            double minimum = measured.Max(m => m.Height);
            remaining -= minimum;
            if (remaining < 0) return null;
            rows.Add((measured, minimum));
            offset += columns;
        }
        return ArrangeLeafRows(rows, template, cards.Count, width, height, reserve);
    }

    private static Layout? ArrangeLeafRows(List<(Measured[] Items, double Minimum)> rows,
        LeafTemplate template, int count, double width, double height, double reserve, double[][]? widths = null)
    {
        double spare = height - rows.Sum(row => row.Minimum);
        if (spare < reserve) return null;

        var slots = new List<Placement>(count);
        double y = 0;
        for (int j = 0; j < rows.Count; j++)
        {
            var row = rows[j];
            int columns = row.Items.Length;
            double bonus = j == 0 && template.PreferredFirstRow > 0
                ? Math.Clamp(height * template.PreferredFirstRow - row.Minimum, 0, spare) : spare / (rows.Count - j);
            double rowHeight = j == rows.Count - 1 ? height - y : row.Minimum + Math.Floor(bonus);
            double slotWidth = Math.Floor(width / columns);
            double x = 0;
            for (int i = 0; i < columns; i++)
            {
                double cell = i == columns - 1 ? width - x : widths?[j][i] ?? slotWidth;
                slots.Add(Put(row.Items[i], x, y, cell, rowHeight));
                x += cell;
            }
            spare -= rowHeight - row.Minimum;
            y += rowHeight;
        }
        return new(slots, template.Id);
    }

    private BoardCard? FindSingleOutlier(IReadOnlyList<BoardCard> cards, double width, Density density)
    {
        var measured = cards.Select(card => (Card: card, Height: IsOverMeasureBudget(card) ? double.PositiveInfinity :
            MeasureCard(card, density, false, Math.Min(width, 810)).Height)).OrderByDescending(item => item.Height).ToArray();
        return measured[0].Height > measured[1].Height * 2.5 ? measured[0].Card : null;
    }

    private static bool IsOverMeasureBudget(BoardCard card) =>
        card.Body.Length + card.Optional.Length + card.Bring.Length + card.Submission.Length + card.Correction.Length > MeasurementLimit ||
        card.Title.Length > 280;

    private static int LongestIndex(IReadOnlyList<BoardCard> cards) => Enumerable.Range(0, cards.Count)
        .MaxBy(i => cards[i].Body.Length + cards[i].Optional.Length + cards[i].Bring.Length + cards[i].Submission.Length);

    private readonly record struct ReplayKey(IReadOnlyList<BoardCard> Cards, double Width, double Height, double Scale,
        bool Distance, bool OnePage, string? NoticeId, bool LargeDistanceText, bool UnknownDay);
    private readonly record struct MeasureKey(BoardCard Card, Density Density, bool Preview, double Width,
        double ReadingWidth, int PreviewLines);
    private sealed class ReferenceMeasurementComparer : IEqualityComparer<MeasureKey>
    {
        public static ReferenceMeasurementComparer Instance { get; } = new();
        public bool Equals(MeasureKey x, MeasureKey y) => ReferenceEquals(x.Card, y.Card) &&
            x.Density == y.Density && x.Preview == y.Preview && x.Width == y.Width &&
            x.ReadingWidth == y.ReadingWidth && x.PreviewLines == y.PreviewLines;
        public int GetHashCode(MeasureKey key) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Card),
            key.Density, key.Preview, key.Width, key.ReadingWidth, key.PreviewLines);
    }
}

internal sealed record LayoutReplay(int CurrentPage, int Builds, double PlanMilliseconds, ReplayPage[] Pages, string? OnePageOutcome);
internal sealed record ReplayPage(string Template, ReplaySlot[] Slots);
internal sealed record ReplaySlot(string Subject, int Page, Rect Bounds, bool Preview);
