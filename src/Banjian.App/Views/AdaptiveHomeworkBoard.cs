using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard : Grid
{
    private const double PageBarHeight = 48;
    private const int MeasurementLimit = 1600;
    private static readonly FontFamily Sans = new("Source Han Sans SC, Microsoft YaHei UI, Segoe UI");
    private static readonly IBrush Ink = Brush.Parse("#EFE8DC");
    private static readonly IBrush HeadingInk = Brush.Parse("#F5EFE4");
    private static readonly IBrush Muted = Brush.Parse("#C7B69D");
    private static readonly IBrush Gold = Brush.Parse("#E9BF83");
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
    private readonly TextBlock _pageStatus = new()
    {
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Muted,
        FontFamily = Sans, FontSize = 14, FontWeight = FontWeight.Medium, MinWidth = 96, Margin = new(10, 0),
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
        var viewport = new Grid { ClipToBounds = true, Children = { _motionPlane } };
        AutomationProperties.SetAutomationId(_motionPlane, "HomeworkMotionPlane");
        AutomationProperties.SetAutomationId(viewport, "HomeworkMotionViewport");
        var pageControls = new Grid { ColumnDefinitions = new("44,Auto,44"), VerticalAlignment = VerticalAlignment.Center };
        SetColumn(_pageStatus, 1);
        SetColumn(_next, 2);
        pageControls.Children.Add(_previous);
        pageControls.Children.Add(_pageStatus);
        pageControls.Children.Add(_next);
        _pager = new Border
        {
            Height = PageBarHeight, Child = pageControls,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            IsVisible = false
        };
        AutomationProperties.SetAutomationId(_pager, "HomeworkPager");
        SetRow(_pager, 1);
        Children.Add(viewport);
        Children.Add(_pager);
        _previous.Click += (_, _) => MovePage(-1);
        _next.Click += (_, _) => MovePage(1);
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
            _model.PropertyChanged += OnModelChanged;
            _model.BoardReadingModeChangedByUser += QueueModeMotion;
        }
        QueueRefresh();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if ((_animateModeOnRefresh || IsBoardAnimating) && _readingScope != _model?.ReadingScope)
            SettleBoardMotion();
        if (UseLeafFlow && args.PropertyName == nameof(BoardViewModel.BoardDateText))
            QueueRefresh();
        if (args.PropertyName is nameof(BoardViewModel.AllCards) or nameof(BoardViewModel.BoardDistanceActive) or
            nameof(BoardViewModel.OnePageLayoutReplay) or nameof(BoardViewModel.BoardEmptyText))
        {
            if ((!UseLeafFlow && args.PropertyName != nameof(BoardViewModel.BoardEmptyText)) || args.PropertyName == nameof(BoardViewModel.BoardDistanceActive))
                _page = 0;
            QueueRefresh();
        }
    }

    private void QueueRefresh()
    {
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
        bool animate = sameScope && (navigation switch
        {
            BoardNavigation.Previous or BoardNavigation.Next => _renderedPage != _page,
            BoardNavigation.Mode => _renderedPrimaryMode != _model.BoardPrimaryTabActive,
            _ => false
        });
        _renderedPage = _page;
        _renderedPrimaryMode = _model.BoardPrimaryTabActive;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button;
        var focusedCard = focused is not null && _surface.Children.Contains(focused)
            ? focused.CommandParameter as BoardCard : null;
        _surface.Children.Clear();
        _ink.SetZones(pages[_page].Cards);
        _pager.IsVisible = pages.Count > 1;
        _previous.IsEnabled = _page > 0;
        _next.IsEnabled = _page + 1 < pages.Count;
        string pageNumber = $"第 {_page + 1} / {pages.Count} 页";
        _pageStatus.Text = _onePageOutcome == "overflow-pages" ? $"一页放不下 · {pageNumber}" : pageNumber;
        if (cards.Count == 0)
        {
            var empty = Label(_model.BoardEmptyText, 22, Muted, FontWeight.Medium);
            Canvas.SetLeft(empty, 22);
            Canvas.SetTop(empty, Math.Max(20, height * .20));
            _surface.Children.Add(empty);
            return;
        }
        foreach (var item in pages[_page].Cards)
        {
            item.Button.Width = item.Bounds.Width;
            item.Button.Height = item.Bounds.Height;
            Canvas.SetLeft(item.Button, item.Bounds.X);
            Canvas.SetTop(item.Button, item.Bounds.Y);
            _surface.Children.Add(item.Button);
        }
        if (sameScope && focusedCard is not null)
        {
            string targetId = anchorId ?? focusedCard.SubjectId;
            var visibleCards = _surface.Children.OfType<Button>();
            (visibleCards.FirstOrDefault(b => b.CommandParameter is BoardCard card && card.SubjectId == targetId) ??
                visibleCards.FirstOrDefault())?.Focus();
        }
        else if (ReferenceEquals(focused, _next) && !_next.IsEnabled) _previous.Focus();
        else if (ReferenceEquals(focused, _previous) && !_previous.IsEnabled) _next.Focus();
        if (animate) StartBoardMotion(navigation);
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
                    var link = MakeCard(cards[start], Densities[^1], preview: true, linkOnly: true);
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
        var densities = _model!.BoardDistanceActive
            ? new[] { new Density(27, 19, 8, 7), new Density(25, 15, 7, 5), new Density(23, 12, 6, 4) }
            : Densities;
        var previews = new HashSet<BoardCard>();
        if (oversized.Count == 0)
        {
            foreach (var density in densities)
            {
                var complete = Place(cards, density, previews, width, height);
                if (complete is not null) return complete;
            }
        }

        // Reduce one item at a time. Each reduction carries its own readable full-text link.
        foreach (var density in densities[..3])
        {
            previews = new(oversized);
            var reduced = Place(cards, density, previews, width, height);
            if (reduced is not null) return reduced;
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
        double readingWidth = double.PositiveInfinity, int previewLines = 2)
    {
        var key = new MeasureKey(card, density, preview, width, featureRail, readingWidth, previewLines);
        if (_leafMeasures?.TryGetValue(key, out var cached) == true) return cached;
        double inset = featureRail ? 0 : density.Inset * 2;
        double contentWidth = Math.Max(20, width - inset - 4);
        var button = MakeCard(card, density, preview, linkOnly: preview && previewLines == 0,
            featureRail: featureRail, readingWidth: readingWidth, previewLines: previewLines, availableWidth: contentWidth);
        var content = (Control)button.Content!;
        content.Measure(new Size(contentWidth, double.PositiveInfinity));
        var result = new Measured(button, Math.Ceiling(content.DesiredSize.Height + (featureRail ? 0 : density.Vertical * 2) + 4));
        _leafMeasures?.Add(key, result);
        return result;
    }

    private Button MakeCard(BoardCard card, Density density, bool preview, bool linkOnly = false, bool featureRail = false,
        double readingWidth = double.PositiveInfinity, int previewLines = 2, double availableWidth = double.PositiveInfinity)
    {
        var content = new StackPanel { Spacing = density.Gap, VerticalAlignment = VerticalAlignment.Top };
        if (double.IsFinite(readingWidth))
        {
            content.MaxWidth = readingWidth;
            content.HorizontalAlignment = HorizontalAlignment.Left;
        }
        double effectiveWidth = double.IsFinite(readingWidth) ? Math.Min(availableWidth, readingWidth) : availableWidth;
        bool narrowHeader = !featureRail && effectiveWidth < 260;

        var heading = Label(card.Subject, density.Body * 1.18, HeadingInk, FontWeight.Black);
        heading.TextWrapping = TextWrapping.NoWrap;

        var head = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
        head.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(card.Group))
        {
            var group = Label(card.Group, density.Body * .59, Gold, FontWeight.Medium, lines: 1);
            group.TextWrapping = TextWrapping.NoWrap;
            group.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(group, card.Group);
            SetColumn(group, 1);
            head.Children.Add(group);
        }

        if (card.HasDeadline && (!linkOnly || density.MetadataFloor > 0))
        {
            var deadlineLabel = Label("截止", Math.Max(density.MetadataFloor, density.Body * .51), Muted, FontWeight.Normal);
            deadlineLabel.TextWrapping = TextWrapping.NoWrap;
            var deadlineValue = Label(card.Deadline, Math.Max(density.MetadataFloor, density.Body * .58), Gold, FontWeight.Medium);
            deadlineValue.TextWrapping = TextWrapping.NoWrap;

            var deadline = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5,
                HorizontalAlignment = narrowHeader ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            deadline.Children.Add(deadlineLabel);
            deadline.Children.Add(deadlineValue);

            if (narrowHeader)
            {
                var stackedHeader = new StackPanel { Spacing = 4 };
                stackedHeader.Children.Add(head);
                stackedHeader.Children.Add(deadline);
                content.Children.Add(stackedHeader);
            }
            else
            {
                var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
                if (!featureRail) header.Children.Add(head);
                SetColumn(deadline, 1);
                header.Children.Add(deadline);
                content.Children.Add(header);
            }
            if (featureRail) content.Children.Add(new Border { Height = 1, Background = Rule });
        }
        else if (!featureRail) content.Children.Add(head);

        if (!linkOnly)
        {
            if (!string.IsNullOrWhiteSpace(card.Title))
                content.Children.Add(Label(preview ? FirstTextElements(card.Title, 110) : card.Title, density.Body - 2, Muted,
                    FontWeight.Medium, preview ? previewLines : 0));
            if (!string.IsNullOrWhiteSpace(card.Body))
            {
                double bodySize = density.Body * (featureRail ? 1.06 : 1);
                string[] paragraphs = preview ? [FirstTextElements(card.Body, 180)] : card.Body.Split("\n\n");
                foreach (string paragraph in paragraphs)
                {
                    var text = Label(paragraph, bodySize, Ink, FontWeight.Normal, preview ? previewLines : 0);
                    text.Classes.Add("homework-paragraph");
                    content.Children.Add(text);
                }
            }
            if (!preview)
            {
                AddField(content, "选做", card.Optional, density, Gold);
                AddField(content, card.BringLabel, card.Bring, density, Brush.Parse("#A7B9AD"), highlighted: true);
                AddField(content, "提交", card.Submission, density, Gold);
            }
        }
        if (preview || linkOnly)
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
            content.VerticalAlignment = VerticalAlignment.Center;
            SetColumn(content, 1);
            layout.Children.Add(content);
            frame = layout;
        }
        var button = new Button
        {
            Content = frame, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = featureRail ? VerticalAlignment.Stretch : VerticalAlignment.Top,
            Padding = featureRail ? default : new(density.Inset, density.Vertical),
            Command = _model!.OpenDetailCommand, CommandParameter = card, Cursor = new(StandardCursorType.Hand),
            Template = InkTarget, Background = Brushes.Transparent, BorderThickness = new(0)
        };
        AutomationProperties.SetName(button, preview ? $"{card.Subject}，预览，阅读全文" : $"{card.Subject}，打开全文");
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

    private static void AddField(Panel content, string label, string value, Density density, IBrush accent, bool highlighted = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var text = Label("", density.Body * .72, Ink, FontWeight.Normal);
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
        string name = previous ? "上一页" : "下一页";
        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(previous ? "M15,18 L9,12 L15,6" : "M9,18 L15,12 L9,6"),
            StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 16, Height = 16, Stretch = Stretch.Uniform
        };
        var button = new Button
        {
            Content = chevron,
            Width = 44, Height = 44, Padding = new(0), VerticalAlignment = VerticalAlignment.Center,
            Classes = { "classroom-action", "board-pager-button" }
        };
        chevron.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, button.GetObservable(Button.ForegroundProperty));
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
            context.DrawRectangle(null, Lines, page.Deflate(.335));
            foreach (var item in _zones)
            {
                Rect zone = item.Bounds;
                if (zone.Right < page.Width - 1)
                    context.DrawLine(Lines, new(zone.Right, zone.Y), new(zone.Right, zone.Bottom));
                if (zone.Bottom < page.Height - 1)
                    context.DrawLine(Lines, new(zone.X, zone.Bottom), new(zone.Right, zone.Bottom));
            }
        }
    }

    private readonly record struct Density(double Body, double Inset, double Vertical, double Gap, double MetadataFloor = 0);
    private readonly record struct Measured(Button Button, double Height);
    private readonly record struct Placement(Button Button, Rect Bounds);
    private sealed record Layout(IReadOnlyList<Placement> Cards, string Template = "current");
}
