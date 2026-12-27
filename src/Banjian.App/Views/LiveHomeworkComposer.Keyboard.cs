using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Banjian.Views;

internal sealed partial class LiveHomeworkComposer
{
    private Rect _keyboardOverlap;
    private Size _keyboardWindowSize;
    private bool _keyboardDocked;
    private bool _keyboardRevealQueued;
    private Control? _keyboardFocus;
    private TextPresenter? _keyboardCaret;

    internal void AvoidKeyboard(Rect overlap, bool docked, Size windowSize)
    {
        if (_keyboardOverlap != overlap || _keyboardDocked != docked || _keyboardWindowSize != windowSize)
            ResetFloatingKeyboardSpace(preservePosition: true);
        _keyboardOverlap = overlap;
        _keyboardWindowSize = windowSize;
        _keyboardDocked = docked;
        if (docked || !HasKeyboardOverlap)
        {
            _keyboardFocus = null;
            ObserveKeyboardCaret(null);
        }
        QueueKeyboardReveal();
    }

    private bool HasKeyboardOverlap => _keyboardOverlap.Width > 0 && _keyboardOverlap.Height > 0;

    private void QueueKeyboardReveal()
    {
        if (!HasKeyboardOverlap || _keyboardRevealQueued || !IsEffectivelyVisible) return;
        _keyboardRevealQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            try { RevealKeyboardFocus(); }
            finally { _keyboardRevealQueued = false; }
        }, DispatcherPriority.Loaded);
    }

    private void RevealKeyboardFocus()
    {
        if (!HasKeyboardOverlap || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } window ||
            window.FocusManager?.GetFocusedElement() is not Control focused ||
            !focused.GetVisualAncestors().Contains(FormScroll))
        {
            _keyboardFocus = null;
            ObserveKeyboardCaret(null);
            ResetFloatingKeyboardSpace(preservePosition: true);
            return;
        }

        if (_keyboardDocked)
        {
            focused.BringIntoView();
            return;
        }

        var presenter = (focused as TextBox)?.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (!ReferenceEquals(_keyboardFocus, focused))
        {
            _keyboardFocus = focused;
            if (ResetFloatingKeyboardSpace(preservePosition: true))
            {
                ObserveKeyboardCaret(presenter);
                Dispatcher.UIThread.Post(QueueKeyboardReveal, DispatcherPriority.Loaded);
                return;
            }
        }
        ObserveKeyboardCaret(presenter);
        if (presenter?.TransformToVisual(window) is not { } transform ||
            FormScroll.TranslatePoint(default, window) is not { } viewportOrigin) return;

        Rect line = ActiveTextLine(presenter).TransformToAABB(transform);
        Rect viewport = new(viewportOrigin, FormScroll.Viewport);
        if (!line.Intersect(viewport).Intersects(_keyboardOverlap))
        {
            if (HasFloatingKeyboardSpace && LineStaysVisibleWithoutPadding(line, viewport))
                ResetFloatingKeyboardSpace(preservePosition: true);
            return;
        }

        // Try the nearest visible side of the floating pane using only available form scroll.
        double offset = FormScroll.Offset.Y;
        double maxOffset = Math.Max(0, FormScroll.Extent.Height - FormScroll.Viewport.Height);
        double minY = Math.Max(viewport.Top, line.Top + offset - maxOffset);
        double maxY = Math.Min(viewport.Bottom - line.Height, line.Top + offset);
        if (FindClearLineTop(line, minY, maxY) is { } y)
        {
            WriteBodyOffset(Math.Clamp(offset + line.Top - y, 0, maxOffset));
            return;
        }

        if (FindClearLineTop(line, viewport.Top, viewport.Bottom - line.Height) is { } withExtraScroll)
            ExtendFloatingKeyboardSpace(offset + line.Top - withExtraScroll, maxOffset);
    }

    private double? FindClearLineTop(Rect line, double minY, double maxY) =>
        FindClearLineTop(line, minY, maxY, 4) ?? FindClearLineTop(line, minY, maxY, 0);

    private double? FindClearLineTop(Rect line, double minY, double maxY, double gap)
    {
        double above = Math.Min(maxY, _keyboardOverlap.Top - line.Height - gap);
        double below = Math.Max(minY, _keyboardOverlap.Bottom + gap);
        if (above >= minY && (below > maxY || line.Top - above <= below - line.Top)) return above;
        return below <= maxY ? below : null;
    }

    private void ExtendFloatingKeyboardSpace(double desiredOffset, double maxOffset)
    {
        bool before = desiredOffset < 0;
        var spacer = before ? KeyboardSpaceBefore : KeyboardSpaceAfter;
        double missing = before ? -desiredOffset : desiredOffset - maxOffset +
            Math.Max(0, FormScroll.Viewport.Height - FormScroll.Extent.Height);
        double height = Math.Min(FormScroll.Viewport.Height, spacer.Height + missing);
        if (height <= spacer.Height) return;

        // Keep the same viewport when the form itself had no room to scroll.
        FormScroll.MaxHeight = FormScroll.Bounds.Height;
        spacer.Height = height;
        Dispatcher.UIThread.Post(QueueKeyboardReveal, DispatcherPriority.Loaded);
    }

    private bool HasFloatingKeyboardSpace => KeyboardSpaceBefore.Height > 0 || KeyboardSpaceAfter.Height > 0;

    private void OnKeyboardChromeChanged(object? sender, SizeChangedEventArgs args)
    {
        // Footer warnings and recovery actions can resize without a new input-pane event.
        if (_keyboardDocked || !HasKeyboardOverlap || args.NewSize.Height == args.PreviousSize.Height) return;
        ResetFloatingKeyboardSpace(preservePosition: true);
        Dispatcher.UIThread.Post(QueueKeyboardReveal, DispatcherPriority.Loaded);
    }

    private bool LineStaysVisibleWithoutPadding(Rect line, Rect viewport)
    {
        double offset = FormScroll.Offset.Y;
        double leading = KeyboardSpaceBefore.Height;
        double maxOffset = Math.Max(0, FormScroll.Extent.Height - leading - KeyboardSpaceAfter.Height - FormScroll.Viewport.Height);
        double restoredOffset = Math.Clamp(offset - leading, 0, maxOffset);
        var restored = line.Translate(new Vector(0, offset - leading - restoredOffset));
        return viewport.Contains(restored) && !restored.Intersects(_keyboardOverlap);
    }

    private bool ResetFloatingKeyboardSpace(bool preservePosition = false)
    {
        if (!HasFloatingKeyboardSpace) return false;
        double offsetWithoutSpacer = Math.Max(0, FormScroll.Offset.Y - KeyboardSpaceBefore.Height);
        KeyboardSpaceBefore.Height = KeyboardSpaceAfter.Height = 0;
        FormScroll.ClearValue(MaxHeightProperty);
        if (preservePosition) WriteBodyOffset(offsetWithoutSpacer);
        return true;
    }

    private static Rect ActiveTextLine(TextPresenter presenter)
    {
        // Avalonia's cursor rectangle follows the native IME's position within preedit text.
        Rect caret = presenter.CursorRectangle;
        double bottom = 0;
        foreach (var line in presenter.TextLayout.TextLines)
        {
            bottom += line.Height;
            if (caret.Y >= bottom) continue;
            double left = Math.Min(caret.Left, line.Start);
            double right = Math.Max(caret.Right + 1, line.Start + line.Width);
            return new Rect(left, caret.Top, right - left, caret.Height);
        }
        return caret.WithWidth(Math.Max(1, caret.Width));
    }

    private void ObserveKeyboardCaret(TextPresenter? presenter)
    {
        if (ReferenceEquals(_keyboardCaret, presenter)) return;
        if (_keyboardCaret is not null) _keyboardCaret.CaretBoundsChanged -= OnKeyboardCaretChanged;
        _keyboardCaret = presenter;
        if (_keyboardCaret is not null) _keyboardCaret.CaretBoundsChanged += OnKeyboardCaretChanged;
    }

    private void OnKeyboardCaretChanged(object? sender, EventArgs args) => QueueKeyboardReveal();
}
