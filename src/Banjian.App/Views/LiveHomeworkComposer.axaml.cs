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
    private int _openFocusVersion;
    private (BoardReadingScope Scope, string[] Ids, double Offset)? _pickerPosition;
    private (SchoolEntryScope Scope, string SubjectId, string TargetId)? _draftBeforePicker;
    private double _draftScrollY;
    private int _quickLayoutVersion;
    private TextPresenter? _quickInputPreedit;
    private bool _syncCarryCalendar;
    private int _deadlineHour = 18;
    private int _deadlineMinute;

    public LiveHomeworkComposer()
    {
        InitializeComponent();
        _bodyRevealMotion = new MotionProgress(ApplyBodyReveal);
        InitializeBodyReveal();
        ComposerFooter.SizeChanged += OnKeyboardChromeChanged;
        DockedKeys.SizeChanged += OnKeyboardChromeChanged;
        RecoveryStrip.SizeChanged += OnKeyboardChromeChanged;
        SchoolEditRecoveryStrip.SizeChanged += OnKeyboardChromeChanged;
        ExistingScroll.ScrollChanged += (_, _) =>
        {
            double end = ExistingScroll.Extent.Height - ExistingScroll.Viewport.Height;
            bool wasPrevious = PreviousEdits.IsFocused;
            bool wasNext = NextEdits.IsFocused;
            ExistingPaging.IsVisible = end > 1;
            PreviousEdits.IsEnabled = ExistingScroll.Offset.Y > 1;
            NextEdits.IsEnabled = ExistingScroll.Offset.Y < end - 1;
            if (!ReturnToEntry.IsEffectivelyVisible || (!wasPrevious && !wasNext)) return;
            if (!ExistingPaging.IsVisible) ReturnToEntry.Focus(NavigationMethod.Tab);
            else if (wasPrevious && !PreviousEdits.IsEnabled) NextEdits.Focus(NavigationMethod.Tab);
            else if (wasNext && !NextEdits.IsEnabled) PreviousEdits.Focus(NavigationMethod.Tab);
        };
        AddHandler(PointerPressedEvent, GuardQuickWordPointer, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, GuardQuickWordPointer, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, GuardComposingEditor, RoutingStrategies.Tunnel);
        LiveAssignmentEditor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty ||
                e.Property == TextBox.TextProperty) UpdateQuickAction();
        };
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox field && field != LiveAssignmentEditor) CollapseBodySelection();
            QueueKeyboardReveal();
        }, RoutingStrategies.Bubble);
        AddHandler(LostFocusEvent, (_, _) =>
        {
            ClearQuickInputHint();
            QueueKeyboardReveal();
        }, RoutingStrategies.Bubble);
        QuickInputGroups.ItemsSource = new QuickWord[]
        {
            new("完成", "完成", "LivePhraseComplete"), new("预习", "预习"), new("复习", "复习"),
            new("背诵", "背诵"), new("订正", "订正"), new("↵ 换行", Environment.NewLine, "LivePhraseNewline"),
            new("课本", "课本"), new("练习册", "练习册"), new("第", "第"), new("至", "至"),
            new("页", "页"), new("题", "题")
        };
        PropertyChanged += (_, args) =>
        {
            if (args.Property == MaxHeightProperty || args.Property == WidthProperty ||
                args.Property == HorizontalAlignmentProperty) PlaceQuickKeys();
        };
    }

    private void PlaceQuickKeys()
    {
        // A single set of buttons keeps the same focus, commands and IME guards in both layouts.
        DockPanel.SetDock(SwitchDestination, HorizontalAlignment == Avalonia.Layout.HorizontalAlignment.Left
            ? Dock.Left : Dock.Right);
        var host = MaxHeight >= 520 && Width >= 550 ? DockedKeys : InlineKeys;
        if (QuickKeys.Parent == host) return;
        int version = ++_quickLayoutVersion;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var previous = QuickKeys.IsKeyboardFocusWithin ? focus?.GetFocusedElement() as Button : null;
        var word = previous?.DataContext as QuickWord;
        (QuickKeys.Parent as Panel)?.Children.Remove(QuickKeys);
        host.Children.Add(QuickKeys);
        if (previous is null) return;

        // Reattaching an ItemsControl may recreate its buttons. Match the word, not a stale visual.
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _quickLayoutVersion || !QuickKeys.IsEffectivelyVisible ||
                focus?.GetFocusedElement() is { } current && current != previous && current != FormScroll) return;
            var target = previous == SwitchDestination ? SwitchDestination :
                QuickInputGroups.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => ReferenceEquals(button.DataContext, word));
            if (target?.Focus(NavigationMethod.Tab) == true) target.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void SwitchLiveDestination(object? sender, RoutedEventArgs args)
    {
        GuardDestinationChange(sender, args);
        if (args.Handled || DataContext is not BoardViewModel model) return;
        CancelBodyReveal();
        model.ChooseLiveDestination();
        if (model.ShowLiveWriting) return;
        FormScroll.ScrollToHome();
        var choices = model.HasMultipleLiveTargets ? TargetChoices : SubjectChoices;
        var current = choices.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("selected"));
        current?.Focus(NavigationMethod.Tab);
    }

    private void EarlierEdits(object? sender, RoutedEventArgs args) => ExistingScroll.PageUp();
    private void LaterEdits(object? sender, RoutedEventArgs args) => ExistingScroll.PageDown();

    internal void SwitchExistingPicker(bool show)
    {
        CancelBodyReveal();
        if (DataContext is not BoardViewModel model) return;
        if (show)
        {
            _draftBeforePicker = model.EditableLiveSelection;
            _draftScrollY = FormScroll.Offset.Y;
            // Capture the list identity before a change of date or permissions can close the picker.
            string[] ids = model.EditOptions.Select(row => row.Card.RecordId).ToArray();
            double offset = _pickerPosition is { } saved && saved.Scope == model.ReadingScope &&
                saved.Ids.SequenceEqual(ids) ? saved.Offset : 0;
            _pickerPosition = (model.ReadingScope, ids, offset);
        }
        else if (_pickerPosition is { } position)
            _pickerPosition = (position.Scope, position.Ids, ExistingScroll.Offset.Y);
        int version = ++_openFocusVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _openFocusVersion || !IsEffectivelyVisible || DataContext != model ||
                model.PickingExisting != show || model.IsEditingBoardCard) return;
            if (show)
            {
                ExistingScroll.Offset = new Vector(0, _pickerPosition?.Offset ?? 0);
            }
            else if (_draftBeforePicker is { } draft && model.EditableLiveSelection == draft)
                WriteBodyOffset(_draftScrollY);
            if (!(show ? ReturnToEntry : PickExisting).Focus()) FormScroll.Focus();
        }, DispatcherPriority.Loaded);
    }

    internal void Open(bool focusRecovery = false)
    {
        if (DataContext is BoardViewModel { PickingExisting: true })
        {
            SwitchExistingPicker(true);
            return;
        }
        PlaceQuickKeys();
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
        if (!focusRecovery && DataContext is BoardViewModel model && (model.CanResumeLiveDraft || model.ShowTemporaryItems))
            QueueBodyReveal(animate: false);
    }

    internal void Close()
    {
        CollapseBodySelection();
        foreach (var field in this.GetVisualDescendants().OfType<ClassroomTextBox>()) field.ContextFlyout?.Hide();
        _openFocusVersion++;
        _pickerPosition = null;
        _draftBeforePicker = null;
        CancelBodyReveal();
        _keyboardFocus = null;
        ObserveKeyboardCaret(null);
        ResetFloatingKeyboardSpace();
        DestinationButton.Flyout?.Hide();
        BringCalendarButton.Flyout?.Hide();
        CustomDeadlineButton.Flyout?.Hide();
        LiveRecordButton.Flyout?.Hide();
    }

    internal void FocusTrashCancel()
    {
        CancelBodyReveal();
        Dispatcher.UIThread.Post(() =>
        {
            if (TrashCancel.IsEffectivelyVisible && TrashCancel.IsEffectivelyEnabled)
                TrashCancel.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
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

    private static TextPresenter? GetPreedit(TextBox editor) =>
        editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault(presenter => presenter.PreeditText is { Length: > 0 });

    private TextPresenter? GetActivePreedit() => IsKeyboardFocusWithin &&
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox editor ? GetPreedit(editor) : null;

    private void GuardQuickWordPointer(object? sender, PointerEventArgs args)
    {
        if (args.Source is not Visual source || GetActivePreedit() is not { } presenter ||
            !source.GetSelfAndVisualAncestors().OfType<Button>().Any(button =>
                button == SwitchDestination || button.Classes.Contains("form-word") || button.Classes.Contains("picker")))
            return;

        // Avalonia can assign focus on mouse-down or touch-up, before the button's Click.
        ShowQuickInputHint(presenter);
        args.Handled = true;
    }

    private void GuardDestinationChange(object? sender, RoutedEventArgs args)
    {
        if (GetActivePreedit() is not { } presenter) return;
        ShowQuickInputHint(presenter);
        args.Handled = true;
    }

    private void GuardComposingEditor(object? sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Escape or Key.Tab)) return;
        if (args.Source is TextBox editor && GetPreedit(editor) is { } presenter)
        {
            if (args.Key == Key.Tab) ShowQuickInputHint(presenter);
            args.Handled = true;
            return;
        }
        // Keep one Tab order even while the toolbar is physically below the other fields.
        // Its buttons opt out of the default tab sequence so they are not visited twice.
        if (args.Key != Key.Tab || args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) ||
            !QuickKeys.IsEffectivelyVisible || args.Source is not Control current ||
            (current != LiveAssignmentEditor && current != OptionalEditor && !QuickKeys.IsKeyboardFocusWithin)) return;

        var sequence = new List<Control> { LiveAssignmentEditor };
        bool switchFirst = DockPanel.GetDock(SwitchDestination) == Dock.Left;
        if (switchFirst) sequence.Add(SwitchDestination);
        sequence.AddRange(QuickInputGroups.GetVisualDescendants().OfType<Button>());
        if (!switchFirst) sequence.Add(SwitchDestination);
        sequence.Add(OptionalEditor);
        sequence.RemoveAll(control => !control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || !control.Focusable);
        int index = sequence.IndexOf(current);
        if (index < 0) return;
        int next = index + (args.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
        if (next >= 0 && next < sequence.Count)
            args.Handled = sequence[next].Focus(NavigationMethod.Tab);
    }

    private void UpdateQuickAction()
    {
        string selected = LiveAssignmentEditor.SelectedText;
        string action = selected.Length == 0 ? "插入正文" : "替换选中文字";
        if (selected.Length > 60)
        {
            var words = new System.Globalization.StringInfo(selected);
            if (words.LengthInTextElements > 60) selected = words.SubstringByTextElements(0, 60) + "…";
        }
        QuickActionLabel.Classes.Set("replacing", selected.Length > 0);
        QuickActionLabel.Text = selected.Length == 0 ? action :
            $"{action}  「{selected.ReplaceLineEndings(" ↵ ")}」";
        Avalonia.Automation.AutomationProperties.SetName(QuickInputGroups, action);
    }

    private void CollapseBodySelection()
    {
        if (LiveAssignmentEditor.SelectionStart == LiveAssignmentEditor.SelectionEnd ||
            GetPreedit(LiveAssignmentEditor) is not null) return;
        LiveAssignmentEditor.SelectionStart = LiveAssignmentEditor.SelectionEnd;
    }

    private void InsertWord(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel { CanEditLiveDraft: true } || !LiveAssignmentEditor.IsEffectivelyEnabled ||
            LiveAssignmentEditor.IsReadOnly || sender is not Button { Tag: string word }) return;
        if ((GetActivePreedit() ?? GetPreedit(LiveAssignmentEditor)) is { } presenter)
        {
            ShowQuickInputHint(presenter);
            return;
        }

        ClearQuickInputHint();
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox field && field != LiveAssignmentEditor)
            CollapseBodySelection();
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

    private void EditComparisonDeadline(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel { ShowComparisonDeadlineWarning: true, HasLiveJob: false } model) return;
        model.CloseEntryCommand.Execute(null);
        Dispatcher.UIThread.Post(() =>
        {
            if (DataContext == model && model.Editing && model.ShowRegularComposer) GoToDeadline(sender, args);
        }, DispatcherPriority.Loaded);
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
