using Avalonia;
using Banjian.Core;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    // Keep only the other mode's geometry. Buttons, bindings and focus always belong to the live board.
    private ModePlan? _otherMode;
    internal int RestoredPlans { get; private set; }

    private readonly record struct CardSpec(BoardCard Card, Density Density, bool Preview, bool LinkOnly,
        double ReadingWidth, int PreviewLines, double AvailableWidth, FittedPreview? Fitted);
    private readonly record struct PlannedSlot(CardSpec Spec, Rect Bounds, bool JoinBelow, bool JoinRight, double TopInset);
    private sealed record PlannedNotice(Rect Bounds, bool IsSide, bool ActionOnly, bool Compact);
    private sealed record PlannedPage(string Template, PlannedSlot[] Slots, PlannedNotice? Notice, SpanPlan? Span);
    private sealed record ModePlan(ReplayKey Key, SchoolNotice? Candidate, string? Outcome, PlannedPage[] Pages)
    {
        public Dictionary<BoardCard, double> BodySizes()
        {
            var sizes = new Dictionary<BoardCard, double>(ReferenceEqualityComparer.Instance);
            foreach (var slot in Pages.SelectMany(p => p.Slots))
                if (!slot.Spec.LinkOnly) sizes[slot.Spec.Card] = slot.Spec.Density.Body;
            return sizes;
        }
    }

    private ModePlan? RememberMode(ReplayKey next)
    {
        if (_lastReplayKey is not { } key || _lastReplayPages is not { Count: > 0 } pages ||
            key.Distance == next.Distance && key.OnePage == next.OnePage && key.LargeDistanceText == next.LargeDistanceText ||
            key with { Distance = next.Distance, OnePage = next.OnePage, LargeDistanceText = next.LargeDistanceText,
                NoticeId = next.NoticeId } != next)
            return null;

        return new(key, _lastInlineCandidate, _onePageOutcome, pages.Select(page => new PlannedPage(page.Template,
            page.Cards.Select(slot => new PlannedSlot(((HomeworkCardButton)slot.Button).Spec, slot.Bounds,
                slot.JoinBelow, slot.JoinRight, slot.TopInset)).ToArray(),
            page.Notice is { } n ? new PlannedNotice(n.Bounds, n.IsSide, n.ActionOnly, n.Compact) : null, page.Span)).ToArray());
    }

    private List<Layout>? RestoreMode(ReplayKey key, SchoolNotice? notice, ModePlan? baseline)
    {
        if (_otherMode is not { } saved || saved.Key != key || !Equals(saved.Candidate, notice)) return null;
        // A board refreshed while already in distance mode may have been planned
        // before we ever saw the overview for these records.
        if (baseline is not null)
        {
            var sizes = baseline.BodySizes();
            if (saved.Pages.SelectMany(p => p.Slots).Any(s => s.Spec.Density.Body < sizes.GetValueOrDefault(s.Spec.Card)))
                return null;
        }
        var pages = RebuildMode(saved, notice);
        if (pages is null) return null;
        _onePageOutcome = saved.Outcome;
        RestoredPlans++;
        return pages;
    }

    private List<Layout>? RebuildMode(ModePlan saved, SchoolNotice? notice)
    {
        var pages = new List<Layout>(saved.Pages.Length);
        foreach (var page in saved.Pages)
        {
            InlineNoticePlacement? inline = null;
            if (page.Notice is { } n)
            {
                if (notice is null) return null;
                inline = n.Compact ? MakeCompactNotice(notice, n.Bounds, out _)
                    : n.ActionOnly ? MakeActionNoticePlacement(notice, n.Bounds) : MakeNoticePlacement(notice, n.Bounds, n.IsSide);
                if (inline is null) return null;
            }
            var cards = new List<Placement>(page.Slots.Length);
            foreach (var slot in page.Slots)
            {
                var s = slot.Spec;
                var button = MakeCard(s.Card, s.Density, s.Preview, s.LinkOnly, s.ReadingWidth, s.PreviewLines,
                    s.AvailableWidth, s.Fitted);
                cards.Add(new(button, slot.Bounds, slot.JoinBelow, slot.JoinRight, slot.TopInset));
            }
            pages.Add(new(cards, page.Template, inline, page.Span));
        }
        return pages;
    }
}
