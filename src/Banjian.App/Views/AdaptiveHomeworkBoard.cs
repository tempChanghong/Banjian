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
    private const double PageBarHeight = 50;
    private const int MeasurementLimit = 1600;
    private static readonly FontFamily Sans = new("MiSans Normal, Microsoft YaHei UI, Noto Sans CJK SC, sans-serif");
    private static readonly FontFamily Numbers = new("Century Gothic, MiSans Normal, Microsoft YaHei UI");
    private static readonly IBrush Ink = Brush.Parse("#F4EFE5");
    private static readonly IBrush HeadingInk = Brush.Parse("#F5EFE4");
    private static readonly IBrush Muted = Brush.Parse("#C5C9BF");
    private static readonly IBrush Gold = Brush.Parse("#F2BD77");
    private static readonly IBrush Rule = Brush.Parse("#33E8DECC");
    private static readonly IBrush Rail = Brush.Parse("#C89377");
    private static readonly FuncControlTemplate<Button> InkTarget = new((button, _) => new ContentPresenter
    {
        Content = button.Content, Padding = button.Padding, Background = Brushes.Transparent,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = button.VerticalContentAlignment
    });
    private static readonly Density[] Densities = [new(22, 19, 8, 7), new(22, 18, 7, 5), new(20, 12, 6, 4), new(18, 9, 6, 3)];

    private readonly BoardInk _ink = new() { IsHitTestVisible = false };
    private readonly Canvas _surface = new() { ClipToBounds = true };
    private readonly TextBlock _overflowHint = new()
    {
        VerticalAlignment = VerticalAlignment.Center, Foreground = Muted,
        FontFamily = Sans, FontSize = 13, IsVisible = false
    };
    private readonly TextBlock _pageStatus = new()
    {
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Ink,
        FontFamily = Sans, FontSize = 14, FontWeight = FontWeight.SemiBold, MinWidth = 96, Margin = new(8, 0),
        TextAlignment = TextAlignment.Center
    };
    private readonly Button _previous = PageButton(true, "PreviousBoardPage");
    private readonly Button _next = PageButton(false, "NextBoardPage");
    private readonly Border _pager;
    private readonly StackPanel _pagerRow;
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
        var viewport = new Grid { ClipToBounds = true, Children = { _motionPlane } };
        AutomationProperties.SetAutomationId(_motionPlane, "HomeworkMotionPlane");
        AutomationProperties.SetAutomationId(viewport, "HomeworkMotionViewport");
        var pageControls = new Grid { ColumnDefinitions = new("48,Auto,48"), VerticalAlignment = VerticalAlignment.Center };
        SetColumn(_pageStatus, 1);
        SetColumn(_next, 2);
        pageControls.Children.Add(_previous);
        pageControls.Children.Add(_pageStatus);
        pageControls.Children.Add(_next);
        var pagerGroup = new Border
        {
            Classes = { "board-pager-group" },
            VerticalAlignment = VerticalAlignment.Center,
            Child = pageControls
        };
        _pagerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center,
            Children = { _overflowHint, pagerGroup }
        };
        _pager = new Border
        {
            Height = PageBarHeight, Child = _pagerRow,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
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
            if (args.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled)
                SettleBoardMotion();
        };
        DataContextChanged += (_, _) => SetModel(DataContext as BoardViewModel);
        AttachedToVisualTree += (_, _) =>
        {
            _motionWindow = TopLevel.GetTopLevel(this) as MainWindow;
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
        _readingScope = null;
        if (_model is not null)
        {
            AlignPager();
            _model.PropertyChanged += OnModelChanged;
            _model.BoardReadingModeChangedByUser += QueueModeMotion;
        }
        QueueRefresh();
    }

    private void RememberReadingCard(object? sender, RoutedEventArgs args)
    {
        if (args.Source is Button { CommandParameter: BoardCard card }) _readingCardId = card.SubjectId;
    }

    private void AlignPager()
    {
        if (_model is null) return;
        _pager.HorizontalAlignment = _model.DockAlignment;
        // Keep the two arrows in reading order, with the caption towards the centre.
        int caption = _model.DockLeft ? 1 : 0;
        if (_pagerRow.Children[caption] != _overflowHint)
            _pagerRow.Children.Move(1 - caption, caption);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(BoardViewModel.DockLeft))
        {
            AlignPager();
            return;
        }
        if ((_animateModeOnRefresh || IsBoardAnimating) && _readingScope != _model?.ReadingScope)
            SettleBoardMotion();
        if (UseLeafFlow && args.PropertyName == nameof(BoardViewModel.BoardDateText))
            QueueRefresh();
        if (args.PropertyName == nameof(BoardViewModel.Notices) && _model?.ShowSchoolNoticeBoard == true)
        {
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
        _lastPageTurn = null;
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
        var pages = ReplayOrStandardPages(cards, width, height, out string? anchorId);
        _page = Math.Clamp(_page, 0, Math.Max(0, pages.Count - 1));
        if (UseLeafFlow && (anchorId is not null || cards.Count == 0)) _readingCardId = anchorId;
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
        _model.UpdateBoardExcerpts(layout.Cards.Count(item => item.Button is HomeworkCardButton { IsExcerpt: true }));
        _pager.IsVisible = pages.Count > 1;
        _previous.IsEnabled = _page > 0;
        _next.IsEnabled = _page + 1 < pages.Count;
        _pageStatus.Text = $"作业 {_page + 1} / {pages.Count}";
        bool onePageOverflow = _onePageOutcome == "overflow-pages";
        _overflowHint.Text = onePageOverflow ? "一页放不下 · 手动续页" : "手动续页";
        _overflowHint.IsVisible = pages.Count > 1 && (onePageOverflow || _model.BoardDistanceActive);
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
            var cardSurface = AttachCardActions(item.Button);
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
        if (animate) StartBoardMotion(navigation);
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
            double left = Math.Floor(rightEdge * .55);
            double right = rightEdge - left;
            double half = Math.Floor(left * .54);
            var leadItem = MeasureCard(lead, density, previews.Contains(lead), left, featureRail: true);
            var first = MeasureCard(english, density, previews.Contains(english), half);
            var second = MeasureCard(history, density, previews.Contains(history), left - half);
            var other = cards.Where(c => c != lead && c != english && c != history)
                .OrderBy(c => c.SubjectId is "physics" ? 0 : c.SubjectId is "chinese" ? 1 : 2)
                .Select(c => MeasureCard(c, density, previews.Contains(c), right)).ToArray();
            double leftHeight = leadItem.Height + Math.Max(first.Height, second.Height);
            double rightHeight = other.Sum(c => c.Height);
            if (Math.Max(leftHeight, rightHeight) > height) return null;

            double leadHeight = Math.Floor(Math.Clamp(height * .651, leadItem.Height,
                height - Math.Max(first.Height, second.Height)));
            placed.Add(Put(leadItem, 0, 0, left, leadHeight));
            placed.Add(Put(first, 0, leadHeight, half, height - leadHeight));
            placed.Add(Put(second, half, leadHeight, left - half, height - leadHeight));
            double physicsHeight = Math.Clamp(height * .443, other[0].Height, height - other[1].Height - other[2].Height);
            double chineseHeight = Math.Clamp(height * .245, other[1].Height, height - physicsHeight - other[2].Height);
            double[] rowHeights = [Math.Floor(physicsHeight), Math.Floor(chineseHeight)];
            double y = 0;
            for (int i = 0; i < other.Length; i++)
            {
                var item = other[i];
                double itemHeight = i == other.Length - 1
                    ? height - y : rowHeights[i];
                placed.Add(Put(item, left, y, right, itemHeight));
                y += itemHeight;
            }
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
                var row = rowCards.Select(c => MeasureCard(c, density, previews.Contains(c), col,
                    featureRail: cards.Count == 1 && c.IsFeatured && width >= 690)).ToArray();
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
        return new(placed, referenceOnly ? "reference-spread" : "current");
    }

    private Measured MeasureCard(BoardCard card, Density density, bool preview, double width, bool featureRail = false,
        double readingWidth = double.PositiveInfinity, int previewLines = 2, FittedPreview? fittedPreview = null)
    {
        var key = new MeasureKey(card, density, preview, width, featureRail, readingWidth, previewLines);
        if (fittedPreview is null && _leafMeasures?.TryGetValue(key, out var cached) == true) return cached;
        double inset = featureRail ? 0 : density.Inset * 2;
        double contentWidth = Math.Max(20, width - inset - 4);
        var button = MakeCard(card, density, preview, linkOnly: preview && previewLines == 0,
            featureRail: featureRail, readingWidth: readingWidth, previewLines: previewLines, availableWidth: contentWidth,
            fittedPreview: fittedPreview);
        var content = (Control)button.Content!;
        content.Measure(new Size(contentWidth, double.PositiveInfinity));
        var result = new Measured(button, Math.Ceiling(content.DesiredSize.Height + (featureRail ? 0 : density.Vertical * 2) + 4));
        if (fittedPreview is null) _leafMeasures?.Add(key, result);
        return result;
    }

    private Button MakeCard(BoardCard card, Density density, bool preview, bool linkOnly = false, bool featureRail = false,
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
                double columnWidth = featureRail ? availableWidth - 50 - density.Inset * 2 : availableWidth;
                content.MinWidth = Math.Clamp(columnWidth, 0, readingWidth);
            }
        }
        double effectiveWidth = double.IsFinite(readingWidth) ? Math.Min(availableWidth, readingWidth) : availableWidth;
        if (featureRail) effectiveWidth -= 50 + density.Inset * 2;
        var tools = new CardActions(!linkOnly && _model!.CanEditBoardCard(card), _model!.CanOpenHomeworkHistory(card),
            density.Inset);
        bool separateActions = tools.Width > 0 && effectiveWidth < tools.Width + 78;
        double inlineActionsWidth = separateActions ? 0 : tools.Width;
        // The quiet glyph occupies the middle of its touch target. Reserve its visible ink
        // above the first body line, or the whole target when the controls need their own row.
        double inlineActionsHeight = Math.Max(0, 34 - density.Vertical - density.Gap);
        bool narrowHeader = (!featureRail && effectiveWidth < 260) || effectiveWidth - inlineActionsWidth < 174;

        if (separateActions) content.Children.Add(new Border { Height = CardActionSize - density.Vertical });

        bool continued = density.Entry > 1;
        string caption = continued ? (card.Group.Length > 0 ? card.Group : $"第 {density.Entry} 项") : card.Subject;
        var heading = Label(caption, density.Body * (continued ? .82 : 1.18),
            continued ? Brush.Parse("#B2DBED") : HeadingInk, FontWeight.Bold);
        heading.TextWrapping = TextWrapping.Wrap;
        heading.MaxWidth = Math.Max(28, effectiveWidth - inlineActionsWidth - 12);

        bool school = _model.ShowSchoolNoticeBoard;
        var head = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
        head.Children.Add(heading);
        if (school && !continued && !featureRail && effectiveWidth - inlineActionsWidth >= 210 &&
            card.Subject is "数学" or "语文" or "物理" or "化学")
        {
            // Only build the drawing for a layout that reaches the screen.
            var icon = new Border { Width = density.Body * 1.1, IsHitTestVisible = false };
            icon.AttachedToVisualTree += (_, _) => icon.Child ??= DesignBoard.Sketch(card.Subject, density.Body);
            SetColumn(heading, 1);
            head.Children.Add(icon);
        }

        bool inlineGroup = density.InlineGroup && card.Group.Length is > 0 and <= 10 &&
            effectiveWidth - inlineActionsWidth >= (card.Subject.Length + card.Group.Length + (card.HasDeadline ? 12 : 4)) * density.Body;
        if (inlineGroup)
        {
            head.ColumnDefinitions[1].Width = GridLength.Auto;
            head.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var target = Label(card.Group, density.Body * .76, Brush.Parse("#B2DBED"), FontWeight.SemiBold);
            target.VerticalAlignment = VerticalAlignment.Center;
            SetColumn(target, 2);
            head.Children.Add(target);
        }

        if (card.HasDeadline && (!linkOnly || density.MetadataFloor > 0))
        {
            var deadlineLabel = Label("截止", Math.Max(density.MetadataFloor, density.Body * .51), Muted, FontWeight.Normal);
            deadlineLabel.TextWrapping = TextWrapping.NoWrap;
            var deadlineValue = Label(card.Deadline, Math.Max(density.MetadataFloor, density.Body * .58), Muted, FontWeight.Bold);
            deadlineValue.FontFamily = Numbers;
            deadlineValue.TextWrapping = TextWrapping.NoWrap;

            var deadline = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            deadline.Children.Add(deadlineLabel);
            deadline.Children.Add(deadlineValue);

            if (!narrowHeader && !featureRail)
            {
                head.Measure(Size.Infinity);
                deadline.Measure(Size.Infinity);
                narrowHeader = head.DesiredSize.Width + deadline.DesiredSize.Width + 14 > effectiveWidth - inlineActionsWidth;
            }
            if (narrowHeader)
            {
                var stackedHeader = new StackPanel { Spacing = 4 };
                if (!featureRail) stackedHeader.Children.Add(ReserveCardActions(head, inlineActionsWidth, inlineActionsHeight));
                stackedHeader.Children.Add(featureRail ? ReserveCardActions(deadline, inlineActionsWidth, inlineActionsHeight) : deadline);
                content.Children.Add(stackedHeader);
            }
            else
            {
                var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
                if (!featureRail) header.Children.Add(head);
                SetColumn(deadline, 1);
                header.Children.Add(deadline);
                content.Children.Add(ReserveCardActions(header, inlineActionsWidth, inlineActionsHeight));
            }
            if (featureRail) content.Children.Add(new Border { Height = 1, Background = Rule });
        }
        else if (!featureRail || inlineActionsWidth > 0)
            content.Children.Add(ReserveCardActions(featureRail ? null : head, inlineActionsWidth, inlineActionsHeight));

        if (!continued && !inlineGroup && !string.IsNullOrWhiteSpace(card.Group))
        {
            var group = Label(card.Group, Math.Max(14, density.Body * .74), Brush.Parse("#B2DBED"),
                FontWeight.SemiBold, preview || linkOnly ? 1 : 0);
            ToolTip.SetTip(group, card.Group);
            content.Children.Add(group);
        }

        if (fittedPreview?.Carry == PreviewCarry.Items)
            AddField(content, card.BringLabel, card.Bring, density, Brush.Parse("#B4D8C5"), highlighted: true, maxLines: 1);

        if (!linkOnly)
        {
            if (card.ConflictingHomework)
                content.Children.Add(Label("同一班组另有作业，请核对", density.Body * .82, Brush.Parse("#FFAE91"), FontWeight.SemiBold));
            bool titleOnly = string.IsNullOrWhiteSpace(card.Body);
            if (fittedPreview?.ShowTitle != false && !string.IsNullOrWhiteSpace(card.Title))
                content.Children.Add(Label(preview ? FirstTextElements(card.Title, 110) : card.Title,
                    titleOnly ? density.Body : density.Body - 2, titleOnly ? Ink : Muted,
                    FontWeight.Medium, fittedPreview is not null ? 1 : preview ? previewLines : 0));
            string body = fittedPreview?.Body ?? card.Body;
            if (density.Questions > 0)
                content.Children.Add(QuestionColumns(body, density));
            else if (!card.NoHomework && !string.IsNullOrWhiteSpace(body))
            {
                double bodySize = density.Body * (featureRail ? 1.06 : 1);
                string[] paragraphs = preview && fittedPreview is null ? [FirstTextElements(body, 180)] : body.Split("\n\n");
                foreach (string paragraph in paragraphs)
                {
                    var text = Label(paragraph, bodySize, Ink, FontWeight.Normal, preview && fittedPreview is null ? previewLines : 0);
                    text.Classes.Add("homework-paragraph");
                    content.Children.Add(text);
                }
            }
            if (!preview)
            {
                bool paired = density.Questions > 0 && !string.IsNullOrWhiteSpace(card.Correction) && !string.IsNullOrWhiteSpace(card.Optional);
                var notes = paired ? new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = density.Body } : null;
                Panel fields = notes ?? (Panel)content;
                AddField(fields, "更正", card.Correction, density, Brush.Parse("#FFAE91"));
                AddField(fields, density.ShortOptional ? "选做节选" : "选做",
                    density.ShortOptional ? FirstTextElements(card.Optional, 60) : card.Optional, density, Gold);
                if (notes is not null)
                {
                    SetColumn(notes.Children[1], 1);
                    content.Children.Add(notes);
                }
                AddField(content, card.BringLabel, card.Bring, density, Brush.Parse("#B4D8C5"), highlighted: true);
                AddField(content, "提交", card.Submission, density, Brush.Parse("#B2DBED"));
            }
        }
        bool excerpt = preview || linkOnly || density.ShortOptional || density.Remaining > 0;
        if (density.Remaining > 0 || density.ShortOptional)
            content.Children.Add(Label(density.ShortOptional ? "查看完整选做 · 阅读全文 →" : $"另有 {density.Remaining} 题 · 阅读全文 →",
                Math.Max(15, density.Body * .76), Gold, FontWeight.SemiBold));
        else if (fittedPreview is not null)
            content.Children.Add(Label(PreviewLink(card, fittedPreview), Math.Max(13, density.Body * .68), Muted, FontWeight.Medium));
        else if (preview || linkOnly)
            content.Children.Add(Label(linkOnly && density.MetadataFloor > 0 ? "阅读全文 →" : "预览 · 阅读全文 →",
                14, Gold, FontWeight.Medium));
        Control frame = content;
        if (featureRail)
        {
            var layout = new Grid { ColumnDefinitions = new("50,*") };
            var tag = new StackPanel
            {
                Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            string[] glyphs = card.Subject == "数学" ? ["数", "学"] : [card.Subject];
            foreach (string glyph in glyphs)
            {
                var text = new TextBlock
                {
                    Text = glyph, FontFamily = Sans, FontSize = Math.Round(density.Body * 1.38),
                    FontWeight = FontWeight.Black, Foreground = Brush.Parse("#291D17"),
                    TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
                };
                if (card.Subject == "数学") text.Classes.Add("math-rail-glyph");
                tag.Children.Add(text);
            }
            layout.Children.Add(new Border { Background = Rail, Padding = new Thickness(0, 4), Child = tag });
            content.Margin = new(density.Inset, density.Vertical, density.Inset, density.Vertical);
            if (!UseLeafFlow) content.VerticalAlignment = VerticalAlignment.Center;
            SetColumn(content, 1);
            layout.Children.Add(content);
            frame = layout;
        }
        bool opensEditor = !_model!.ShowSchoolNoticeBoard && !excerpt && _model!.CanEditBoardCard(card);
        var button = new HomeworkCardButton(tools, excerpt)
        {
            Content = frame, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = featureRail ? VerticalAlignment.Stretch : VerticalAlignment.Top,
            Padding = featureRail ? default : new(density.Inset, density.Vertical),
            Command = opensEditor ? _model!.OpenCardCommand : _model!.OpenDetailCommand,
            CommandParameter = card, Cursor = new(StandardCursorType.Hand),
            Template = InkTarget, Background = Brushes.Transparent, BorderThickness = new(0)
        };
        AutomationProperties.SetName(button, opensEditor
            ? $"修改作业，{card.Subject}{(string.IsNullOrWhiteSpace(card.Group) ? "" : $"，{card.Group}")}"
            : $"{card.Subject}{(card.Group.Length == 0 ? "" : "，" + card.Group)}{(density.Entry > 0 ? $"，第 {density.Entry} 项" : "")}，{(excerpt ? "预览，阅读全文" : "打开全文")}");
        return button;
    }

    private static TextBlock Label(string text, double size, IBrush ink, FontWeight weight, int lines = 0) => new()
    {
        Text = text, FontFamily = Sans, FontSize = size, Foreground = ink, FontWeight = weight,
        LineHeight = Math.Ceiling(size * 1.34), TextWrapping = TextWrapping.Wrap, MaxLines = lines,
        TextTrimming = lines == 0 ? TextTrimming.None : TextTrimming.CharacterEllipsis
    };

    private static string FirstTextElements(string text, int maximum)
    {
        if (text.Length <= maximum) return text;
        var iterator = StringInfo.GetTextElementEnumerator(text);
        for (int i = 0; i <= maximum && iterator.MoveNext(); i++)
            if (i == maximum) return text[..iterator.ElementIndex].TrimEnd() + "…";
        return text;
    }

    private static void AddField(Panel content, string label, string value, Density density, IBrush accent, bool highlighted = false,
        int maxLines = 0)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var text = Label("", Math.Max(density.MetadataFloor, density.Body * .76), Ink, FontWeight.Normal, maxLines);
        if (maxLines > 0) text.Classes.Add("preview-carry");
        text.Inlines!.Add(new Avalonia.Controls.Documents.Run { Text = label + "  ", Foreground = accent, FontWeight = FontWeight.Medium });
        text.Inlines.Add(new Avalonia.Controls.Documents.Run { Text = value });
        content.Children.Add(new Border
        {
            Child = text, BorderBrush = highlighted ? accent : Rule,
            BorderThickness = highlighted ? new(1, 0, 0, 0) : new(0, 1, 0, 0),
            Padding = highlighted ? new(9, 4) : new(0, 5, 0, 0),
            Background = highlighted ? Brush.Parse("#0AB7C6AF") : null
        });
    }

    private static Button PageButton(bool previous, string id)
    {
        string name = previous ? "上一页作业" : "下一页作业";
        var chevron = new ClassroomIcon
        {
            Data = previous ? ClassroomIcon.Previous : ClassroomIcon.Next
        };
        var button = new Button
        {
            Content = chevron,
            Width = 48, Height = 48, Padding = new(0), VerticalAlignment = VerticalAlignment.Center,
            Classes = { "classroom-action", "board-pager-button" }
        };
        chevron.Bind(ClassroomIcon.ForegroundProperty, button.GetObservable(Button.ForegroundProperty));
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
        private static readonly IBrush CorrectionTint = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
            GradientStops =
            [
                new(Color.Parse("#18D69370"), 0),
                new(Color.Parse("#08D69370"), .72),
                new(Color.Parse("#08D69370"), 1)
            ]
        };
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
            if (_zones.Count > 1 && _zones[0].Button.CommandParameter is BoardCard { IsFeatured: true })
                context.DrawRectangle(CorrectionTint, null, _zones[0].Bounds);
            foreach (var item in _zones)
            {
                Rect zone = item.Bounds;
                if (zone.Right < page.Width - 1)
                    context.DrawLine(Lines, new(zone.Right, zone.Y), new(zone.Right, zone.Bottom));
                if (!item.JoinBelow && zone.Bottom < page.Height - 1)
                    context.DrawLine(Lines, new(zone.X, zone.Bottom), new(zone.Right, zone.Bottom));
            }
        }
    }

    private readonly record struct Density(double Body, double Inset, double Vertical, double Gap, double MetadataFloor = 0,
        bool FillReadingColumn = false, int Entry = 0, int Questions = 0, int Remaining = 0, bool ShortOptional = false,
        bool InlineGroup = false, bool SingleColumn = false);
    private readonly record struct Measured(Button Button, double Height);
    private readonly record struct Placement(Button Button, Rect Bounds, bool JoinBelow = false);
    private sealed record Layout(IReadOnlyList<Placement> Cards, string Template = "current", InlineNoticePlacement? Notice = null);
}
