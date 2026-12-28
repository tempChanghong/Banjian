using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard : Grid
{
    internal const double PagerWidth = 168;
    private Border? _pagerHost;
    private double PageBarHeight => _pagerHost is null ? 56 : 0;
    private const int DisclosureWidth = 16;
    private const int MeasurementLimit = 1600;
    private static FontFamily Sans => BoardTypography.Body;
    private static FontFamily Numbers => BoardTypography.Numbers;
    private static readonly IBrush Ink = Brush.Parse("#F6F0E3");
    private static readonly IBrush HeadingInk = Ink;
    private static readonly IBrush Muted = Brush.Parse("#C5C9BF");
    private static readonly IBrush Gold = Brush.Parse("#F2BD77");
    private static readonly IBrush Rule = Brush.Parse("#33E8DECC");
    private static readonly FuncControlTemplate<Button> InkTarget = new((button, _) => new ContentPresenter
    {
        Content = button.Content, Padding = button.Padding, Background = Brushes.Transparent,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = button.VerticalContentAlignment
    });
    private static readonly Density[] Densities = [new(22, 19, 8, 7), new(22, 18, 7, 5), new(20, 12, 6, 4), new(18, 9, 6, 3)];

    private readonly BoardInk _ink = new() { IsHitTestVisible = false };
    private readonly Canvas _surface = new() { ClipToBounds = true };
    private readonly TextBlock _pageStatus = new()
    {
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Ink,
        FontFamily = Numbers, FontSize = 16, FontWeight = BoardTypography.Heading, TextWrapping = TextWrapping.NoWrap,
        TextAlignment = TextAlignment.Center
    };
    private readonly Button _previous = PageButton(true, "PreviousBoardPage");
    private readonly Button _next = PageButton(false, "NextBoardPage");
    private readonly Border _pager;
    private BoardViewModel? _model;
    private bool _queued;
    private int _page;

    public AdaptiveHomeworkBoard()
    {
        RowDefinitions = new("*,Auto");
        AutomationProperties.SetAutomationId(_surface, "HomeworkCanvas");
        AutomationProperties.SetAutomationId(_pageStatus, "BoardPageStatus");
        _boardMotion = new MotionProgress(ApplyBoardMotion);
        _motionPlane.RenderTransform = _motionOffset;
        _motionPlane.Children.Add(_ink);
        _motionPlane.Children.Add(_surface);
        AutomationProperties.SetAutomationId(_readingMark, "BoardReadingMark");
        _motionPlane.Children.Add(_readingMark);
        var viewport = new Grid { ClipToBounds = true, Children = { _motionPlane } };
        AutomationProperties.SetAutomationId(_motionPlane, "HomeworkMotionPlane");
        AutomationProperties.SetAutomationId(viewport, "HomeworkMotionViewport");
        var pageControls = new Grid { ColumnDefinitions = new("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        SetColumn(_pageStatus, 1);
        SetColumn(_next, 2);
        pageControls.Children.Add(_previous);
        pageControls.Children.Add(_pageStatus);
        pageControls.Children.Add(_next);
        _pager = new Border
        {
            Width = PagerWidth, Height = 48, Classes = { "board-pager-group" },
            Child = pageControls, Margin = new(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };
        AutomationProperties.SetAutomationId(_pager, "HomeworkPager");
        SetRow(_pager, 1);
        Children.Add(viewport);
        Children.Add(_pager);
        _previous.Click += (_, _) => MovePage(-1);
        _next.Click += (_, _) => MovePage(1);
        _surface.AddHandler(GotFocusEvent, RememberReadingCard, RoutingStrategies.Bubble, handledEventsToo: true);
        _surface.AddHandler(Button.ClickEvent, RememberReadingCard, RoutingStrategies.Bubble, handledEventsToo: true);
        SizeChanged += (_, _) => QueueRefresh();
        PropertyChanged += (_, args) =>
        {
            if ((args.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled) ||
                (args.Property == IsVisibleProperty && !IsEffectivelyVisible))
                SettleBoardMotion();
        };
        DataContextChanged += (_, _) => SetModel(DataContext as BoardViewModel);
        AttachedToVisualTree += (_, _) =>
        {
            _motionWindow = TopLevel.GetTopLevel(this);
            if (_motionWindow is not null) _motionWindow.ScalingChanged += OnBoardScalingChanged;
            SetModel(DataContext as BoardViewModel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_motionWindow is not null) _motionWindow.ScalingChanged -= OnBoardScalingChanged;
            _motionWindow = null;
            SetModel(null);
        };
    }

    private void SetModel(BoardViewModel? model)
    {
        if (ReferenceEquals(model, _model)) return;
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelChanged;
            _model.BoardReadingModeChangedByUser -= QueueModeMotion;
        }
        _model = model;
        _otherMode = null;
        _readingScope = null;
        if (_model is not null)
        {
            _pager.HorizontalAlignment = _model!.DockAlignment;
            _model.PropertyChanged += OnModelChanged;
            _model.BoardReadingModeChangedByUser += QueueModeMotion;
        }
        QueueRefresh();
    }

    private void RememberReadingCard(object? sender, RoutedEventArgs args)
    {
        if (args.Source is Button { CommandParameter: BoardCard card })
        {
            _readingCardId = card.RecordId;
            _explicitReading = true;
        }
    }

    internal void RevealCard(string recordId)
    {
        if (!UseLeafFlow || _readingScope != _model?.ReadingScope || _lastReplayPages is not { Count: > 1 } pages) return;
        int index = pages.FindIndex(page => page.Cards.Any(slot =>
            slot.Button.CommandParameter is BoardCard card && card.RecordId == recordId));
        if (index < 0 || index == _page) return;
        _page = index;
        _readingCardId = recordId;
        _explicitReading = true;
        Refresh(BoardNavigation.None);
    }

    // Use the space measured between the two dock wings, independent of the current page number.
    internal void SetPagerHost(Border? host)
    {
        if (_pagerHost == host) return;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button;
        if (_pagerHost is null) Children.Remove(_pager);
        else _pagerHost.Child = null;
        _pagerHost = host;
        _pager.Margin = new Thickness(0, 0, 0, host is null ? 8 : 0);
        if (host is null) Children.Add(_pager);
        else host.Child = _pager;
        if (focus == _previous || focus == _next) focus.Focus();
        _lastReplayKey = null;
        _otherMode = null;
        QueueRefresh();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(BoardViewModel.DockLeft))
        {
            SettleBoardMotion();
            _pager.HorizontalAlignment = _model!.DockAlignment;
            return;
        }
        if ((_animateModeOnRefresh || IsBoardAnimating) && _readingScope != _model?.ReadingScope)
            SettleBoardMotion();
        if (UseLeafFlow && args.PropertyName == nameof(BoardViewModel.BoardDateText))
            QueueRefresh();
        if (args.PropertyName == nameof(BoardViewModel.Notices) && _model?.ShowSchoolNoticeBoard == true)
        {
            _otherMode = null;
            UpdateInlineNotice();
            return;
        }
        if (args.PropertyName == nameof(BoardViewModel.BoardEmptyText))
        {
            if (_model is { AllCards.Count: 0 }) QueueRefresh();
            return;
        }
        if (args.PropertyName is nameof(BoardViewModel.HomeworkHistoryAvailabilityVersion) or
            nameof(BoardViewModel.SchoolEditAvailabilityVersion))
        {
            _otherMode = null;
            _lastReplayKey = null;
            QueueRefresh();
            return;
        }
        if (args.PropertyName == nameof(BoardViewModel.BoardDistanceLargeActive) && _model?.BoardDistanceActive == true)
        {
            QueueRefresh();
            return;
        }
        if (args.PropertyName is nameof(BoardViewModel.AllCards) or nameof(BoardViewModel.BoardDistanceActive) or
            nameof(BoardViewModel.OnePageLayoutReplay))
        {
            if (!UseLeafFlow)
                _page = 0;
            QueueRefresh();
        }
    }

    private void QueueRefresh()
    {
        // A refresh between two taps on the same board should not restart the slide.
        if (_readingScope != _model?.ReadingScope) _lastPageTurn = null;
        SettleBoardMotion();
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _queued = false;
            Refresh(_animateModeOnRefresh ? BoardNavigation.Mode : BoardNavigation.None);
        }, DispatcherPriority.Background);
    }

    private void Refresh(BoardNavigation navigation)
    {
        SettleBoardMotion();
        double width = Bounds.Width, height = Bounds.Height;
        if (_model is null || width <= 0 || height <= 0) return;
        var cards = _model.AllCards;
        bool sameScope = _readingScope == _model.ReadingScope;
        var origin = sameScope && navigation == BoardNavigation.Mode && _explicitReading
            ? ReadingPosition(_readingCardId) : null;
        var pages = ReplayOrStandardPages(cards, width, height, out string? anchorId);
        _page = Math.Clamp(_page, 0, Math.Max(0, pages.Count - 1));
        if (UseLeafFlow && (anchorId is not null || cards.Count == 0))
        {
            if (anchorId != _readingCardId) _explicitReading = false;
            _readingCardId = anchorId;
        }
        bool animate = sameScope && (navigation switch
        {
            BoardNavigation.Previous or BoardNavigation.Next => _renderedPage != _page,
            BoardNavigation.Mode => _renderedPrimaryMode != _model.BoardPrimaryTabActive,
            _ => false
        });
        _renderedPage = _page;
        _renderedPrimaryMode = _model.BoardPrimaryTabActive;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button;
        var focusedCard = focused is not null && focused.GetVisualAncestors().Contains(_surface)
            ? focused.CommandParameter as BoardCard : null;
        _surface.Children.Clear();
        var layout = pages[_page];
        _ink.SetZones(layout.Notice is { } notice ? [.. layout.Cards, new(notice.Button, notice.Bounds)] : layout.Cards);
        _pager.IsVisible = pages.Count > 1;
        _previous.IsEnabled = _page > 0;
        _next.IsEnabled = _page + 1 < pages.Count;
        _pageStatus.Text = $"{_page + 1} / {pages.Count}";
        _pageStatus.FontSize = pages.Count >= 100 ? 13 : 16;
        AutomationProperties.SetName(_pageStatus, $"作业第 {_page + 1} 页，共 {pages.Count} 页");
        if (cards.Count == 0 && !_model.HideBoardEmptyHeadline && (layout.Notice is null || !_model.HasBoardForSelectedDate))
        {
            double statusTop = layout.Notice?.Bounds.Bottom ?? 0;
            var empty = new BoardEmptyState(_model.BoardEmptyText, _model.BoardDistanceActive && statusTop == 0)
                { Width = width, Height = height - statusTop };
            Canvas.SetTop(empty, statusTop);
            _surface.Children.Add(empty);
        }
        foreach (var item in layout.Cards)
        {
            item.Button.Width = item.Bounds.Width;
            item.Button.Height = item.Bounds.Height;
            if (item.TopInset > 0 && item.Button is HomeworkCardButton card)
            {
                var d = card.Spec.Density;
                card.Padding = new Thickness(d.Inset, d.Vertical + item.TopInset, d.Inset, d.Vertical);
            }
            var cardSurface = AttachCardActions(item.Button, item.TopInset);
            Canvas.SetLeft(cardSurface, item.Bounds.X);
            Canvas.SetTop(cardSurface, item.Bounds.Y);
            _surface.Children.Add(cardSurface);
        }
        if (layout.Notice is { } inline)
        {
            Canvas.SetLeft(inline.Region, inline.Bounds.X);
            Canvas.SetTop(inline.Region, inline.Bounds.Y);
            _surface.Children.Add(inline.Region);
        }
        RestoreInlineNoticeFocus(focused, layout.Notice);
        bool pagerLostFocusTarget = !_pager.IsVisible &&
            (ReferenceEquals(focused, _previous) || ReferenceEquals(focused, _next));
        if ((sameScope && focusedCard is not null) || pagerLostFocusTarget)
        {
            string? targetId = anchorId ?? focusedCard?.SubjectId;
            var visibleCards = _surface.GetVisualDescendants().OfType<Button>().Where(b => b.CommandParameter is BoardCard).ToArray();
            (visibleCards.FirstOrDefault(b => b.Command == focused?.Command && b.CommandParameter is BoardCard card && card.SubjectId == targetId) ??
                visibleCards.FirstOrDefault(b => b.CommandParameter is BoardCard card && card.SubjectId == targetId) ??
                visibleCards.FirstOrDefault())?.Focus();
        }
        else if (ReferenceEquals(focused, _next) && !_next.IsEnabled) _previous.Focus();
        else if (ReferenceEquals(focused, _previous) && !_previous.IsEnabled) _next.Focus();
        if (animate) StartBoardMotion(navigation, origin);
        NoticeLayoutChanged?.Invoke();
    }

    private List<Layout> StandardPages(IReadOnlyList<BoardCard> cards, double width, double height)
    {
        Layout? whole = Fit(cards, width, height);
        var pages = new List<Layout>();
        if (whole is not null) pages.Add(whole);
        else
        {
            double pageHeight = Math.Max(0, height - PageBarHeight);
            for (int start = 0; start < cards.Count;)
            {
                Layout? next = null;
                int count = Math.Min(8, cards.Count - start);
                while (count > 0 && (next = Fit(cards.Skip(start).Take(count).ToArray(), width, pageHeight)) is null)
                    count--;
                if (next is null)
                {
                    // The window can transiently report a near-zero height while it is being resized.
                    // Keep a direct route to the complete record even in that viewport.
                    var densities = _model!.BoardDistanceActive ? DistanceDensities : Densities;
                    var link = MakeCard(cards[start], densities[^1], preview: true, linkOnly: true);
                    next = new([new(link, new(0, 0, width, pageHeight))]);
                    count = 1;
                }
                pages.Add(next);
                start += count;
            }
        }

        return pages;
    }

    private Layout? Fit(IReadOnlyList<BoardCard> cards, double width, double height)
    {
        if (cards.Count == 0) return new([]);
        if (height < 64 || width < 120 || cards.Count > 8) return null;
        var oversized = cards.Where(card =>
            card.Body.Length + card.Optional.Length + card.Bring.Length + card.Submission.Length > MeasurementLimit ||
            card.Title.Length > 280).ToHashSet();
        var densities = _model!.BoardDistanceActive ? DistanceDensities : Densities;
        var previews = new HashSet<BoardCard>();
        if (oversized.Count == 0)
        {
            foreach (var density in densities)
            {
                var complete = Place(cards, density, previews, width, height);
                if (complete is not null) return complete;
            }
        }

        // Exhaust the readable sizes with just the oversized entries shortened before
        // reducing any neighboring assignment.
        if (oversized.Count > 0)
        {
            previews = new(oversized);
            foreach (var density in densities)
            {
                var reduced = Place(cards, density, previews, width, height);
                if (reduced is not null) return reduced;
            }
        }
        foreach (BoardCard card in cards.OrderByDescending(c => Math.Min(c.Body.Length, MeasurementLimit) + 25 * c.Body.Count(ch => ch == '\n')))
        {
            if (!previews.Add(card)) continue;
            var reduced = Place(cards, densities[2], previews, width, height);
            if (reduced is not null) return reduced;
        }
        return Place(cards, densities[^1], previews, width, height);
    }

    private Layout? Place(IReadOnlyList<BoardCard> cards, Density density, HashSet<BoardCard> previews,
        double width, double height, bool referenceOnly = false)
    {
        var placed = new List<Placement>(cards.Count);
        double rightEdge = Math.Floor(width);
        if (width >= 940 && cards.Count == 6 && cards.FirstOrDefault(c => c.IsFeatured) is { } lead &&
            cards.FirstOrDefault(c => c.SubjectId == "english") is { } english &&
            cards.FirstOrDefault(c => c.SubjectId == "history") is { } history)
        {
            var stack = cards.Where(c => c != lead && c != english && c != history)
                .OrderBy(c => c.SubjectId is "physics" ? 0 : c.SubjectId is "chinese" ? 1 : 2)
                .ToArray();
            return FitFeaturedSpread(lead, english, history, stack, density, previews, rightEdge, height, referenceOnly);
        }
        else
        {
            if (referenceOnly) return null;
            int columns = cards.Count > 1 && width >= 760 ? 2 : 1;
            var rows = new List<(Measured[] Items, double Height)>();
            for (int index = 0; index < cards.Count; index += columns)
            {
                var rowCards = cards.Skip(index).Take(columns).ToArray();
                double col = Math.Floor(rightEdge / rowCards.Length);
                var row = rowCards.Select(c => MeasureCard(c, density, previews.Contains(c), col)).ToArray();
                rows.Add((row, row.Max(item => item.Height)));
            }

            double contentHeight = rows.Sum(row => row.Height);
            if (contentHeight > height) return null;
            double y = 0;
            for (int j = 0; j < rows.Count; j++)
            {
                var row = rows[j];
                double rowHeight = j == rows.Count - 1 ? height - y
                    : Math.Floor(row.Height + (height - contentHeight) / rows.Count);
                double col = Math.Floor(rightEdge / row.Items.Length);
                for (int i = 0; i < row.Items.Length; i++)
                {
                    double x = i * col;
                    placed.Add(Put(row.Items[i], x, y, i == row.Items.Length - 1 ? rightEdge - x : col, rowHeight));
                }
                y += rowHeight;
            }
        }
        return new(placed);
    }

    // Keep the lead over a pair and a stack of three alongside it. Measure at the
    // proposed cuts: a line break or a deadline can cost more than the remaining space.
    private Layout? FitFeaturedSpread(BoardCard lead, BoardCard first, BoardCard second, BoardCard[] stack,
        Density density, HashSet<BoardCard> previews, double width, double height, bool referenceOnly)
    {
        Measured Read(BoardCard card, double room) => MeasureCard(card, density, previews.Contains(card), room);
        Layout? best = null;
        double bestGap = double.PositiveInfinity;
        bool adapt = referenceOnly && previews.Count == 0 && density.Body >= 22;
        ReadOnlySpan<double> shares = [.55, .50, .46, .60];
        foreach (double fraction in adapt ? shares : shares[..1])
        {
            double left = Math.Floor(width * fraction), right = width - left;
            var top = Read(lead, left);
            if (top.Height >= height) continue;
            var column = stack.Select(card => Read(card, right)).ToArray();
            double free = height - column.Sum(item => item.Height);
            if (free < 0) continue;

            // Try one alternate cut for the lower pair when the two texts wrap unevenly.
            double cut = Math.Floor(left * .54);
            var a = Read(first, cut);
            var b = Read(second, left - cut);
            if (adapt && Math.Abs(a.Height - b.Height) >= density.Body)
            {
                double pivot = Math.Floor(left * (a.Height > b.Height ? .58 : .48));
                var alternateA = Read(first, pivot);
                var alternateB = Read(second, left - pivot);
                if (Math.Max(alternateA.Height, alternateB.Height) < Math.Max(a.Height, b.Height))
                    (cut, a, b) = (pivot, alternateA, alternateB);
            }
            double bottom = Math.Max(a.Height, b.Height);
            double spare = height - top.Height - bottom;
            if (spare < 0) continue;

            // Equalize the largest empty tails without moving a divider past its content.
            double imbalance = Math.Abs(a.Height - b.Height);
            double split = top.Height + Math.Floor(Math.Min(spare, (spare + imbalance) / 2));
            double gap = Math.Max(free / 3, Math.Max(split - top.Height, height - split - Math.Min(a.Height, b.Height)));
            if (gap >= bestGap - 1) continue;
            double firstRow = column[0].Height + Math.Floor(free / 3);
            double lastRow = column[0].Height + column[1].Height + Math.Floor(2 * free / 3);
            var candidate = new Layout([
                Put(top, 0, 0, left, split),
                Put(a, 0, split, cut, height - split),
                Put(b, cut, split, left - cut, height - split),
                Put(column[0], left, 0, right, firstRow),
                Put(column[1], left, firstRow, right, lastRow - firstRow),
                Put(column[2], left, lastRow, right, height - lastRow)
            ], referenceOnly ? "reference-spread" : "current");
            // A narrow column is not an improvement if it strands the last word
            // or forces a deadline away from the title just to occupy the space.
            if (adapt)
                gap += density.Body * (CountShortSoftWraps(candidate) +
                    candidate.Cards.Count(s => s.Button is HomeworkCardButton { StackedDeadline: true }));
            if (gap >= bestGap - 1) continue;
            bestGap = gap;
            best = candidate;
            if (!adapt || gap <= density.Body) break;
        }
        return best;
    }

    private Measured MeasureCard(BoardCard card, Density density, bool preview, double width,
        double readingWidth = double.PositiveInfinity, int previewLines = 2, FittedPreview? fittedPreview = null)
    {
        var key = new MeasureKey(card, density, preview, width, readingWidth, previewLines);
        if (fittedPreview is null && _leafMeasures?.TryGetValue(key, out var cached) == true) return cached;
        double inset = density.Inset * 2;
        double contentWidth = Math.Max(20, width - inset - 4);
        var button = MakeCard(card, density, preview, linkOnly: preview && previewLines == 0,
            readingWidth: readingWidth, previewLines: previewLines, availableWidth: contentWidth,
            fittedPreview: fittedPreview);
        var content = (Control)button.Content!;
        content.Measure(new Size(contentWidth, double.PositiveInfinity));
        var result = new Measured(button, Math.Ceiling(content.DesiredSize.Height + density.Vertical * 2 + 4));
        if (fittedPreview is null) _leafMeasures?.Add(key, result);
        return result;
    }

    private Button MakeCard(BoardCard card, Density density, bool preview, bool linkOnly = false,
        double readingWidth = double.PositiveInfinity, int previewLines = 2, double availableWidth = double.PositiveInfinity,
        FittedPreview? fittedPreview = null)
    {
        var content = new StackPanel { Spacing = density.Gap, VerticalAlignment = VerticalAlignment.Top };
        if (double.IsFinite(readingWidth))
        {
            content.MaxWidth = readingWidth;
            content.HorizontalAlignment = HorizontalAlignment.Left;
            if (density.FillReadingColumn || _model!.ShowSchoolNoticeBoard)
            {
                double columnWidth = availableWidth;
                content.MinWidth = Math.Clamp(columnWidth, 0, readingWidth);
            }
        }
        double effectiveWidth = double.IsFinite(readingWidth) ? Math.Min(availableWidth, readingWidth) : availableWidth;
        bool partialDetails = density.ShortOptional || density.Remaining > 0;
        bool excerpt = preview || linkOnly || partialDetails;
        bool canEdit = !linkOnly && _model!.CanEditBoardCard(card);
        bool opensEditor = canEdit && fittedPreview is not { ShowTitle: false, Body.Length: 0 };
        var tools = new CardActions(canEdit, _model!.CanOpenHomeworkHistory(card),
            opensEditor && (excerpt || _model.ShowSchoolNoticeBoard), density.Inset);
        bool separateActions = tools.Width > 0 && effectiveWidth < tools.Width + 78;
        double inlineActionsWidth = separateActions ? 0 : tools.Width;
        // A short preview can keep both its heading and reading link beside the actions.
        if (inlineActionsWidth > 0 && (linkOnly || fittedPreview is { ShowTitle: false, Body.Length: 0 }))
        {
            content.Margin = new Thickness(0, 0, inlineActionsWidth, 0);
            content.MinWidth = Math.Max(0, content.MinWidth - inlineActionsWidth);
            content.MinHeight = Math.Max(0, CardActionSize - density.Vertical);
            effectiveWidth -= inlineActionsWidth;
            inlineActionsWidth = 0;
        }
        // The next row must clear the entire touch target, including its transparent edges.
        double HeaderMinimum(double spacing) => Math.Max(0, CardActionSize - density.Vertical - spacing);
        double inlineActionsHeight = HeaderMinimum(density.Gap);
        // Recover space only in the dense presets that would otherwise drop complete assignments.
        bool compactActions = inlineActionsWidth > 0 && density.Body <= 20 && density.Gap <= 3;

        if (separateActions) content.Children.Add(new Border { Height = inlineActionsHeight });

        bool continued = density.Entry > 1;
        bool numberedFollow = continued && density.Numbered;
        string caption = !continued ? card.Subject : numberedFollow || density.Across ? "" :
            card.Group.Length > 0 ? card.Group : $"第 {density.Entry} 项";
        int number = _model!.PublicationNumber(card);
        bool showNumber = number > 0 && !density.Numbered;
        if (showNumber) caption += $" · 第 {number} 条";
        var heading = Label(caption, density.Body * (continued && !density.Across ? .8 : 1.04),
            continued ? Brush.Parse("#B2DBED") : HeadingInk, FontWeight.SemiBold);
        heading.TextWrapping = TextWrapping.Wrap;
        heading.MaxWidth = Math.Max(28, effectiveWidth - inlineActionsWidth - 12);

        var head = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
        head.Children.Add(heading);
        if (density.Across) head.MinHeight = heading.LineHeight;
        if (!continued && effectiveWidth - inlineActionsWidth >= 210 &&
            card.Subject.Length <= 4 && (caption.Length + 1.6) * density.Body <= effectiveWidth - inlineActionsWidth)
        {
            // Only build the drawing for a layout that reaches the screen.
            var icon = new Border { Width = density.Body * 1.1, IsHitTestVisible = false };
            icon.AttachedToVisualTree += (_, _) => icon.Child ??= SubjectSketch.Create(card.Subject, density.Body);
            SetColumn(heading, 1);
            head.Children.Add(icon);
        }

        // In a tight row, use spare heading width for the group before sacrificing body lines.
        bool inlineGroup = false;
        bool compactGroup = compactActions && !continued && !density.Across;
        if ((density.InlineGroup || compactGroup) && card.Group.Length is > 0 and <= 10)
        {
            var target = Label(card.Group, density.Body * .76, Brush.Parse("#B2DBED"), FontWeight.SemiBold);
            head.Measure(Size.Infinity);
            target.Measure(Size.Infinity);
            if (head.DesiredSize.Width + head.ColumnSpacing + target.DesiredSize.Width <= effectiveWidth - inlineActionsWidth)
            {
                inlineGroup = true;
                int column = GetColumn(heading) + 1;
                if (column == 2)
                {
                    head.ColumnDefinitions[1].Width = GridLength.Auto;
                    head.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                }
                target.VerticalAlignment = VerticalAlignment.Center;
                SetColumn(target, column);
                head.Children.Add(target);
            }
        }

        bool stackedDeadline = false;
        // Shared dates go in the upper right: the right-hand header across, the first header in a stack.
        if (card.HasDeadline && (!density.CommonDeadline || density.Across == continued) &&
            (!linkOnly || density.MetadataFloor > 0))
        {
            var deadlineValue = Label(card.BoardDeadline, Math.Max(density.MetadataFloor, density.Body * .62), Brush.Parse("#DEDFD5"), FontWeight.Bold);
            deadlineValue.FontFamily = Numbers;
            deadlineValue.TextWrapping = TextWrapping.NoWrap;

            var deadline = new StackPanel
            {
                Classes = { "board-deadline" },
                Orientation = Orientation.Horizontal, Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (density.Numbered)
                deadline.Children.Add(Label($"第{density.Entry}条", Math.Max(12, density.Body * .53), Muted, FontWeight.Medium));
            deadline.Children.Add(new ClassroomIcon
            {
                Data = ClassroomIcon.Clock, Foreground = deadlineValue.Foreground,
                Width = Math.Max(16, deadlineValue.FontSize), Height = Math.Max(16, deadlineValue.FontSize),
                VerticalAlignment = VerticalAlignment.Center
            });
            deadline.Children.Add(deadlineValue);

            // Keep the scope with the time even when the two groups occupy separate columns.
            if (density.CommonDeadline)
                deadline.Children.Insert(0, Label("共同", Math.Max(12, density.Body * .53), Muted, FontWeight.Medium));
            else if ((density.Across || density.Entry == 1) && !inlineGroup && card.Group.Length > 0)
            {
                deadline.Measure(Size.Infinity);
                var scope = Label(card.Group, Math.Max(12, density.Body * .53), Muted, FontWeight.Medium);
                scope.MaxWidth = Math.Max(28, effectiveWidth - deadline.DesiredSize.Width - deadline.Spacing);
                deadline.Children.Insert(0, scope);
            }
            // Test the actual caption, sketch and date before taking a line away from the body.
            head.Measure(Size.Infinity);
            deadline.Measure(Size.Infinity);
            if (head.DesiredSize.Width + deadline.DesiredSize.Width + 14 > effectiveWidth - inlineActionsWidth)
            {
                stackedDeadline = true;
                var stackedHeader = new StackPanel { Spacing = 4 };
                stackedHeader.Children.Add(ReserveCardActions(head, inlineActionsWidth, HeaderMinimum(stackedHeader.Spacing)));
                stackedHeader.Children.Add(deadline);
                content.Children.Add(stackedHeader);
            }
            else
            {
                var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
                if (density.Across && density.HeaderHeight > 0)
                    deadline.VerticalAlignment = VerticalAlignment.Bottom;
                header.Children.Add(head);
                SetColumn(deadline, 1);
                header.Children.Add(deadline);
                content.Children.Add(ReserveCardActions(header, inlineActionsWidth, inlineActionsHeight));
            }
        }
        else if (!numberedFollow || inlineActionsWidth > 0)
            content.Children.Add(ReserveCardActions(numberedFollow ? null : head, inlineActionsWidth, inlineActionsHeight));

        if (density.HeaderHeight > 0)
            content.Children[0].MinHeight = density.HeaderHeight;

        if ((!continued || density.Across) && !inlineGroup && !string.IsNullOrWhiteSpace(card.Group))
        {
            var group = Label(card.Group, Math.Max(14, density.Body * .74), Brush.Parse("#B2DBED"),
                FontWeight.SemiBold, preview || linkOnly ? 1 : 0);
            ToolTip.SetTip(group, card.Group);
            content.Children.Add(group);
        }

        if (card.ConflictingHomework && (!density.SharedConflict || !continued))
        {
            var warning = Label(preview ? "安排有冲突，请核对" : "同时收到作业和「无作业」通知，请核对",
                Math.Max(14, density.Body * .82), Brush.Parse("#FFAE91"), FontWeight.SemiBold);
            warning.Classes.Add("homework-conflict");
            content.Children.Add(warning);
        }

        var details = content;
        if (density.Numbered)
        {
            var row = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = density.Body * .23 };
            var index = Label($"{density.Entry}.", density.Body * .78, Brush.Parse("#DEB77F"), FontWeight.Bold);
            index.FontFamily = Numbers;
            index.Margin = new(0, density.Body * .16, 0, 0);
            index.Classes.Add("publication-index");
            row.Children.Add(index);
            details = new StackPanel { Spacing = density.Gap };
            SetColumn(details, 1);
            row.Children.Add(details);
            content.Children.Add(row);
        }

        if (fittedPreview?.Carry == PreviewCarry.Items)
            AddCarry(details, card, density, preview: true);

        if (!linkOnly)
        {
            bool titleOnly = string.IsNullOrWhiteSpace(card.Body);
            if (fittedPreview?.ShowTitle != false && !string.IsNullOrWhiteSpace(card.Title))
                details.Children.Add(Label(preview ? FirstTextElements(card.Title, 110) : card.Title,
                    titleOnly ? density.Body : density.Body - 2, titleOnly ? Ink : Muted,
                    FontWeight.Medium, fittedPreview is not null ? 1 : preview ? previewLines : 0));
            string body = fittedPreview?.Body ?? card.Body;
            if (density.Questions > 0)
                details.Children.Add(QuestionColumns(body, density));
            else if (!card.NoHomework && !string.IsNullOrWhiteSpace(body))
            {
                double bodySize = density.Body;
                string[] paragraphs = preview && fittedPreview is null ? [FirstTextElements(body, 180)] : body.Split("\n\n");
                foreach (string paragraph in paragraphs)
                {
                    var text = Label(paragraph, bodySize, Ink, FontWeight.Normal, preview && fittedPreview is null ? previewLines : 0);
                    if (compactActions && !preview)
                        text.LineHeight = Math.Ceiling(bodySize * 1.25);
                    else if (density.Spanning)
                        text.LineHeight = Math.Ceiling(bodySize * 1.30);
                    text.Classes.Add("homework-paragraph");
                    if (density.Across && paragraph.Length <= 60 && !paragraph.Contains('\n'))
                        BalanceShortLines(text, effectiveWidth);
                    details.Children.Add(text);
                }
            }
            if (!preview)
            {
                bool paired = density.Questions > 0 && !string.IsNullOrWhiteSpace(card.Correction) && !string.IsNullOrWhiteSpace(card.Optional);
                var notes = paired ? new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = density.Body } : null;
                Panel fields = notes ?? (Panel)details;
                AddField(fields, "更正", card.Correction, density, Brush.Parse("#FFAE91"));
                AddField(fields, density.ShortOptional ? "选做节选" : "选做",
                    density.ShortOptional ? FirstTextElements(card.Optional, 60) : card.Optional, density, Gold);
                if (notes is not null)
                {
                    SetColumn(notes.Children[1], 1);
                    details.Children.Add(notes);
                }
                AddCarry(details, card, density, preview: false);
                AddField(details, "提交", card.Submission, density, Brush.Parse("#B2DBED"));
            }
        }
        bool hasBody = details.Children.LastOrDefault() is TextBlock last && last.Classes.Contains("homework-paragraph");
        if (tools.ShowReader && excerpt)
        {
            // Do not leave a reader chevron inside the edit target.
            string? hint = density.Remaining > 0 ? $"另有 {density.Remaining} 题" :
                density.ShortOptional ? "选做节选" :
                fittedPreview is not null ? HiddenFieldsLink(card, fittedPreview)?.TrimEnd(' ', '›') : null;
            if (hint is not null)
                details.Children.Add(Label(hint, Math.Max(13, density.Body * .68), Muted, FontWeight.Medium));
        }
        else if (partialDetails)
            details.Children.Add(Label(density.Remaining > 0 ? $"另有 {density.Remaining} 题 ›" : "全文 ›",
                Math.Max(15, density.Body * .76), Gold, FontWeight.SemiBold));
        else if (fittedPreview is not null)
        {
            double size = Math.Max(13, density.Body * .68);
            string? link = HiddenFieldsLink(card, fittedPreview);
            // If no text fits, use the link row for a hint. Keep hidden-field reminders intact.
            if (showNumber && !fittedPreview.ShowTitle && fittedPreview.Body.Length == 0 &&
                link is null && effectiveWidth >= size * 13)
            {
                var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
                string hint = string.IsNullOrWhiteSpace(card.Title) ? card.Body : card.Title;
                row.Children.Add(Label(FirstTextElements(hint, 80).ReplaceLineEndings(" "), size, Muted, FontWeight.Medium, 1));
                var read = Label("全文 ›", size, Gold, FontWeight.Medium);
                SetColumn(read, 1);
                row.Children.Add(read);
                details.Children.Add(row);
            }
            else if (link is not null || !hasBody)
                details.Children.Add(Label(link ?? "全文 ›", size, Muted, FontWeight.Medium));
            else AddDisclosure(details);
        }
        else if (preview || linkOnly)
        {
            if (hasBody) AddDisclosure(details);
            else details.Children.Add(Label("全文 ›", 14, Gold, FontWeight.Medium));
        }
        // Align the independent touch targets with the first title line. Compact headers
        // must still clear the following row (including a wrapped deadline).
        double actionTop = 0;
        if (inlineActionsWidth > 0 && !numberedFollow)
        {
            double center = density.Vertical + heading.LineHeight / 2;
            double nextRow = density.Vertical + heading.LineHeight + (stackedDeadline ? 4 : density.Gap);
            actionTop = Math.Max(0, Math.Min(center - CardActionSize / 2, nextRow - CardActionSize));
        }
        var button = new HomeworkCardButton(tools, excerpt)
        {
            Spec = new(card, density, preview, linkOnly, readingWidth, previewLines, availableWidth, fittedPreview),
            ActionTop = actionTop,
            StackedDeadline = stackedDeadline,
            Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new(density.Inset, density.Vertical),
            Command = opensEditor ? _model!.OpenCardCommand : _model!.OpenDetailCommand,
            CommandParameter = card, Cursor = new(StandardCursorType.Hand),
            Template = InkTarget, Background = Brushes.Transparent, BorderThickness = new(0)
        };
        string accessibleLabel = card.Subject + (card.Group.Length == 0 ? "" : $"，{card.Group}");
        if (card.HasDeadline) accessibleLabel += $"，截止 {card.Deadline}";
        if (!string.IsNullOrWhiteSpace(card.Bring)) accessibleLabel += $"，{card.BringLabel} {card.Bring}";
        if (number > 0) accessibleLabel += $"，第 {number} 条";
        if (card.ConflictingHomework) accessibleLabel += "，安排有冲突，请核对";
        if (density.ShortOptional) accessibleLabel += "，选做节选";
        if (density.Remaining > 0) accessibleLabel += $"，另有 {density.Remaining} 题";
        if (opensEditor && preview) accessibleLabel += "，预览";
        string readAction = partialDetails ? "阅读全文" :
            excerpt ? "预览，阅读全文" : "打开全文";
        AutomationProperties.SetName(button, opensEditor ? $"修改作业，{accessibleLabel}" : $"{accessibleLabel}，{readAction}");
        return button;
    }

    private static TextBlock Label(string text, double size, IBrush ink, FontWeight weight, int lines = 0) => new()
    {
        Text = text, FontFamily = Sans, FontSize = size, Foreground = ink, FontWeight = BoardTypography.TextWeight(weight),
        LineHeight = Math.Ceiling(size * 1.34), TextWrapping = TextWrapping.Wrap, MaxLines = lines,
        TextTrimming = lines == 0 ? TextTrimming.None : TextTrimming.CharacterEllipsis
    };

    // Balance short group assignments without inserting breaks or sacrificing a line of space.
    private static void BalanceShortLines(TextBlock text, double width)
    {
        text.Measure(new Size(width, double.PositiveInfinity));
        if (text.TextLayout.TextLines is not [var first, var last] || last.Width > first.Width * .65) return;
        double target = Math.Ceiling((first.Width + last.Width) / 2 + text.FontSize * .75);
        if (target >= width) return;
        text.Measure(new Size(target, double.PositiveInfinity));
        if (text.TextLayout.TextLines.Count == 2)
        {
            text.MaxWidth = target;
            text.HorizontalAlignment = HorizontalAlignment.Left;
        }
    }

    private static string FirstTextElements(string text, int maximum)
    {
        if (text.Length <= maximum) return text;
        var iterator = StringInfo.GetTextElementEnumerator(text);
        for (int i = 0; i <= maximum && iterator.MoveNext(); i++)
            if (i == maximum) return text[..iterator.ElementIndex].TrimEnd() + "…";
        return text;
    }

    private static void AddDisclosure(StackPanel details)
    {
        // The whole card opens the reader. This mark has no separate focus or touch target.
        var body = details.Children[^1];
        details.Children.RemoveAt(details.Children.Count - 1);
        var mark = new ClassroomIcon
        {
            Data = ClassroomIcon.Next, Foreground = Gold, Width = DisclosureWidth, Height = DisclosureWidth,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3)
        };
        AutomationProperties.SetAutomationId(mark, "HomeworkDisclosure");
        SetColumn(mark, 1);
        details.Children.Add(new Grid { ColumnDefinitions = new("*,Auto"), Children = { body, mark } });
    }

    private static void AddCarry(Panel content, BoardCard card, Density density, bool preview)
    {
        if (string.IsNullOrWhiteSpace(card.Bring)) return;
        double size = Math.Max(density.MetadataFloor, density.Body * .76);
        double side = Math.Max(16, size);
        var icon = new ClassroomIcon
        {
            Data = ClassroomIcon.Backpack, Width = side, Height = side, Foreground = Brush.Parse("#B4D8C5"),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, Math.Max(0, (size * 1.34 - side) / 2), 0, 0)
        };
        var text = Label(card.BoardBring, size, Brush.Parse("#E1E1D6"), FontWeight.Normal, preview ? 1 : 0);
        if (preview) text.Classes.Add("preview-carry");
        SetColumn(text, 1);
        content.Children.Add(new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 5, Children = { icon, text } });
    }

    private static void AddField(Panel content, string label, string value, Density density, IBrush accent)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var text = Label("", Math.Max(density.MetadataFloor, density.Body * .76), Brush.Parse("#E1E1D6"), FontWeight.Normal);
        text.Inlines!.Add(new Avalonia.Controls.Documents.Run
        {
            Text = label + "  ", Foreground = accent, FontWeight = BoardTypography.Emphasis
        });
        text.Inlines.Add(new Avalonia.Controls.Documents.Run { Text = value });
        content.Children.Add(text);
    }

    private static Button PageButton(bool previous, string id)
    {
        string name = previous ? "上一页作业" : "下一页作业";
        var icon = new ClassroomIcon
        {
            Data = previous ? ClassroomIcon.PreviousPage : ClassroomIcon.NextPage,
            Width = 24, Height = 24
        };
        var button = new Button
        {
            Content = icon, Width = 48, Height = 46, Padding = new(0),
            VerticalAlignment = VerticalAlignment.Center,
            Classes = { "classroom-action", "board-pager-button" }
        };
        icon.Bind(ClassroomIcon.ForegroundProperty, button.GetObservable(Button.ForegroundProperty));
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    private static Placement Put(Measured item, double x, double y, double width, double height) =>
        new(item.Button, new Rect(x, y, width, height));

    private sealed class BoardInk : Control
    {
        private static readonly IPen Lines = new Pen(Rule, .67);
        private IReadOnlyList<Placement> _zones = [];

        public void SetZones(IReadOnlyList<Placement> zones)
        {
            _zones = zones;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var page = new Rect(Bounds.Size);
            if (page.Width < 2 || page.Height < 2) return;
            foreach (var item in _zones)
            {
                Rect zone = item.Bounds;
                if (!item.JoinRight && zone.Right < page.Width - 1)
                    context.DrawLine(Lines, new(zone.Right, zone.Y), new(zone.Right, zone.Bottom));
                if (!item.JoinBelow && zone.Bottom < page.Height - 1)
                    context.DrawLine(Lines, new(zone.X, zone.Bottom), new(zone.Right, zone.Bottom));
            }
        }
    }

    private readonly record struct Density(double Body, double Inset, double Vertical, double Gap, double MetadataFloor = 0,
        bool FillReadingColumn = false, int Entry = 0, int Questions = 0, int Remaining = 0, bool ShortOptional = false,
        bool InlineGroup = false, bool SingleColumn = false, bool Across = false, bool Numbered = false, bool SharedConflict = false,
        bool CommonDeadline = false, double HeaderHeight = 0, bool Spanning = false);
    private readonly record struct Measured(Button Button, double Height);
    private readonly record struct Placement(Button Button, Rect Bounds, bool JoinBelow = false, bool JoinRight = false, double TopInset = 0);
    private sealed record Layout(IReadOnlyList<Placement> Cards, string Template = "current",
        InlineNoticePlacement? Notice = null, SpanPlan? Span = null);
}
