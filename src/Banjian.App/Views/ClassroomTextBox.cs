using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace Banjian.Views;

// Keep TextBox's native editing, undo, pointer capture, scrolling and touch handles.
internal sealed partial class ClassroomTextBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);
    private readonly DockFlyout _menu = new()
    {
        UseOverlayLayer = true, ShowMode = FlyoutShowMode.Transient, OverlayDismissEventPassThrough = true
    };
    private readonly Button _cut, _copy, _paste, _all, _undo, _redo;
    private int _opening;
    private int? _pressedIndex;
    private bool _choosingWord;
    private bool _requested;
    private TextPresenter? Presenter => this.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
    private bool Composing => Presenter?.PreeditText is { Length: > 0 };
    private bool HasRange => SelectionStart != SelectionEnd;

    public ClassroomTextBox()
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        _menu.Content = strip;
        _cut = Add("剪切", "Cut", Cut);
        _copy = Add("复制", "Copy", Copy);
        _paste = Add("粘贴", "Paste", Paste);
        _all = Add("全选", "SelectAll", SelectAll);
        _undo = Add("撤销", "Undo", Undo);
        _redo = Add("重做", "Redo", Redo);
        AttachedToVisualTree += (_, _) =>
        {
            if (this.TryFindResource("ClassroomFlyout", out var style))
                _menu.FlyoutPresenterTheme = style as ControlTheme;
        };
        _menu.Opening += (_, _) =>
        {
            _menu.Placement = PlacementMode.Custom;
            _menu.CustomPopupPlacementCallback = PlaceMenu;
            UpdateActions();
            _paste.IsEnabled = false;
        };
        _menu.Opened += async (_, _) =>
        {
            int opening = ++_opening;
            LayoutUpdated += HideIfUnavailable;
            if (IsReadOnly || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            bool available = await HasClipboardText(() => clipboard.TryGetTextAsync());
            if (opening == _opening && _menu.IsOpen)
                _paste.IsEnabled = !IsReadOnly && available;
        };
        _menu.Closed += (_, _) =>
        {
            LayoutUpdated -= HideIfUnavailable;
            _opening++;
        };
        ContextRequested += (_, args) =>
        {
            args.Handled = true;
            if (_choosingWord) _requested = true;
            else if (!Composing && !_menu.IsOpen) _menu.ShowAt(this);
        };
        ContextFlyout = _menu;
        CopyingToClipboard += (_, e) => e.Handled |= PasswordChar != default;
        CuttingToClipboard += (_, e) => e.Handled |= PasswordChar != default || IsReadOnly;
        PropertyChanged += (_, e) =>
        {
            if (!_menu.IsOpen) return;
            if (e.Property == SelectionStartProperty || e.Property == SelectionEndProperty) UpdateActions();
            if (e.Property == TextProperty || e.Property == IsReadOnlyProperty || e.Property == PasswordCharProperty ||
                e.Property == IsEffectivelyEnabledProperty) _menu.Hide();
        };

        Button Add(string label, string id, Action apply)
        {
            var button = new Button { Content = label, Classes = { "classroom-action", "quiet", "text-action" },
                MinWidth = 54, MinHeight = 44, Padding = new Thickness(8, 0), Focusable = false };
            AutomationProperties.SetAutomationId(button, "Text" + id);
            button.Click += (_, _) =>
            {
                if (!_menu.IsOpen || !IsEffectivelyEnabled || !button.IsEnabled || Composing) return;
                _menu.Hide();
                Focus();
                apply();
            };
            strip.Children.Add(button);
            return button;
        }
    }

    internal static async Task<bool> HasClipboardText(Func<Task<string?>> read)
    {
        try { return !string.IsNullOrEmpty(await read()); }
        // A busy system clipboard should not take away the other editing commands.
        catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException or
            IOException or InvalidOperationException or UnauthorizedAccessException or
            OperationCanceledException or NotSupportedException or TimeoutException)
        {
            return false;
        }
    }

    private void HideIfUnavailable(object? sender, EventArgs e)
    {
        if (!IsEffectivelyVisible || Composing) _menu.Hide();
    }

    private void UpdateActions()
    {
        _copy.IsEnabled = PasswordChar == default && HasRange;
        _cut.IsEnabled = _copy.IsEnabled && !IsReadOnly;
        _all.IsEnabled = !string.IsNullOrEmpty(Text) && Math.Abs(SelectionEnd - SelectionStart) < Text.Length;
        _undo.IsVisible = _redo.IsVisible = !IsReadOnly && PasswordChar == default;
        _undo.IsEnabled = CanUndo;
        _redo.IsEnabled = CanRedo;
    }

    private void PlaceMenu(CustomPopupPlacement popup)
    {
        if (TopLevel.GetTopLevel(this) is not { } root || Presenter is not { } text ||
            this.TranslatePoint(default, root) is not { } origin || text.TranslatePoint(default, root) is not { } start) return;
        Rect Anchor(int index) => text.TextLayout.HitTestTextPosition(index).Translate((Vector)start);
        var range = Anchor(SelectionStart).Union(Anchor(SelectionEnd)).Intersect(new Rect(origin, Bounds.Size));
        var size = popup.PopupSize;
        var keyboard = (root as MainWindow)?.KeyboardBounds ?? default;
        double left = Math.Max(0, origin.X);
        double right = Math.Min(root.ClientSize.Width, origin.X + Bounds.Width);
        double x = right - left >= size.Width ? Math.Clamp(range.Center.X - size.Width / 2, left, right - size.Width)
            : Math.Clamp(range.Center.X - size.Width / 2, 0, Math.Max(0, root.ClientSize.Width - size.Width));
        double below = range.Bottom + 46;
        double above = range.Top - size.Height - 8;
        double bottom = root.ClientSize.Height - size.Height;
        var y = new[] { above, below, keyboard.Top - size.Height - 4, keyboard.Bottom + 4, 0, bottom }
            .FirstOrDefault(y => y >= 0 && y <= bottom && !new Rect(x, y, size.Width, size.Height).Intersects(keyboard),
                Math.Clamp(above, 0, Math.Max(0, bottom)));
        popup.Anchor = PopupAnchor.TopLeft;
        popup.Gravity = PopupGravity.BottomRight;
        popup.Offset = new Point(x - origin.X, y - origin.Y);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_menu.IsOpen)
        {
            _menu.Hide();
            if (e.Key == Key.Escape) { e.Handled = true; return; }
        }
        base.OnKeyDown(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.ClickCount == 2 && Composing) { e.Handled = true; return; }
        _pressedIndex = null;
        if (PasswordChar == default && !Composing && Presenter is { } presenter &&
            (e.Pointer.Type != PointerType.Mouse || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
        {
            var hit = presenter.TextLayout.HitTestPoint(e.GetPosition(presenter));
            if (hit.IsInside) _pressedIndex = hit.CharacterHit.FirstCharacterIndex;
        }
        if (e.ClickCount == 2 && _pressedIndex.HasValue && AcceptsReturn)
            ChooseWord(() => base.OnPointerPressed(e));
        else base.OnPointerPressed(e);
    }

    protected override void OnHolding(HoldingRoutedEventArgs e)
    {
        if (Composing) { e.Handled = true; return; }
        bool inside = _pressedIndex >= Math.Min(SelectionStart, SelectionEnd) &&
            _pressedIndex < Math.Max(SelectionStart, SelectionEnd);
        if (e.HoldingState == HoldingState.Started && !inside && _pressedIndex.HasValue && AcceptsReturn)
            ChooseWord(() => base.OnHolding(e));
        else base.OnHolding(e);
    }

    private void ChooseWord(Action nativeSelection)
    {
        // Native selection also creates the drag handles. Defer only its popup until the
        // final range is known, otherwise it anchors to the entire unspaced sentence.
        _requested = false;
        _choosingWord = true;
        try { nativeSelection(); }
        finally { _choosingWord = false; }
        if (_pressedIndex is not { } index || Text is not { } text || index >= text.Length || Composing) return;
        (int start, int end) = WordAt(text, index);
        SelectionStart = start;
        SelectionEnd = end;
        if (_requested && !_menu.IsOpen) _menu.ShowAt(this);
    }

    // Prefer explicit classroom units. For unknown Han text select one grapheme, never the whole sentence.
    [GeneratedRegex(@"练习册|错题本|作业本|实验报告|记录本|练习题|试卷|课本|作业|完成|背诵|复习|预习|订正|默写|阅读|课文|选做|必做|提交|明天|明早|第[ \t]*[0-9０-９一二三四五六七八九十百]+[ \t]*(?:单元|[题页章课节段])|[Tt]?[0-9０-９]+(?:[ \t]*[-–—~～至][ \t]*[0-9０-９]+)?(?:[ \t]*[页题])?|[a-zA-Z]+(?:['’][a-zA-Z]+)*")]
    private static partial Regex Units();

    internal static (int Start, int End) WordAt(string text, int index)
    {
        foreach (var match in Units().EnumerateMatches(text))
        {
            if (match.Index > index) break;
            if (index < match.Index + match.Length) return (match.Index, match.Index + match.Length);
        }
        var boundaries = StringInfo.ParseCombiningCharacters(text);
        int i = Array.BinarySearch(boundaries, index);
        if (i < 0) i = ~i - 1;
        return (boundaries[i], i + 1 == boundaries.Length ? text.Length : boundaries[i + 1]);
    }
}
