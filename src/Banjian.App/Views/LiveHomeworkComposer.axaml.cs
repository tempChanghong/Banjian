using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian.Core;

namespace Banjian.Views;

internal sealed partial class LiveHomeworkComposer : UserControl
{
    private sealed record QuickWord(string Label, string Text, string AutomationId = "");
    private sealed record QuickGroup(string Name, QuickWord[] Words);
    private int _openFocusVersion;
    private TextPresenter? _quickInputPreedit;
    private bool _syncCarryCalendar;
    private int _deadlineHour = 18;
    private int _deadlineMinute;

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

    internal void Open(bool focusRecovery = false)
    {
        CancelBodyReveal();
        ClearQuickInputHint();
        FormScroll.ScrollToHome();
        int version = ++_openFocusVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _openFocusVersion || !IsEffectivelyVisible || IsKeyboardFocusWithin) return;
            if (focusRecovery && RecoveryStrip.IsEffectivelyVisible && RecoveryStrip.Focus()) return;
            if (!ComposerHeading.Focus()) FormScroll.Focus();
        }, DispatcherPriority.Loaded);
        if (!focusRecovery && DataContext is BoardViewModel { CanResumeLiveDraft: true })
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
        CustomDeadlineButton.Flyout?.Hide();
        LiveRecordButton.Flyout?.Hide();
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

    private void ToggleTouchKeyboard(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow window) return;
        TextBox? fallback = DataContext is BoardViewModel { CanEditLiveDraft: true } ? LiveAssignmentEditor : null;
        _ = window.RequestTouchKeyboardToggleForEditor(fallback);
    }

    private void RevealField(Control field)
    {
        CancelBodyReveal();
        field.Focus(NavigationMethod.Tab);
        field.BringIntoView();
        QueueKeyboardReveal();
    }

    private void GoToBody(object? sender, RoutedEventArgs args) => RevealField(LiveAssignmentEditor);
    private void GoToCarryDate(object? sender, RoutedEventArgs args)
    {
        RevealField(CarryDateInput);
        if (CarryDateSection.Bounds.Height <= FormScroll.Viewport.Height) CarryDateSection.BringIntoView();
    }

    private void GoToDeadline(object? sender, RoutedEventArgs args)
    {
        RevealField(CustomDeadlineButton);
        if (DeadlineSection.Bounds.Height <= FormScroll.Viewport.Height) DeadlineSection.BringIntoView();
    }

    private void GoToTarget(object? sender, RoutedEventArgs args)
    {
        if (TargetChoices.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyEnabled) is { } target)
            RevealField(target);
    }

    private void OnCalendarOpening(object? sender, EventArgs args)
    {
        if (DataContext is not BoardViewModel model) return;

        _syncCarryCalendar = true;
        try
        {
            BringCalendar.SelectedDate = model.BringDateValue?.Year >= 2000 ? model.BringDateValue : null;
            BringCalendar.DisplayDate = BringCalendar.SelectedDate ?? model.SchoolNow.ToOffset(HomeworkQuickDeadlines.SchoolOffset).Date;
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

    private void OnDeadlineFlyoutOpening(object? sender, EventArgs args)
    {
        if (DataContext is not BoardViewModel model) return;
        if (HomeworkQuickDeadlines.TryParseDueAt(model.DueAtText, out var parsed))
        {
            var local = parsed.ToOffset(HomeworkQuickDeadlines.SchoolOffset);
            _deadlineHour = local.Hour;
            _deadlineMinute = local.Minute;
            SyncDeadlineCalendar(local.Date);
        }
        else
        {
            var tomorrow = model.SchoolNow.ToOffset(HomeworkQuickDeadlines.SchoolOffset).Date.AddDays(1);
            _deadlineHour = 18;
            _deadlineMinute = 0;
            SyncDeadlineCalendar(tomorrow);
        }
        UpdateDeadlineClockText();
    }

    private void SyncDeadlineCalendar(DateTime date)
    {
        DeadlineCalendar.SelectedDate = date;
        DeadlineCalendar.DisplayDate = date;
    }

    private void SetDeadlineClock(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string text } || text.Length != 5 || text[2] != ':' ||
            !int.TryParse(text[..2], out int hour) || !int.TryParse(text[3..], out int minute)) return;
        _deadlineHour = Math.Clamp(hour, 0, 23);
        _deadlineMinute = Math.Clamp(minute, 0, 59);
        UpdateDeadlineClockText();
    }

    private void AdjustDeadlineHour(object? sender, RoutedEventArgs args) => StepDeadline(sender, 60);
    private void AdjustDeadlineMinute(object? sender, RoutedEventArgs args) => StepDeadline(sender, 1);

    private DateTime SelectedDeadline => (DeadlineCalendar.SelectedDate ?? DeadlineCalendar.DisplayDate)
        .Date.AddHours(_deadlineHour).AddMinutes(_deadlineMinute);

    private void StepDeadline(object? sender, int unit)
    {
        if (sender is not Button { Tag: string text } || !int.TryParse(text, out int delta)) return;
        var current = SelectedDeadline;
        int minutes = delta * unit;
        // Keep the selected wall time representable in UTC at the school's offset.
        if (minutes > 0 && current > DateTime.MaxValue.AddMinutes(-minutes) ||
            minutes < 0 && current < DateTime.MinValue.Add(HomeworkQuickDeadlines.SchoolOffset).AddMinutes(-minutes)) return;
        var next = current.AddMinutes(minutes);
        _deadlineHour = next.Hour;
        _deadlineMinute = next.Minute;
        if (next.Date != current.Date) SyncDeadlineCalendar(next.Date);
        UpdateDeadlineClockText();
    }

    private void OnDeadlineDateSelected(object? sender, SelectionChangedEventArgs args) => UpdateDeadlineClockText();

    private void UpdateDeadlineClockText()
    {
        DeadlineHourText.Text = _deadlineHour.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        DeadlineMinuteText.Text = _deadlineMinute.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        ApplyDeadlineButton.Content = $"应用 · {SelectedDeadline:yyyy年M月d日 HH:mm}";
    }

    private void ApplyCustomDeadline(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel model) return;
        DateTime date = DeadlineCalendar.SelectedDate ?? DeadlineCalendar.DisplayDate;
        model.SetCustomDueAt(DateOnly.FromDateTime(date), _deadlineHour, _deadlineMinute);
        CustomDeadlineButton.Flyout?.Hide();
    }
}
