using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Path = Avalonia.Controls.Shapes.Path;

namespace Banjian.Views;

// Preview only. The four regions are the reference composition, not a general
// packing algorithm. Arbitrary drafts must remain fully reachable by scrolling.
internal sealed partial class DesignBoard : UserControl
{
    private BoardViewModel? _model;
    private static readonly IBrush PaperInk = Brush.Parse("#F6F0E3");
    private static readonly IBrush Rule = Brush.Parse("#49504A");
    private static readonly IBrush Amber = Brush.Parse("#F2BD77");
    private static readonly IBrush Mint = Brush.Parse("#AAD5BE");
    private static readonly IBrush Blue = Brush.Parse("#AFD4E1");
    private static readonly IBrush Coral = Brush.Parse("#FFAE91");
    private static readonly FontFamily Numbers = new("Century Gothic, Segoe UI, Microsoft YaHei UI");
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
    private bool _stack;
    private double _size;
    private readonly MotionProgress _modeMotion;

    public DesignBoard()
    {
        InitializeComponent();
        _modeMotion = new MotionProgress(progress => Reader.Opacity = .84 + .16 * progress);
        _modeMotion.Snap(1);
        Day.Text = TrialBoard.Scope.Date.ToString("M 月 d 日\ndddd", Chinese);
        Bulletin.CommandParameter = DesignBoardSample.Notice;
        NoticeLine.Text = DesignBoardSample.Notice.Body;
        AutomationProperties.SetName(Bulletin, "学校通知，" + NoticeLine.Text);
        DataContextChanged += (_, _) => Connect(DataContext as BoardViewModel);
        AttachedToVisualTree += (_, _) => Connect(DataContext as BoardViewModel);
        DetachedFromVisualTree += (_, _) => { _modeMotion.Snap(1); Connect(null); };
        SizeChanged += (_, _) => LayoutHeader();
        Reader.SizeChanged += (_, _) => { _modeMotion.Snap(1); Compose(); };
    }

    private void Connect(BoardViewModel? model)
    {
        if (_model == model) return;
        if (_model != null) _model.PropertyChanged -= Refresh;
        _model = model;
        if (model == null) return;
        model.PropertyChanged += Refresh;
        LayoutHeader();
        Compose();
    }

    private void Refresh(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardViewModel.AllCards) or nameof(BoardViewModel.PreviewReadOnly))
            Compose();
        if (e.PropertyName == nameof(BoardViewModel.BoardDistanceActive))
        {
            _modeMotion.Snap(1);
            Compose();
            Reader.Offset = Vector.Zero;
            if (TopLevel.GetTopLevel(this) is MainWindow window && window.AnimationPreference())
            {
                _modeMotion.Snap(0);
                _ = _modeMotion.MoveAsync(1, 190);
            }
        }
    }

    private void ToggleRole(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_model is { } model) model.SetPreviewReadOnly(!model.PreviewReadOnly);
    }

    private void LayoutHeader()
    {
        double w = Bounds.Width, h = Bounds.Height;
        bool small = w < 720 || h < 420;
        double scale = Math.Clamp(Math.Min(w / 1500, h / 840), .64, 1.65);
        Sheet.Margin = new Thickness(Math.Round(.031 * w), 0);
        Mast.Height = small ? 46 : Math.Round(82 * scale);
        Brand.IsVisible = Flight.IsVisible = !small;
        Mark.Width = Mark.Height = small ? 24 : 34 * scale;
        Brand.FontSize = 34 * scale;
        Room.FontSize = small ? 18 : 29 * scale;
        Room.Margin = new Thickness(small ? 0 : 26 * scale, 0, 0, 0);
        Clock.FontSize = small ? 27 : 55 * scale;
        Day.FontSize = small ? 13 : 19 * scale;
        NoticeKind.FontSize = NoticeLine.FontSize = Math.Max(16, 21 * scale);
        From.FontSize = Math.Max(15, 18 * scale);
        From.IsVisible = !small;
        NoticeBand.IsVisible = h >= 350;
        Supplies.IsVisible = w >= 720;
        Entry.Content = small ? "录入" : "录入作业";
        DetailRole();
    }

    private void DetailRole()
    {
        bool reading = _model?.PreviewReadOnly == true;
        Role.Content = reading ? "切到教师" : "切到只读";
        string action = reading ? "切换到教师模式" : "切换到只读模式";
        ToolTip.SetTip(Role, action);
        AutomationProperties.SetName(Role, action);
    }

    private void Compose()
    {
        if (_model is not { } model || Reader.Bounds is not { Width: > 0, Height: > 0 } viewport) return;
        DetailRole();
        var cards = model.AllCards;
        var items = cards.Where(c => c.Bring.Length > 0).Select(c =>
            $"{c.BringDate}　{c.Subject} {c.Group}\n{c.Bring}").ToArray();
        Supplies.Content = $"需带清单  ·  {items.Length}   ›";
        Supplies.CommandParameter = new BoardCard("supplies", "需带清单", "",
            items.Length == 0 ? "本板暂无需带物品" : string.Join("\n\n", items), "");

        string? focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button b &&
            b.CommandParameter is BoardCard record && b.GetVisualAncestors().Contains(Reader) ? record.SubjectId : null;
        _stack = model.BoardDistanceActive || viewport.Width < 760 || viewport.Height < 310;
        Grid board;
        if (_stack)
        {
            _size = Math.Clamp(Math.Floor(viewport.Width / 27), 20, 52);
            board = Build(cards);
        }
        else
        {
            // Bound real text measurement to a few nearby candidates.
            _size = Math.Clamp(Math.Floor(Math.Min(viewport.Width / 37, viewport.Height / 15.6)), 20, 70);
            double floor = Math.Max(19, _size - 4);
            while (true)
            {
                board = Build(cards);
                Reader.Content = board;
                board.Measure(new Size(viewport.Width, double.PositiveInfinity));
                if (board.DesiredSize.Height <= viewport.Height || _size <= floor) break;
                _size--;
            }
            board.MinHeight = viewport.Height;
        }
        Reader.Content = board;
        if (focus != null)
            board.GetLogicalDescendants().OfType<Button>().FirstOrDefault(button =>
                button.CommandParameter is BoardCard card && card.SubjectId == focus)?.Focus();
    }

    private Grid Build(IReadOnlyList<BoardCard> cards)
    {
        var layout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(_stack ? "*" : "38*,28*,34*"),
            RowDefinitions = new RowDefinitions(_stack ? "Auto,Auto,Auto,Auto" : "61*,39*")
        };
        int index = 0;
        foreach (var group in cards.GroupBy(card => card.Subject))
        {
            var entries = group.ToArray();
            bool across = !_stack && entries.Length == 2 && entries.All(c => c.Group.Length > 0);
            var content = new StackPanel { Spacing = _size * .34 };
            content.Children.Add(Heading(entries));
            if (across)
            {
                var pair = new Grid { ColumnDefinitions = new ColumnDefinitions("54*,46*"), ColumnSpacing = _size };
                for (int i = 0; i < entries.Length; i++)
                {
                    var item = EntryBody(entries[i], null);
                    Grid.SetColumn(item, i);
                    pair.Children.Add(item);
                }
                content.Children.Add(pair);
            }
            else
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var item = EntryBody(entries[i], entries.Length > 1 && entries[i].Group.Length == 0 ? i + 1 : null);
                    if (i != 0) item.Margin = new Thickness(0, .46 * _size, 0, 0);
                    content.Children.Add(item);
                }
            }

            var region = new Border
            {
                Child = content, BorderBrush = Rule,
                Padding = new Thickness(_size * .56, _size * .64),
                BorderThickness = _stack ? new Thickness(0, index == 0 ? 0 : 1, 0, 0)
                    : new Thickness(index is 1 or 2 or 3 ? 1 : 0, index >= 2 ? 1 : 0, 0, 0)
            };
            Grid.SetColumn(region, _stack ? 0 : index switch { 0 => 0, 3 => 2, _ => 1 });
            Grid.SetRow(region, _stack ? index : index < 2 ? 0 : 1);
            if (!_stack && index == 0) Grid.SetRowSpan(region, 2);
            if (!_stack && index == 1) Grid.SetColumnSpan(region, 2);
            layout.Children.Add(region);
            index++;
        }
        return layout;
    }

    private TextBlock Label(string text, double factor, IBrush? color = null, FontWeight weight = FontWeight.Normal) =>
        new()
        {
            Text = text, FontSize = Math.Max(14, _size * factor), Foreground = color ?? PaperInk,
            FontWeight = weight, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };

    private Control Heading(BoardCard[] entries)
    {
        var first = entries[0];
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"), ColumnSpacing = _size * .29,
            MinHeight = !_stack && first.Subject is "化学" or "语文" ? 44 : 0
        };
        header.Children.Add(Sketch(first.Subject, _size));
        var subject = Label(first.Subject, 1.03, weight: FontWeight.Bold);
        Grid.SetColumn(subject, 1);
        header.Children.Add(subject);
        var times = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < entries.Length; i++)
        {
            var c = entries[i];
            if (!c.HasDeadline) continue;
            string prefix = entries.Length == 1 ? "" : c.Group.Length > 0 ? c.Group + "   " : $"第{i + 1}条   ";
            var deadline = Label(prefix + c.Deadline.Replace(" 月 ", "月").Replace(" 日", "日") + " 截止",
                .62, Brush.Parse("#D8DFD7"), FontWeight.Bold);
            deadline.FontFamily = Numbers;
            deadline.TextWrapping = TextWrapping.NoWrap;
            deadline.TextAlignment = TextAlignment.Right;
            times.Children.Add(deadline);
        }
        if (entries.Length == 1 && _model!.CanEditBoardCard(first))
        {
            var edit = EditButton(first, first.Subject);
            Grid.SetColumn(edit, 2);
            header.Children.Add(edit);
        }
        var due = new Viewbox { Child = times, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(due, 3);
        header.Children.Add(due);
        return header;
    }

    private Control EntryBody(BoardCard card, int? number)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), VerticalAlignment = VerticalAlignment.Top };
        var margin = new StackPanel();
        line.Children.Add(margin);
        if (number is { } n)
        {
            var index = Label(n + ".", .78, Amber, FontWeight.Bold);
            index.FontFamily = Numbers;
            index.VerticalAlignment = VerticalAlignment.Top;
            index.Margin = new Thickness(0, _size * .11, _size * .24, 0);
            margin.Children.Add(index);
        }
        var text = new StackPanel { Spacing = _size * .22 };
        if (card.Group.Length > 0)
        {
            var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = .29 * _size };
            group.Children.Add(Label(card.Group, .8, Blue, FontWeight.SemiBold));
            if (_model!.CanEditBoardCard(card)) group.Children.Add(EditButton(card, card.Subject + " " + card.Group));
            Grid.SetColumn(group, 1);
            line.Children.Add(group);
        }
        var body = Label(card.Body, 1, card.SubjectId == "chem" ? Brush.Parse("#C5CEC4") : PaperInk);
        body.LineHeight = _size * 1.37;
        text.Children.Add(body);
        void Note(string name, string value, IBrush ink)
        {
            if (value.Length == 0) return;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = _size * .38 };
            var label = Label(name, .81, ink, FontWeight.SemiBold);
            label.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(label);
            var detail = Label(value, .81);
            Grid.SetColumn(detail, 1);
            row.Children.Add(detail);
            text.Children.Add(row);
        }
        Note("更正", card.Correction, Coral);
        Note("选做", card.Optional, Amber);
        Note("需带", card.Bring.Length == 0 ? "" : (card.BringDate.Replace(" 月 ", "月").Replace(" 日", "日") + " " + card.Bring).Trim(), Mint);
        Note("提交", card.Submission, Blue);
        var read = new Button
        {
            Classes = { "board-read" }, Content = text,
            Command = _model!.OpenDetailCommand, CommandParameter = card
        };
        string name = $"{card.Subject} {card.Group} {(number is null ? "" : $"第 {number} 条")}".Trim();
        AutomationProperties.SetName(read, $"{name}，{card.Body}，阅读全文");
        AutomationProperties.SetAutomationId(read, "Read-" + card.SubjectId);
        Grid.SetColumn(read, 1);
        if (card.Group.Length > 0) Grid.SetRow(read, 1);
        line.Children.Add(read);
        if (number != null && _model.CanEditBoardCard(card)) margin.Children.Add(EditButton(card, name));
        return line;
    }

    private Button EditButton(BoardCard card, string name)
    {
        var edit = new Button
        {
            Classes = { "classroom-action", "quiet", "homework-card-action" },
            Command = _model!.OpenCardCommand, CommandParameter = card, Width = 44, Height = 44,
            VerticalAlignment = VerticalAlignment.Center, Padding = default,
            Content = new ClassroomIcon { Data = ClassroomIcon.EditAssignment, Foreground = Brush.Parse("#A6BAAE") }
        };
        AutomationProperties.SetName(edit, "修改 " + name);
        AutomationProperties.SetAutomationId(edit, "Edit-" + card.SubjectId);
        ToolTip.SetTip(edit, "修改 " + name);
        return edit;
    }

    internal static Control Sketch(string name, double size)
    {
        var canvas = new Canvas { Width = 46, Height = 44 };
        var (ink, path) = name switch
        {
            "数学" => (Amber, "M6 35L16 8 41 32 6 35Z M14 16l7 2-2 5-7-2 M16 8l12 26M29 8l3-5m1 10 6-3 M11 32l3-7m0 7 3-6m0 6 2-4"),
            "语文" => (Brush.Parse("#EFB195"), "M8 7q12 1 16 6 6-6 16-6l2 25q-13 0-17 5-9-5-19-4L4 13M8 7l1 22q10 0 16 8l-1-24M40 7l-2 22q-9 1-13 8 M13 14l6 2m-6 4 6 2m10-5 5-2m-5 8 5-2"),
            "化学" => (Brush.Parse("#D1B6DF"), "M14 6l14-1m-11 2 1 11-10 17q-2 4 6 4l22-2q5-1 0-7L25 17l-1-10 M14 25q4-3 9-1t8-1 M15 34l4-6m1 6 4-6m1 6 2-3"),
            _ => (Brush.Parse("#A0CFD2"), "")
        };
        if (path.Length > 0)
            canvas.Children.Add(new Path { Data = Geometry.Parse(path), Stroke = ink, StrokeThickness = 2.2 });
        else foreach (int angle in new[] { -32, 32, 87 })
        {
            var orbit = new Avalonia.Controls.Shapes.Ellipse
            {
                Stroke = ink, StrokeThickness = 2.2, Width = 40, Height = 15, RenderTransform = new RotateTransform(angle)
            };
            Canvas.SetLeft(orbit, 3);
            Canvas.SetTop(orbit, 14.5);
            canvas.Children.Add(orbit);
        }
        return new Viewbox { Width = size * 1.1, Height = size * 1.1, Child = canvas };
    }
}
