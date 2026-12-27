using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Banjian.Core;

namespace Banjian.Views;

internal enum NoticePlacement { Changed, Waiting, Displayed, Distance, MultiplePages, Ready, NoSpace, Placed }

internal sealed partial class AdaptiveHomeworkBoard
{
    private const double CompactNoticeHeight = 52;
    private const int NoticeMeasureLimit = 4096;
    private const double MultiSubjectSideNoticeWidth = 1460;
    private static readonly IBrush NoticeUrgent = Brush.Parse("#E6998C");
    private static readonly IBrush NoticeUrgentSurface = Brush.Parse("#281C19");
    private static readonly IBrush NoticeSurface = Brush.Parse("#242018");
    private static readonly Thickness NoticeSidePadding = new(20, 16);
    private static readonly Thickness NoticeRowPadding = new(16, 8);
    private static readonly Thickness NoticeDistancePadding = new(20, 10);
    private static readonly FuncControlTemplate<Button> InlineNoticeTarget = new((button, _) =>
    {
        var presenter = new ContentPresenter
        {
            Padding = button.Padding, Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = button.VerticalContentAlignment
        };
        presenter.Bind(ContentPresenter.ContentProperty, button.GetObservable(ContentControl.ContentProperty));
        return presenter;
    });
    private (BoardReadingScope Scope, string Id)? _requestedInlineNotice;
    private SchoolNotice? _lastInlineCandidate;

    private SchoolNotice? SelectInlineNotice()
    {
        if (_model is not { ShowSchoolNoticeBoard: true } model) return null;
        if (!PreferOnePage && !model.BoardDistanceActive) return null;
        if (_requestedInlineNotice is { } requested)
        {
            var selected = model.Notices.FirstOrDefault(notice => notice.Id == requested.Id);
            if (requested.Scope != model.ReadingScope || selected is null) _requestedInlineNotice = null;
            else if (PreferOnePage) return selected;
        }
        if (model.AllCards.Count == 0) return model.Notices.FirstOrDefault();
        var notices = model.Notices.Where(notice => (notice.IsUrgent || notice.IsImportant) &&
            !string.IsNullOrWhiteSpace(notice.Content) && notice.Content.Trim() != notice.DisplayTitle.Trim());
        var lead = notices.FirstOrDefault();
        if (!PreferOnePage || lead is null) return lead;
        return notices.FirstOrDefault(notice => notice.Id == _lastReplayKey?.NoticeId && notice.Priority == lead.Priority) ?? lead;
    }

    internal event Action? NoticeLayoutChanged;

    internal NoticePlacement GetNoticePlacement(SchoolNotice notice)
    {
        if (_model is not { ShowSchoolNoticeBoard: true } model || !model.Notices.Contains(notice))
            return NoticePlacement.Changed;
        if (_queued || _readingScope != model.ReadingScope || _lastReplayPages is not { Count: > 0 } pages ||
            Bounds.Width <= 0 || Bounds.Height <= 0) return NoticePlacement.Waiting;
        if (pages[_page].Notice?.Button.CommandParameter is SchoolNotice displayed && displayed == notice)
            return NoticePlacement.Displayed;
        if (!PreferOnePage) return NoticePlacement.Distance;
        return pages.Count > 1 ? NoticePlacement.MultiplePages : NoticePlacement.Ready;
    }

    internal NoticePlacement PlaceNotice(SchoolNotice notice)
    {
        var state = GetNoticePlacement(notice);
        if (state != NoticePlacement.Ready) return state;

        // Use exactly the same plan as the next render, including empty days and overflow.
        string? outcome = _onePageOutcome;
        try
        {
            var pages = PlanLeafPages(_model!.AllCards, Bounds.Width, Bounds.Height,
                TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, notice);
            if (pages.Count != 1) return NoticePlacement.MultiplePages;
            if (pages[0].Notice is null) return NoticePlacement.NoSpace;
        }
        finally { _onePageOutcome = outcome; }

        _requestedInlineNotice = (_model.ReadingScope, notice.Id);
        QueueRefresh();
        return NoticePlacement.Placed;
    }

    private void UpdateInlineNotice()
    {
        var notice = SelectInlineNotice();
        if (notice?.Id != _lastReplayKey?.NoticeId)
        {
            QueueRefresh();
            return;
        }
        if (notice is not null && _lastReplayPages is [{ Notice: { } inline }, ..] && !Equals(inline.Button.CommandParameter, notice))
        {
            var content = inline.Compact ? FitCompactNotice(notice, inline.Bounds, out _)
                : inline.ActionOnly ? FitActionNoticeContent(notice, inline.Bounds)
                : FitNoticeContent(notice, inline.Bounds, inline.IsSide, inline.Button.Padding, out _, out _) ?? NoticeReaderLink(notice);
            if (content is null)
            {
                _lastReplayKey = null;
                QueueRefresh();
                return;
            }
            inline.Button.Content = content;
            _lastInlineCandidate = notice;
            BindInlineNotice(inline, notice);
            NoticeLayoutChanged?.Invoke();
        }
        else if (notice is not null && notice != _lastInlineCandidate && _lastReplayPages is [{ Notice: null }, ..])
        {
            _lastReplayKey = null;
            QueueRefresh();
        }
    }

    private void RestoreInlineNoticeFocus(Button? focused, InlineNoticePlacement? placement)
    {
        if (focused?.CommandParameter is not SchoolNotice previous ||
            AutomationProperties.GetAutomationId(focused) != "ReadInlineSchoolNotice") return;
        if (placement?.Button.CommandParameter is SchoolNotice current && current.Id == previous.Id)
        {
            placement.Button.Focus();
            return;
        }
        var noticeStrip = this.GetVisualAncestors().OfType<BoardSpread>().FirstOrDefault()?
            .GetVisualDescendants().OfType<NoticeStrip>().FirstOrDefault(strip => strip.IsEffectivelyVisible);
        var actions = noticeStrip?.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyEnabled && button.IsEffectivelyVisible);
        var target = actions?.FirstOrDefault(button => button.CommandParameter is SchoolNotice item && item.Id == previous.Id)
            ?? actions?.FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == "OpenNotices");
        target?.Focus();
    }

    private Layout? TryFitInlineNotice(IReadOnlyList<BoardCard> cards, Layout baseline, SchoolNotice notice,
        double width, double height, double reserve)
    {
        string? baselineOutcome = _onePageOutcome;
        double baselineType = cards.Count is >= 4 and <= 6 && width >= MultiSubjectSideNoticeWidth
            ? SmallestHomeworkBody(baseline) : 0;
        (Layout Page, string? Outcome, (double Body, bool Complete, int Length) Score)? best = null;
        foreach (var (bounds, side) in NoticeRegions(cards.Count, width, height))
        {
            var placement = MakeNoticePlacement(notice, bounds, side, out int visibleLength, out bool complete);
            if (placement is null) continue;
            if (best is { } current && current.Score.Body == baselineType &&
                !complete && visibleLength <= current.Score.Length) continue;

            double workWidth = side ? bounds.X : width;
            double workHeight = side ? height : height - bounds.Height;
            var candidate = FindOnePage(cards, workWidth, workHeight, reserve, sharesWithNotice: true);
            if (candidate is null || !RetainsHomework(baseline, candidate))
            {
                _onePageOutcome = baselineOutcome;
                continue;
            }

            // Prefer preserving the current homework type before spending more space on the notice.
            double body = baselineType == 0 ? 0 : Math.Min(baselineType, SmallestHomeworkBody(candidate));
            var score = (Body: body, Complete: complete, Length: visibleLength);
            if (best is { } previous && score.CompareTo(previous.Score) <= 0) continue;

            var page = WithInlineNotice(candidate, placement);
            best = (page, _onePageOutcome, score);
            if (complete && body == baselineType) break;
        }
        if (best is { } fitted)
        {
            _onePageOutcome = fitted.Outcome;
            // Reuse the winning rows and type size. Never shorten the notice to gain homework space.
            if (notice.IsUrgent && fitted.Page.Notice is { IsSide: false, Bounds.Height: > CompactNoticeHeight } row &&
                fitted.Page.Template == CompactSixTemplate.Id && fitted.Page.Cards.Any(IsShortened))
            {
                var bounds = new Rect(row.Bounds.X, row.Bounds.Y, row.Bounds.Width, CompactNoticeHeight);
                if (MakeCompactNotice(notice, bounds, out int length) is { } compact && length >= fitted.Score.Length)
                {
                    var expanded = ExpandCompactRows(fitted.Page, compact, reserve);
                    if (RetainsHomework(fitted.Page, expanded) && VisibleBodyLength(expanded) > VisibleBodyLength(fitted.Page))
                        return expanded;
                }
            }
            return fitted.Page;
        }

        // On a dense board the actionable sentence can fit in less space than a full notice preview.
        foreach (var bounds in ActionNoticeRegions(width, height))
        {
            var placement = MakeActionNoticePlacement(notice, bounds);
            if (placement is null) continue;
            var candidate = FindOnePage(cards, width, height - bounds.Height, reserve, sharesWithNotice: true);
            if (candidate is not null && RetainsHomework(baseline, candidate)) return WithInlineNotice(candidate, placement);
            break;
        }

        _onePageOutcome = baselineOutcome;
        return null;
    }

    private static Layout WithInlineNotice(Layout homework, InlineNoticePlacement notice) => homework with
    {
        Notice = notice,
        Cards = notice.IsSide ? homework.Cards : homework.Cards.Select(item => item with
        {
            Bounds = item.Bounds.Translate(new Vector(0, notice.Bounds.Height))
        }).ToArray()
    };

    private static double SmallestHomeworkBody(Layout layout) => layout.Cards
        .SelectMany(slot => HomeworkLabels(slot.Button))
        .Where(label => label.IsBody)
        .Select(label => label.FontSize)
        .DefaultIfEmpty(0)
        .Min();

    private InlineNoticePlacement? MakeNoticePlacement(SchoolNotice notice, Rect bounds, bool side) =>
        MakeNoticePlacement(notice, bounds, side, out _, out _, allowReaderLink: true);

    private InlineNoticePlacement? MakeNoticePlacement(SchoolNotice notice, Rect bounds, bool side,
        out int visibleLength, out bool complete, bool allowReaderLink = false)
    {
        Thickness padding = side ? NoticeSidePadding : NoticeRowPadding;
        var content = FitNoticeContent(notice, bounds, side, padding, out visibleLength, out complete);
        if (content is null)
        {
            if (!allowReaderLink || bounds.Height < 100 || bounds.Width < 150) return null;
            content = NoticeReaderLink(notice);
        }
        return BuildNoticePlacement(notice, bounds, content, padding, side);
    }

    private InlineNoticePlacement BuildNoticePlacement(SchoolNotice notice, Rect bounds, StackPanel content,
        Thickness padding, bool side = false, bool actionOnly = false)
    {
        var button = new Button
        {
            Content = content, Padding = padding, Template = InlineNoticeTarget,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = side ? VerticalAlignment.Top : VerticalAlignment.Center,
            BorderThickness = new(0), Cursor = new(StandardCursorType.Hand), Command = _model!.OpenNoticeFromBoardCommand
        };
        AutomationProperties.SetAutomationId(button, "ReadInlineSchoolNotice");
        var region = new Border
        {
            Width = bounds.Width, Height = bounds.Height, BorderThickness = new(2, 0, 0, 0),
            Child = button, ClipToBounds = true
        };
        AutomationProperties.SetAutomationId(region, "InlineSchoolNotice");
        var placement = new InlineNoticePlacement(region, button, bounds, side, actionOnly);
        BindInlineNotice(placement, notice);
        return placement;
    }

    private static StackPanel NoticeReaderLink(SchoolNotice notice) => new()
    {
        Spacing = 4,
        Children =
        {
            Label(notice.Metadata, 12, notice.IsUrgent ? NoticeUrgent : Gold, FontWeight.SemiBold, 1),
            Label(notice.DisplayTitle, 21, HeadingInk, FontWeight.SemiBold, 2),
            Label("阅读全文 →", 13, Muted, FontWeight.Medium, 1)
        }
    };

    private static IEnumerable<(Rect Bounds, bool Side)> NoticeRegions(int count, double width, double height)
    {
        if ((count <= 3 && width >= 980) || (count <= 6 && width >= MultiSubjectSideNoticeWidth))
        {
            double noticeWidth = Math.Floor(Math.Clamp(width * .28, 300, 450));
            yield return (new(width - noticeWidth, 0, noticeWidth, height), true);
            if (noticeWidth > 300) yield return (new(width - 300, 0, 300, height), true);
        }
        if (height < 250 || width < 600) yield break;

        double topHeight = count <= 3 ? Math.Floor(Math.Min(108, height * .28)) : 84;
        yield return (new(0, 0, width, topHeight), false);
        if (topHeight > 68) yield return (new(0, 0, width, 68), false);
        double expanded = Math.Min(186, Math.Floor(height * .26));
        if (expanded >= topHeight + 22) yield return (new(0, 0, width, expanded), false);
    }

    private static IEnumerable<Rect> ActionNoticeRegions(double width, double height)
    {
        if (width < 480 || height < 280) yield break;
        double limit = Math.Min(124, Math.Floor(height * .28));
        if (limit < 52) yield break;
        foreach (double size in new[] { 52d, 68d, 86d, limit }.Select(size => Math.Min(size, limit)).Distinct())
            yield return new(0, 0, width, size);
    }

    private InlineNoticePlacement? MakeActionNoticePlacement(SchoolNotice notice, Rect bounds)
    {
        var content = FitActionNoticeContent(notice, bounds);
        return content is null ? null : BuildNoticePlacement(notice, bounds, content, NoticeDistancePadding, actionOnly: true);
    }

    private static StackPanel? FitActionNoticeContent(SchoolNotice notice, Rect bounds)
    {
        double width = bounds.Width - NoticeDistancePadding.Left - NoticeDistancePadding.Right - 2;
        double height = bounds.Height - NoticeDistancePadding.Top - NoticeDistancePadding.Bottom;
        var sentence = FirstNoticeSentence(notice, out _, out bool complete);
        if (sentence is null || width <= 0 || height <= 0) return null;

        var more = Label(complete ? "阅读全文 →" : "节选 · 阅读全文 →", 15, Muted, FontWeight.Medium, 1);
        var action = Label(sentence, 21, Ink, FontWeight.Normal);
        action.VerticalAlignment = more.VerticalAlignment = VerticalAlignment.Center;
        // The notice strip immediately above already presents the title and priority.
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16, Children = { action, more } };
        SetColumn(more, 1);
        var content = new StackPanel { Children = { row } };
        content.Measure(new Size(width, double.PositiveInfinity));
        return content.DesiredSize.Height <= height && new[] { more, action }.All(label =>
            label.TextLayout.TextLines.All(line => !line.HasCollapsed && !line.HasOverflowed)) ? content : null;
    }

    private static void BindInlineNotice(InlineNoticePlacement placement, SchoolNotice notice)
    {
        placement.Button.CommandParameter = notice;
        AutomationProperties.SetName(placement.Button, $"{notice.DisplayTitle}，阅读通知原文");
        placement.Region.Background = notice.IsUrgent ? NoticeUrgentSurface : NoticeSurface;
        placement.Region.BorderBrush = notice.IsUrgent ? NoticeUrgent : Gold;
    }

    private static string? FirstNoticeSentence(SchoolNotice notice, out int end, out bool complete)
    {
        string original = notice.Content.Trim().ReplaceLineEndings("\n");
        string source = FirstTextElements(original, NoticeMeasureLimit);
        end = LastNoticeSentenceEnd(source, source.Length, first: true);
        if (end == 0 && source == original) end = original.Length;
        complete = end == original.Length;
        return end == 0 ? null : source[..end].TrimEnd();
    }

    private static TextBlock NoticeHeading(SchoolNotice notice, bool side)
    {
        string metadata = string.Join(" · ", new[] { $"{notice.PriorityLabel}通知", notice.Scope, notice.Source }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        return Label(metadata, 12, notice.IsUrgent ? NoticeUrgent : Gold, FontWeight.SemiBold, side ? 2 : 1);
    }

    private InlineNoticePlacement? MakeCompactNotice(SchoolNotice notice, Rect bounds, out int length)
    {
        var content = FitCompactNotice(notice, bounds, out length);
        return content is null ? null : BuildNoticePlacement(notice, bounds, content, NoticeRowPadding) with { Compact = true };
    }

    private static StackPanel? FitCompactNotice(SchoolNotice notice, Rect bounds, out int length)
    {
        double width = bounds.Width - NoticeRowPadding.Left - NoticeRowPadding.Right - 2;
        double height = bounds.Height - NoticeRowPadding.Top - NoticeRowPadding.Bottom;
        var sentence = FirstNoticeSentence(notice, out length, out bool complete);
        if (sentence is null || !notice.IsUrgent) return null;
        var heading = NoticeHeading(notice, false);
        var action = Label(sentence, 18, Ink, FontWeight.Normal);
        var more = Label(complete ? "阅读全文 →" : "节选 · 阅读全文 →", 13, Muted, FontWeight.Medium, 1);
        heading.VerticalAlignment = more.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 12,
            Children = { heading, action, more } };
        SetColumn(action, 1);
        SetColumn(more, 2);
        var content = new StackPanel { Children = { row } };
        content.Measure(new Size(width, double.PositiveInfinity));
        return content.DesiredSize.Height <= height && content.DesiredSize.Width <= width &&
            new[] { heading, action, more }.All(label => label.TextLayout.TextLines is
                [{ HasCollapsed: false, HasOverflowed: false }]) ? content : null;
    }

    private static StackPanel? FitNoticeContent(SchoolNotice notice, Rect bounds, bool side, Thickness padding,
        out int visibleLength, out bool complete)
    {
        visibleLength = 0;
        complete = false;
        double width = bounds.Width - padding.Left - padding.Right - 2;
        double height = bounds.Height - padding.Top - padding.Bottom;
        if (width <= 0 || height <= 0) return null;
        var content = new StackPanel { Spacing = 4 };
        var heading = NoticeHeading(notice, side);
        var more = Label("节选 · 阅读全文 →", 13, Muted, FontWeight.Medium, 1);
        if (side)
        {
            content.Children.Add(heading);
            content.Children.Add(Label(notice.DisplayTitle, 23, HeadingInk, FontWeight.SemiBold, 2));
            content.Children.Add(more);
        }
        else
        {
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12, Children = { heading, more } };
            SetColumn(more, 1);
            content.Children.Add(row);
        }
        content.Measure(new Size(width, double.PositiveInfinity));
        if (heading.TextLayout.TextLines.Any(line => line.HasCollapsed || line.HasOverflowed)) return null;

        string original = notice.Content.Trim().ReplaceLineEndings("\n");
        if (side && (original.Length == 0 || original == notice.DisplayTitle.Trim()))
        {
            complete = true;
            more.Text = "查看通知 →";
            return content.DesiredSize.Height <= height ? content : null;
        }
        string source = FirstTextElements(original, NoticeMeasureLimit);
        double budget = height - content.DesiredSize.Height - content.Spacing;
        var body = Label(source, side ? 20 : 18, Ink, FontWeight.Normal);
        body.Measure(new Size(width, double.PositiveInfinity));
        int visibleEnd = 0;
        foreach (var line in body.TextLayout.TextLines)
        {
            budget -= line.Height;
            if (budget < 0 || line.HasOverflowed) break;
            visibleEnd = Math.Min(source.Length, line.FirstTextSourceIndex + line.Length - line.NewLineLength);
        }

        complete = source == original && visibleEnd >= original.Length;
        int end = complete ? original.Length : LastNoticeSentenceEnd(source, visibleEnd);
        if (end == 0) return null;
        visibleLength = end;

        body.Text = source[..end].TrimEnd();
        more.Text = complete ? "阅读全文 →" : "节选 · 阅读全文 →";
        content.Children.Insert(side ? content.Children.Count - 1 : content.Children.Count, body);
        content.Measure(new Size(width, double.PositiveInfinity));
        return content.DesiredSize.Height <= height ? content : null;
    }

    private static int LastNoticeSentenceEnd(string text, int limit, bool first = false)
    {
        int end = 0;
        var closers = new Stack<char>();
        for (int i = 0; i < limit; i++)
        {
            char value = text[i];
            char close = value switch
            {
                '“' => '”', '‘' => '’', '「' => '」', '『' => '』', '（' => '）', '(' => ')',
                '《' => '》', '【' => '】', _ => '\0'
            };
            if (close != '\0') closers.Push(close);
            else if (closers.TryPeek(out char expected) && value == expected) closers.Pop();

            bool paragraph = value == '\n' && i + 1 < text.Length && text[i + 1] == '\n';
            bool sentence = value is '。' or '！' or '？' or '!' or '?' ||
                value == '.' && i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]);
            if (!paragraph && !sentence) continue;

            int cutoff = i + 1;
            foreach (char closer in closers)
            {
                if (cutoff >= limit || text[cutoff] != closer) break;
                cutoff++;
            }
            if (cutoff - (i + 1) == closers.Count)
            {
                if (first) return cutoff;
                end = cutoff;
            }
        }
        return end;
    }

    private Layout ExpandCompactRows(Layout original, InlineNoticePlacement compact, double reserve)
    {
        double saved = original.Notice!.Bounds.Height - compact.Bounds.Height;
        double first = Math.Floor(saved / 2);
        return original with { Notice = compact, Cards = original.Cards.Select((slot, i) =>
        {
            var rect = slot.Bounds;
            bool top = i < CompactSixTemplate.RowSizes[0];
            var enlarged = slot with { Bounds = new Rect(rect.X, rect.Y - (top ? saved : saved - first),
                rect.Width, rect.Height + (top ? first : saved - first)) };
            if (!IsShortened(slot)) return enlarged;
            var spec = ((HomeworkCardButton)slot.Button).Spec;
            return FitPreviewInSlot(spec.Card, spec.Density, enlarged, reserve, compact: true);
        }).ToArray() };
    }

    private static int VisibleBodyLength(Layout page) => page.Cards
        .SelectMany(slot => HomeworkLabels(slot.Button))
        .Where(label => label.IsBody && label.Complete)
        .Sum(label => label.Text.TrimEnd('…').Length);

    private static bool RetainsHomework(Layout baseline, Layout candidate)
    {
        if (baseline.Cards.Count != candidate.Cards.Count) return false;
        return baseline.Cards.All(original =>
        {
            var before = original.Button;
            var after = candidate.Cards.FirstOrDefault(slot =>
                Equals(slot.Button.CommandParameter, before.CommandParameter));
            if (after.Button is null || (!IsShortened(original) && IsShortened(after))) return false;

            var previous = HomeworkLabels(before).ToLookup(label => label.IsBody);
            var next = HomeworkLabels(after.Button).ToLookup(label => label.IsBody);
            return previous[true].Count() <= next[true].Count() && previous[true].Zip(next[true]).All(pair =>
                       (!pair.First.Complete || pair.Second.Complete) &&
                       pair.Second.Text.StartsWith(pair.First.Text.TrimEnd('…'), StringComparison.Ordinal)) &&
                   previous[false].All(label => next[false].Any(candidateLabel =>
                       candidateLabel.Text == label.Text && (!label.Complete || candidateLabel.Complete)));
        });
    }

    private static IEnumerable<(string Text, bool IsBody, bool Complete, double FontSize)> HomeworkLabels(Control control)
    {
        if (control is TextBlock label)
        {
            string? text = label.Inlines is { Count: > 0 } inlines ? inlines.Text : label.Text;
            bool isBody = label.Classes.Contains("homework-paragraph");
            if (!string.IsNullOrWhiteSpace(text) && (isBody || text is not ("阅读全文 →" or "阅读全文 · 需带 →" or "预览 · 阅读全文 →")))
                yield return (text, isBody, label.TextLayout.TextLines.All(line => !line.HasCollapsed && !line.HasOverflowed), label.FontSize);
        }
        IEnumerable<Control> children = control switch
        {
            Panel panel => panel.Children,
            Decorator { Child: { } child } => [child],
            ContentControl { Content: Control content } => [content],
            _ => []
        };
        foreach (var child in children)
        foreach (var childLabel in HomeworkLabels(child))
            yield return childLabel;
    }

    private sealed record InlineNoticePlacement(Border Region, Button Button, Rect Bounds, bool IsSide, bool ActionOnly = false, bool Compact = false);
}
