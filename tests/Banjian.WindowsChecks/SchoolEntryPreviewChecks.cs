using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private const uint DwmCloak = 13;
    private const uint DwmCloaked = 14;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, in int value, uint size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out uint value, uint size);

    private static bool CloakWindows => Environment.GetEnvironmentVariable("BANJIAN_WINDOWS_CHECKS_CLOAK") == "1";

    private static nint CloakBeforeShow(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        int enabled = 1;
        if (handle == 0 || DwmSetWindowAttribute(handle, DwmCloak, in enabled, sizeof(int)) < 0)
            throw new InvalidOperationException("Could not hide the test window before showing it.");
        AllowCloakedViewports(window);
        return handle;
    }

    [SupportedOSPlatform("windows")]
    private static int CheckEntryPreview(string output, bool preview)
    {
        string scenario = preview ? "preview" : "local";
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        const string legacyDraft = "旧版草稿仍应保留。";
        const string legacyPublication = "旧版已发布的演示作业。";
        const string legacyLostResponse = "旧版写入成功但丢失回复的物理作业。";
        string? legacyFile = null;
        byte[]? legacyContents = null;
        if (!preview)
        {
            var legacy = new HomeworkWorkspace(profile, TrialBoard.Scope, TrialBoard.Subjects, new TrialTransport(profile));
            legacy.StageText("chinese", legacyPublication);
            legacy.Submit();
            legacy.Finish();
            legacy.StageText("physics", legacyLostResponse);
            legacy.Submit();
            if (!legacy.HasPending) throw new InvalidOperationException("Expected the old trial transport to lose the physics response.");
            legacy.StageText("math", legacyDraft);
            legacy.FlushDrafts();
            legacyFile = Directory.GetFiles(Path.Combine(profile, "boards"), "*.json").Single();
            legacyContents = File.ReadAllBytes(legacyFile);
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var checks = new List<string>();
        var sizes = new List<object>();
        string? error = null;
        bool complete = false;
        MainWindow? current = null;
        var desktop = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure(() => new App
        {
            Profile = profile,
            EntryPreview = preview,
            StartupPolicy = StartupLoginPolicy.BoardOnly
        }).UsePlatformDetect().SetupWithLifetime(desktop);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                const string draft = "完成练习册第 18 页，写出推导过程。";
                var appWindow = desktop.MainWindow as MainWindow ??
                    throw new InvalidOperationException("App did not prepare the classroom window.");
                var wide = await OpenPreview(1280, 720, appWindow);
                if (preview)
                {
                    await Snapshot(wide, output, "00-pick-subject.png");
                    await Invoke(SubjectButton(wide, "物理"));
                    Require(!Named<Button>(wide, "LivePublish").IsEffectivelyEnabled &&
                            ((BoardViewModel)wide.DataContext!).LiveTargets.All(t => !t.IsSelected),
                        "A multi-group subject opens the low chooser without selecting a group", checks);
                    await Snapshot(wide, output, "00-pick-group.png");
                }
                await Invoke(SubjectButton(wide, "数学"));
                var model = (BoardViewModel)wide.DataContext!;
                Require(model.HasSingleLiveTarget && model.SingleLiveTargetDescription == "行政班" &&
                    Named<Border>(wide, "LiveSingleTarget").IsEffectivelyVisible && model.CanEditLiveDraft,
                    "The administrative class is shown on one row and is selected automatically", checks);
                var editor = Named<TextBox>(wide, "LiveAssignmentEditor");
                if (!preview)
                    Require(editor.Text == legacyDraft &&
                        model.AllCards.Single(card => card.SubjectId == "chinese").Body.EndsWith(legacyPublication, StringComparison.Ordinal) &&
                        model.AllCards.Single(card => card.SubjectId == "physics").Body.EndsWith(legacyLostResponse, StringComparison.Ordinal),
                        "The shared composer imports the legacy draft and keeps old publications including a verified lost response", checks);
                if (preview)
                {
                    var keys = Named<ItemsControl>(wide, "LiveQuickInput");
                    var words = keys.GetVisualDescendants().OfType<Button>().ToArray();
                    var switcher = Named<Button>(wide, "LiveSwitchDestination");
                    var formScroll = Named<ScrollViewer>(wide, "LiveFormScroll");
                    var bounds = BoundsIn(keys, wide);
                    Require(words.Length == 12 && words.All(w => w.Bounds.Width >= 48 && w.Bounds.Height >= 48 &&
                            bounds.Inflate(1).Contains(BoundsIn(w, wide))) &&
                            bounds.Top >= BoundsIn(formScroll, wide).Bottom - 1 &&
                            bounds.Right <= BoundsIn(switcher, wide).Left && bounds.Bottom <= BoundsIn(Named<Border>(wide, "LiveFooter"), wide).Top + 1,
                        "All twelve words are touch sized in the bottom row with switching on the right", checks);
                    formScroll.ScrollToEnd();
                    await WaitForLayout();
                    Require(formScroll.Offset.Y > 0 && BoundsIn(keys, wide) == bounds,
                        "Quick words stay in reach when scrolling the form", checks);
                    editor.Text = "甲乙丙丁";
                    editor.Focus();
                    var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().First();
                    presenter.PreeditText = "nihao";
                    presenter.PreeditTextCursorPosition = 2;
                    // The preedit guard intentionally handles Click before the ordinary Invoke helper's listener.
                    foreach (var guarded in new[] { switcher, SubjectButton(wide, "物理"), Named<Button>(wide, "PickExisting") })
                    {
                        ((IInvokeProvider)new ButtonAutomationPeer(guarded)).Invoke();
                        await WaitForLayout();
                    }
                    await Invoke(Named<Button>(wide, "LivePhraseComplete"));
                    Require(editor.IsFocused && presenter.PreeditText == "nihao" && editor.Text == "甲乙丙丁" &&
                            !model.PickingExisting && model.CanEditLiveDraft && model.ActiveSubject == "数学" &&
                            Named<TextBlock>(wide, "LiveQuickInputHint").IsEffectivelyVisible,
                        "Pending composition blocks switching, editing another assignment, choosing a subject and inserting words", checks);
                    presenter.PreeditText = null;
                    presenter.PreeditTextCursorPosition = null;
                    editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
                    var firstWord = Named<Button>(wide, "LivePhraseComplete");
                    Require(firstWord.IsFocused, "Tab moves from the body to the first quick word", checks);
                    var optionalField = Named<TextBox>(wide, "LiveOptional");
                    Control[] order = [editor, .. words, switcher, optionalField];
                    foreach (var control in order[1..^1])
                        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
                    Require(optionalField.IsFocused, "Tab continues through the words and switch to optional work", checks);
                    foreach (var control in order[2..].Reverse())
                        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab, KeyModifiers = KeyModifiers.Shift });
                    Require(firstWord.IsFocused, "Shift+Tab follows the same path in reverse", checks);
                    model.SetDockLeft(true);
                    await WaitForLayout();
                    editor.Focus();
                    editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
                    Require(switcher.IsFocused, "Left dock puts the visible destination switch first in the Tab sequence", checks);
                    switcher.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
                    Require(firstWord.IsFocused, "Left dock continues from destination to the first phrase", checks);
                    model.SetDockLeft(false);
                    await WaitForLayout();
                    model.Resize(1280, 720, true, 240);
                    await WaitForLayout();
                    firstWord = Named<Button>(wide, "LivePhraseComplete");
                    Require(firstWord.IsFocused && firstWord.GetVisualAncestors().Contains(formScroll),
                        "A shorter viewport moves quick words into the form without losing keyboard focus", checks);
                    model.Resize(1280, 720, false, 0);
                    await WaitForLayout();
                    firstWord = Named<Button>(wide, "LivePhraseComplete");
                    Require(firstWord.IsFocused && !firstWord.GetVisualAncestors().Contains(formScroll),
                        "Full height restores the focused quick word above the footer", checks);
                    editor.Focus();
                    editor.SelectionStart = 3;
                    editor.SelectionEnd = 1;
                    var action = Named<TextBlock>(wide, "QuickActionLabel");
                    Require(action.Text == "替换选中文字  「乙丙」" && editor.IsInactiveSelectionHighlightEnabled,
                        "Quick actions name and preview a reversed selection before replacing it", checks);
                    await WaitForLayout();
                    await Snapshot(wide, output, "quick-replace.png");
                    firstWord.Focus();
                    await Invoke(Named<Button>(wide, "LivePhraseComplete"));
                    Require(editor.Text == "甲完成丁" && editor.CaretIndex == 3 && editor.IsFocused,
                        "Quick input replaces a reversed selection and leaves the caret after the word", checks);
                    editor.Undo();
                    Require(editor.Text == "甲乙丙丁", "Undo restores the original selected text in one step", checks);
                    editor.Redo();
                    foreach (var name in new[] { "LiveOptional", "LiveBring" })
                    {
                        editor.SelectAll();
                        var field = Named<TextBox>(wide, name);
                        Require(field.Focus() && editor.SelectionStart == editor.SelectionEnd && action.Text == "插入正文",
                            $"{name} clears the previous body selection", checks);
                        await Invoke(firstWord);
                        Require(editor.Text == "甲完成丁完成" && string.IsNullOrEmpty(field.Text),
                            $"A shortcut from {name} cannot silently replace a prior selection", checks);
                        editor.Undo();
                    }
                    editor.CaretIndex = 3;
                    await Invoke(Named<Button>(wide, "LivePhraseNewline"));
                    Require(editor.Text?.Replace("\r\n", "\n") == "甲完成\n丁", "Newline inserts at the active caret", checks);
                    await Invoke(switcher);
                    Require(!model.CanPublishLive && !editor.IsEffectivelyVisible && SubjectButton(wide, "数学").IsFocused,
                        "Switching reopens the low subject picker without submitting", checks);
                    await Invoke(SubjectButton(wide, "数学"));
                    Require(editor.IsEffectivelyVisible && editor.Text?.Replace("\r\n", "\n") == "甲完成\n丁",
                        "Re-selecting the subject restores all text", checks);
                }
                editor.Text = draft;
                await WaitForLayout();
                Require(model.EditorText == draft && !model.CanPublishLive &&
                    !Named<Button>(wide, "LivePublish").IsEffectivelyEnabled,
                    "An otherwise valid local assignment can be edited while school publication is disabled", checks);
                await Snapshot(wide, output, $"01-{scenario}-1280x720.png");
                var writingArea = Named<ScrollViewer>(wide, "LiveFormScroll");
                writingArea.ScrollToEnd();
                editor.SelectionStart = 1;
                editor.SelectionEnd = 3;
                await WaitForLayout();
                double writingY = writingArea.Offset.Y;
                await Invoke(Named<Button>(wide, "PickExisting"));
                Require(model.PickingExisting && model.EditOptions.Any(row => row.Card.Subject == "物理" &&
                        row.Label.Contains("走班 A 组")) && !editor.IsEffectivelyVisible,
                    "The right-side picker identifies the original course group", checks);
                await Snapshot(wide, output, $"12-{scenario}-existing.png");
                var choices = Named<ScrollViewer>(wide, "ExistingScroll");
                var later = Named<Button>(wide, "LaterEdits");
                var earlier = Named<Button>(wide, "EarlierEdits");
                Require(later.Focus(), "Keyboard can reach the next group of existing publications", checks);
                await Invoke(later);
                Require(choices.Offset.Y > 0, "Lower controls can scroll to the remaining publications", checks);
                while (later.IsEnabled)
                {
                    double previousY = choices.Offset.Y;
                    await Invoke(later);
                    Require(choices.Offset.Y > previousY, "Paging continues towards the last publication", checks);
                }
                Require(earlier.IsFocused, "The last page transfers focus to the enabled paging action", checks);
                double listY = choices.Offset.Y;
                await Invoke(Named<Button>(wide, "ReturnToEntry"));
                Require(Math.Abs(writingArea.Offset.Y - writingY) < 1 && editor.SelectionStart == 1 &&
                    editor.SelectionEnd == 3 && editor.Text == draft && Named<Button>(wide, "PickExisting").IsFocused,
                    "Returning to the same draft restores its scroll, text selection and opening action", checks);
                await Invoke(Named<Button>(wide, "PickExisting"));
                Require(Math.Abs(choices.Offset.Y - listY) < 1, "Reopening the same publication list restores its scroll", checks);
                Require(earlier.Focus(), "Keyboard can return to previous publications", checks);
                while (earlier.IsEnabled)
                {
                    double previousY = choices.Offset.Y;
                    await Invoke(earlier);
                    Require(choices.Offset.Y < previousY, "Paging returns towards the first publication", checks);
                }
                Require(later.IsFocused && choices.Offset.Y < 1, "Lower controls can return to the first publication", checks);
                Require(model.Back() && !model.PickingExisting && model.EntryOpen && model.EditorText == draft,
                    "Back from existing items leaves the original draft open", checks);
                await WaitForLayout();
                await Invoke(Named<Button>(wide, "LiveCloseEditor"));
                Require(!model.ShowLiveComposer, "The composer can be collapsed in the same window", checks);

                var physics = model.AllCards.Single(card => card.SubjectId == "physics");
                Button PhysicsCard() => wide.GetVisualDescendants().OfType<Button>().First(button =>
                    button.Command == model.OpenCardCommand && button.CommandParameter is BoardCard card &&
                    card.SubjectId == physics.SubjectId && button.IsEffectivelyVisible);
                await Invoke(PhysicsCard());
                Require(model.IsEditingBoardCard && model.LiveComposerHeading == "修改作业 · 物理" &&
                    model.SingleLiveTargetLabel == "物理 A 组" && !model.ShowLiveSubjectPicker && !model.ShowLiveTargetPicker &&
                    editor.Text == physics.Body && model.BringDateText == "2026-12-01",
                    "The homework card opens the shared editor with its original body and fixed course group", checks);
                const string corrected = "更新实验记录，并保留图表中的原始读数。";
                editor.Text = corrected;
                await Invoke(Named<Button>(wide, "LiveCloseEditor"));
                Require(model.AllCards.Single(card => card.SubjectId == "physics") == physics,
                    "Collapsing the card editor keeps the original on the board", checks);
                Require(ReferenceEquals(wide.FocusManager?.GetFocusedElement(), PhysicsCard()),
                    "Closing the editor returns focus to the same board card", checks);
                await Invoke(PhysicsCard());
                Require(editor.Text == corrected && model.CanPublishLive && model.LivePublishLabel == "保存修改",
                    "Reopening the same card resumes its own draft", checks);
                await Snapshot(wide, output, $"04-{scenario}-card-edit.png");
                await Invoke(Named<Button>(wide, "LivePublish"));
                var savedPhysics = model.AllCards.Single(card => card.SubjectId == "physics");
                Require(!model.ShowLiveComposer && savedPhysics == (physics with { Body = corrected }),
                    "Saving replaces the existing board item while preserving its original metadata", checks);
                Require(ReferenceEquals(wide.FocusManager?.GetFocusedElement(), PhysicsCard()),
                    "Saving returns focus to the replacement card even after the board rebuilds", checks);
                var recreated = preview ? SchoolEntryPreview.CreateBoard(profile) : new BoardViewModel(profile);
                var separate = preview ? new BoardViewModel(profile) : SchoolEntryPreview.CreateBoard(profile);
                Require(recreated.AllCards.Single(card => card.SubjectId == "physics") == savedPhysics &&
                    separate.AllCards.Single(card => card.SubjectId == "physics").Body != corrected,
                    "The edit persists on reopen and stays in its original local or preview profile mode", checks);

                Button PhysicsAction(string id) => wide.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == id &&
                    button.CommandParameter is BoardCard card && card.SubjectId == physics.SubjectId);
                var history = PhysicsAction("HomeworkHistoryAction");
                var pencil = PhysicsAction("HomeworkEditAction");
                Require(history.Bounds.Width >= 44 && history.Bounds.Height >= 44 &&
                    pencil.Bounds.Width >= 44 && pencil.Bounds.Height >= 44 &&
                    pencil.GetVisualParent() == history.GetVisualParent(),
                    "Edit and history are separate sibling touch targets in the assignment header", checks);
                await Invoke(history);
                Require(model.HistoryOpen && !model.ShowLiveComposer && model.HistoryRows is [{ IsCurrent: true }] &&
                    model.HistoryBody.Contains(corrected, StringComparison.Ordinal) &&
                    model.HistoryStatus.Contains("只保留当前版本", StringComparison.Ordinal),
                    "Local history opens the saved assignment current version and discloses the absence of earlier records", checks);
                var historyBack = BoundsIn(Named<Button>(wide, "CloseHomeworkHistory"), wide);
                Require(!wide.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "HistoryVersions" && list.IsEffectivelyVisible)
                        && wide.ClientSize.Height - historyBack.Bottom < 80 &&
                        (model.DockLeft ? historyBack.Left : wide.ClientSize.Width - historyBack.Right) < 70,
                    "Single-version history reclaims the list column and keeps Back in the preferred lower corner", checks);
                await Snapshot(wide, output, $"05-{scenario}-card-history.png");
                await Invoke(Named<Button>(wide, "CloseHomeworkHistory"));
                Require(!model.HistoryOpen && ReferenceEquals(wide.FocusManager?.GetFocusedElement(), PhysicsAction("HomeworkHistoryAction")),
                    "Closing history returns focus to its exact assignment history action", checks);
                await Invoke(PhysicsAction("HomeworkEditAction"));
                Require(model.ShowLiveComposer && model.IsEditingBoardCard && !model.HistoryOpen && editor.Text == corrected,
                    "The pencil and the card body open the same prefilled assignment editor", checks);
                await Invoke(Named<Button>(wide, "LiveCloseEditor"));
                Require(ReferenceEquals(wide.FocusManager?.GetFocusedElement(), PhysicsAction("HomeworkEditAction")),
                    "Closing a session opened by the pencil returns focus to the pencil", checks);
                wide.Close();

                var narrow = await OpenPreview(840, 600);
                model = (BoardViewModel)narrow.DataContext!;
                if (model.ActiveSubject != "数学")
                    await Invoke(SubjectButton(narrow, "数学"));
                Require(Named<TextBox>(narrow, "LiveAssignmentEditor").Text == draft,
                    "A new window and view model restore the original draft from the local profile", checks);
                if (preview)
                {
                    await Invoke(Named<Button>(narrow, "LiveCloseEditor"));
                    await Invoke(Named<Button>(narrow, "BoardNextDate"));
                    await Invoke(Named<Button>(narrow, "OpenEntry"));
                    if (model.ActiveSubject != "数学")
                        await Invoke(SubjectButton(narrow, "数学"));
                    Require(string.IsNullOrEmpty(Named<TextBox>(narrow, "LiveAssignmentEditor").Text),
                        "The next board date does not reuse the original math draft", checks);

                    await Invoke(Named<Button>(narrow, "LiveCloseEditor"));
                    await Invoke(Named<Button>(narrow, "BoardToday"));
                    await Invoke(Named<Button>(narrow, "OpenEntry"));
                    if (model.ActiveSubject != "数学")
                        await Invoke(SubjectButton(narrow, "数学"));
                    Require(Named<TextBox>(narrow, "LiveAssignmentEditor").Text == draft,
                        "Returning to the original board date restores its own draft", checks);
                }

                await Invoke(SubjectButton(narrow, "物理"));
                var targets = model.LiveTargets.Select(row => row.Scope).ToArray();
                Require(model.HasMultipleLiveTargets && targets.Length == 2 &&
                    targets.Any(target => target.Contains("A", StringComparison.Ordinal)) &&
                    targets.Any(target => target.Contains("B", StringComparison.Ordinal)) &&
                    model.LiveTargets.All(row => !row.IsSelected) && !model.CanEditLiveDraft,
                    "Physics A and B are both offered and no course group is chosen automatically", checks);
                await Snapshot(narrow, output, $"02-{scenario}-840x600.png");
                await Invoke(Target(narrow, targets.Single(target => target.Contains("B", StringComparison.Ordinal))));
                Require(model.CanEditLiveDraft && model.LiveTargets.Single(row => row.IsSelected).Scope.Contains("B", StringComparison.Ordinal),
                    "Explicitly choosing a course group opens its own editable draft", checks);
                var narrowEditor = Named<TextBox>(narrow, "LiveAssignmentEditor");
                var heading = Named<TextBlock>(narrow, "LiveBodyHeading");
                var form = Named<ScrollViewer>(narrow, "LiveFormScroll");
                await WaitForNotice(() => BodyPreviewVisible(form, heading, narrowEditor));
                Require(!narrowEditor.IsFocused,
                    "Choosing a course group reveals the editor heading and writing area without moving focus into the text box", checks);
                await Snapshot(narrow, output, $"03-{scenario}-840x600-group-b.png");
                if (legacyFile is not null && legacyContents is not null)
                {
                    await Invoke(SubjectButton(narrow, "数学"));
                    Named<TextBox>(narrow, "LiveAssignmentEditor").Text = "";
                    await Invoke(Named<Button>(narrow, "LiveCloseEditor"));
                    narrow.Close();

                    var reopened = await OpenPreview(840, 600);
                    await Invoke(SubjectButton(reopened, "数学"));
                    Require(string.IsNullOrEmpty(Named<TextBox>(reopened, "LiveAssignmentEditor").Text) &&
                        File.ReadAllBytes(legacyFile).SequenceEqual(legacyContents),
                        "Clearing the migrated draft stays cleared after restart and leaves the legacy file unchanged", checks);
                }
                complete = true;
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                current?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    success = complete && error is null, checks, sizes, error
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return complete && error is null ? 0 : 1;

        async Task<MainWindow> OpenPreview(int width, int height, MainWindow? existing = null)
        {
            var window = existing ?? new MainWindow(BoardPresentation.Spread)
            {
                DataContext = preview ? SchoolEntryPreview.CreateBoard(profile) : new BoardViewModel(profile)
            };
            var model = (BoardViewModel)window.DataContext!;
            window.Width = width;
            window.Height = height;
            nint handle = CloakBeforeShow(window);
            current = window;
            window.Show();
            await WaitForLayout();
            var expected = new Size(width, height);
            await FitCloakedClientArea(window, handle, expected);
            RequireClientSize(window, expected);
            Require(window.TryGetPlatformHandle()?.Handle == handle,
                $"Native Windows window measures {width}×{height} DIP", checks);
            Require(DwmGetWindowAttribute(handle, DwmCloaked, out uint cloak, sizeof(uint)) == 0 &&
                (cloak & 1) != 0 && GetForegroundWindow() != handle,
                $"The {width}×{height} test window stays hidden and does not activate", checks);
            sizes.Add(WindowSize(window));
            if (preview)
            {
                Require(model.SyncLabel == "录入预览" && window.GetVisualDescendants().OfType<TextBlock>()
                    .Any(label => label.IsEffectivelyVisible && label.Text == "录入预览"),
                    $"The preview status is shown at {width}×{height}", checks);
                Require(!model.OpenNoticeConnectionCommand.CanExecute(null) && !model.ConnectNoticesCommand.CanExecute(null),
                    $"The preview keeps school connection unavailable at {width}×{height}", checks);
            }
            else
            {
                Require(!model.NoticeConnectionActive && model.AllCards.Count == 6 &&
                    model.OpenNoticeConnectionCommand.CanExecute(null) && model.ConnectNoticesCommand.CanExecute(null),
                    $"The unbound classroom keeps the sample board and allows school connection at {width}×{height}", checks);
            }
            await Invoke(Named<Button>(window, "OpenEntry"));
            var surface = Named<Border>(window, "LiveEntrySurface");
            Require(model.ShowLiveComposer && surface.IsEffectivelyVisible &&
                window.FindControl<Border>("EntrySurface") is null,
                $"The entry button opens the new same-window composer with the legacy editor removed at {width}×{height}", checks);
            await WaitForNotice(() => !window.IsQuickEntryAnimating);
            Require(surface.TranslatePoint(default, window) is { X: >= 0, Y: >= 0 } &&
                surface.TranslatePoint(new Point(surface.Bounds.Width, surface.Bounds.Height), window) is { } bottom &&
                bottom.X <= width + 1 && bottom.Y <= height + 1,
                $"The new composer fits within the {width}×{height} window", checks);
            return window;
        }
    }
}
