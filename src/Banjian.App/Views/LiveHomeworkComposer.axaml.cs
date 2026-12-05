using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Banjian.Views;

internal sealed partial class LiveHomeworkComposer : UserControl
{
    private sealed record QuickWord(string Label, string Text, string AutomationId = "");
    private sealed record QuickGroup(string Name, QuickWord[] Words);
    private int _openFocusVersion;
    private TextPresenter? _quickInputPreedit;
    private bool _syncCarryCalendar;

    public LiveHomeworkComposer()
    {
        InitializeComponent();
        _bodyRevealMotion = new MotionProgress(ApplyBodyReveal);
        InitializeBodyReveal();
        AddHandler(PointerPressedEvent, GuardQuickWordPointer, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, GuardQuickWordPointer, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, GuardComposingEditor, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, _) => QueueKeyboardReveal(), RoutingStrategies.Bubble);
        AddHandler(LostFocusEvent, (_, _) =>
        {
            ClearQuickInputHint();
            QueueKeyboardReveal();
        }, RoutingStrategies.Bubble);
        QuickInputGroups.ItemsSource = new QuickGroup[]
        {
            new("动作", [new("完成", "完成", "LivePhraseComplete"), new("预习", "预习"), new("复习", "复习"), new("背诵", "背诵"), new("订正", "订正")]),
            new("材料", [new("课本", "课本"), new("练习册", "练习册")]),
            new("范围", [new("第", "第"), new("至", "至"), new("页", "页"), new("题", "题")]),
            new("排版", [new("↵ 换行", Environment.NewLine)]),
        };
    }

    internal void Open()
    {
        CancelBodyReveal();
        ClearQuickInputHint();
        FormScroll.ScrollToHome();
        int version = ++_openFocusVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _openFocusVersion || !IsEffectivelyVisible || IsKeyboardFocusWithin) return;
            if (!ComposerHeading.Focus()) FormScroll.Focus();
        }, DispatcherPriority.Loaded);
        if (DataContext is BoardViewModel { CanResumeLiveDraft: true })
            QueueBodyReveal(animate: false);
    }

    internal void Close()
    {
        _openFocusVersion++;
        CancelBodyReveal();
        _keyboardFocus = null;
        ObserveKeyboardCaret(null);
        ResetFloatingKeyboardSpace();
        BringCalendarButton.Flyout?.Hide();
    }

    internal void FocusSchoolEditDiscardAction()
    {
        int version = _openFocusVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _openFocusVersion || DataContext is not BoardViewModel { EntryOpen: true } model) return;
            var target = model.SchoolEditDiscardConfirmationOpen ? SchoolEditKeepDraft : SchoolEditDiscardDraft;
            if (target.IsEffectivelyVisible && target.IsEffectivelyEnabled) target.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private static TextPresenter? GetPreedit(TextBox editor) => editor.IsFocused
        ? editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault(presenter => presenter.PreeditText is { Length: > 0 })
        : null;

    private TextPresenter? GetActivePreedit() => IsKeyboardFocusWithin &&
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox editor ? GetPreedit(editor) : null;

    private void GuardQuickWordPointer(object? sender, PointerEventArgs args)
    {
        if (args.Source is not Visual source || GetActivePreedit() is not { } presenter ||
            !source.GetSelfAndVisualAncestors().OfType<Button>().Any(button => button.Classes.Contains("form-word")))
            return;

        // Avalonia can assign focus on mouse-down or touch-up, before the button's Click.
        ShowQuickInputHint(presenter);
        args.Handled = true;
    }

    private void GuardComposingEditor(object? sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Escape or Key.Tab) || args.Source is not TextBox editor ||
            GetPreedit(editor) is not { } presenter) return;

        if (args.Key == Key.Tab && editor == LiveAssignmentEditor) ShowQuickInputHint(presenter);
        args.Handled = true;
    }

    private void InsertWord(object? sender, RoutedEventArgs args)
    {
        if (!LiveAssignmentEditor.IsEffectivelyEnabled || sender is not Button { Tag: string word }) return;
        if (GetActivePreedit() is { } presenter)
        {
            ShowQuickInputHint(presenter);
            return;
        }

        ClearQuickInputHint();
        LiveAssignmentEditor.Focus();
        LiveAssignmentEditor.SelectedText = word;
    }

    private void ShowQuickInputHint(TextPresenter presenter)
    {
        if (_quickInputPreedit != presenter)
        {
            ClearQuickInputHint();
            _quickInputPreedit = presenter;
            presenter.PropertyChanged += OnQuickInputPreeditChanged;
        }
        QuickInputHint.IsVisible = true;
    }

    private void OnQuickInputPreeditChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == TextPresenter.PreeditTextProperty && _quickInputPreedit?.PreeditText is not { Length: > 0 })
            ClearQuickInputHint();
    }

    private void ClearQuickInputHint()
    {
        if (_quickInputPreedit is not null)
            _quickInputPreedit.PropertyChanged -= OnQuickInputPreeditChanged;
        _quickInputPreedit = null;
        QuickInputHint.IsVisible = false;
    }

    private void GoToCarryDate(object? sender, RoutedEventArgs args)
    {
        CancelBodyReveal();
        CarryDateSection.BringIntoView();
    }

    private void OnCalendarOpening(object? sender, EventArgs args)
    {
        if (DataContext is not BoardViewModel model) return;

        _syncCarryCalendar = true;
        try
        {
            BringCalendar.SelectedDate = model.BringDateValue?.Year >= 2000 ? model.BringDateValue : null;
            BringCalendar.DisplayDate = BringCalendar.SelectedDate ?? DateTime.Today;
        }
        finally
        {
            _syncCarryCalendar = false;
        }
    }

    private void OnCalendarDateSelected(object? sender, SelectionChangedEventArgs args)
    {
        if (_syncCarryCalendar || DataContext is not BoardViewModel model ||
            sender is not Calendar { SelectedDate: { } date }) return;

        model.BringDateValue = date;
        BringCalendarButton.Flyout?.Hide();
    }
}
