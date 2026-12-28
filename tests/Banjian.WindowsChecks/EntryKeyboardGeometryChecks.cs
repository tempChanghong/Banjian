using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static async Task SimulateInputPane(MainWindow window, Rect? area, InputPaneState? state = null)
    {
        typeof(MainWindow).GetMethod("InputPaneChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [null, new InputPaneStateEventArgs(state ?? (area is null ? InputPaneState.Closed : InputPaneState.Open),
                null, area ?? default)]);
        await WaitForLayout();
    }

    private static bool KeyboardActionsFit(MainWindow window, double top)
    {
        var buttons = new[] { "LiveShowDestination", "LiveGoToBringDate", "LiveRetryDraftWrite",
            "LiveToggleKeyboard", "LiveCloseEditor", "LivePublish" }
            .Select(id => BoundsIn(Named<Button>(window, id), window)).OrderBy(b => b.Left).ToArray();
        return buttons.All(b => b.Width >= 43.9 && b.Height >= 43.9 && b.Left >= 0 && b.Top >= 0 &&
            b.Right <= window.ClientSize.Width + 1 && b.Bottom <= top + 1) &&
            buttons.Zip(buttons.Skip(1)).All(pair => pair.First.Right <= pair.Second.Left + 1);
    }

    [SupportedOSPlatform("windows")]
    private static int CheckEntryKeyboardGeometry(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var checks = new List<string>();
        nint foreground = GetForegroundWindow();
        string? failure = "Input pane checks did not finish.";
        MainWindow? window = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var model = SchoolEntryPreview.CreateBoard(profile);
                window = new MainWindow(BoardPresentation.Spread)
                {
                    DataContext = model, Width = 840, Height = 600, AnimationPreference = () => false
                };
                var handle = CloakBeforeShow(window);
                window.Show();
                await WaitForLayout();
                Require(DwmGetWindowAttribute(handle, DwmCloaked, out uint cloaked, sizeof(uint)) >= 0 && cloaked != 0,
                    "The Win32 test window is cloaked", checks);

                window.AnimationPreference = () => true;
                await InputPane(new Rect(0, 400, 200, 200));
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.EntryOpen && !window.CanAnimate && !window.IsQuickEntryAnimating,
                    "The editor opens directly while a visible keyboard occupies the window", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                Require(!window.IsQuickEntryAnimating && Named<Image>(window, "QuickEntryExit").Source is null &&
                    !Named<Border>(window, "QuickEntryScrim").IsHitTestVisible,
                    "Closing with the keyboard up leaves no exit image or pointer shield", checks);
                await InputPane(null);
                Require(window.CanAnimate, "Closing the keyboard restores the window animation preference", checks);
                window.AnimationPreference = () => false;
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                var editor = Named<TextBox>(window, "LiveAssignmentEditor");
                var form = Named<ScrollViewer>(window, "LiveFormScroll");
                var footer = Named<Border>(window, "LiveFooter");
                var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().First();
                const string draft = "完成课本第 5 题，标明计算步骤。";
                editor.Text = draft;
                Require(editor.Focus(), "The entry editor receives in-window focus", checks);
                editor.CaretIndex = 1;
                editor.BringIntoView();
                await WaitForLayout();

                Rect caret = Caret();
                var baseline = new { form.Offset, form.Viewport };
                var corner = new Rect(0, window.ClientSize.Height - 320, 32, 320);
                await InputPane(corner);
                Require(model.LiveComposerMargin.Bottom == 0 && form.Viewport == baseline.Viewport && form.Offset == baseline.Offset,
                    "A bottom-aligned keyboard outside the right-docked entry sheet leaves its viewport and offset alone", checks);

                var floating = new Rect(caret.X - 6, caret.Y - 9, 240, caret.Height + 54);
                Require(floating.Bottom < window.ClientSize.Height - 1 && floating.Intersects(caret),
                    "The floating fixture initially hides the actual caret line", checks);
                var distant = floating.WithX(window.ClientSize.Width - 200);
                await InputPane(distant);
                Require(model.LiveComposerMargin.Bottom == 0 && form.Viewport == baseline.Viewport && form.Offset == baseline.Offset,
                    "A floating keyboard away from the active line leaves its viewport and offset alone", checks);

                await InputPane(floating);
                Require(!floating.Intersects(Caret()) && CaretInsideForm() && model.LiveComposerMargin.Bottom == 0 &&
                        form.Viewport == baseline.Viewport && editor.Text == draft && editor.CaretIndex == 1 && editor.IsFocused,
                    "A floating keyboard over the active line scrolls it to a visible area without compressing the sheet or moving input", checks);

                var unchanged = form.Offset;
                editor.ContextFlyout!.ShowAt(editor);
                await WaitForLayout();
                var menu = BoundsIn((StackPanel)((Flyout)editor.ContextFlyout).Content!, window);
                Require(new Rect(window.ClientSize).Contains(menu) && !menu.Intersects(floating) &&
                    !menu.Intersects(Caret()) && editor.IsFocused && form.Offset == unchanged,
                    "The edit menu stays inside the window, clear of the caret and floating keyboard", checks);
                await Snapshot(window, output, "selection-menu.png");
                editor.ContextFlyout.Hide();
                await InputPane(floating);
                Require(form.Offset == unchanged && editor.CaretIndex == 1 && editor.IsFocused,
                    "Repeating the same geometry after the visible line moved does not scroll again", checks);

                form.Offset = baseline.Offset;
                await WaitForLayout();
                Require(floating.Intersects(Caret()), "Manual scrolling can intentionally return to the covered text", checks);
                var manualOffset = form.Offset;
                await InputPane(floating);
                Require(form.Offset == manualOffset && editor.IsFocused,
                    "An identical input-pane notification does not take over a manual scroll", checks);

                await InputPane(null);
                const string multipleLines = "第一行计算。\n第二行说明。\n第三行验算。";
                editor.Text = multipleLines;
                editor.CaretIndex = 0;
                editor.BringIntoView();
                await WaitForLayout();
                int second = multipleLines.IndexOf('\n') + 1;
                Rect secondLine = presenter.TextLayout.HitTestTextPosition(second).TransformToAABB(presenter.TransformToVisual(window)!.Value);
                var compositionPane = new Rect(secondLine.Left - 5, secondLine.Top + 2, 240, secondLine.Height + 20);
                var beforePreedit = form.Offset;
                await InputPane(compositionPane);
                Require(form.Offset == beforePreedit && !compositionPane.Intersects(Caret()),
                    "A floating keyboard over a different row does not scroll the active row", checks);
                editor.CaretIndex = second;
                presenter.PreeditText = "nihao";
                presenter.PreeditTextCursorPosition = 2;
                await WaitForLayout();
                Require(form.Offset != beforePreedit && !compositionPane.Intersects(Caret()) && CaretInsideForm() && editor.IsFocused &&
                        editor.CaretIndex == second && editor.Text == multipleLines && presenter.PreeditText == "nihao" &&
                        presenter.PreeditTextCursorPosition == 2,
                    "When the active row moves under a floating pane, the Pinyin preedit and insertion point move into view together without a commit", checks);
                presenter.PreeditText = null;
                presenter.PreeditTextCursorPosition = null;
                editor.Text = draft;

                double entryWidth = model.LiveComposerWidth;
                Rect docked = new(window.ClientSize.Width - entryWidth, window.ClientSize.Height - 240, entryWidth, 240);
                await InputPane(docked);
                Point? footerBottom = footer.TranslatePoint(new(0, footer.Bounds.Height), window);
                Require(model.LiveComposerMargin.Bottom == 240 && footerBottom is { } point && Math.Abs(point.Y - docked.Top) <= 2 &&
                        CaretInsideForm() && !docked.Intersects(Caret()) && editor.IsFocused && editor.Text == draft,
                    "The docked keyboard remains flush with the footer, and the line and draft stay visible", checks);

                await InputPane(docked, InputPaneState.Closed);
                Require(model.LiveComposerMargin.Bottom == 0 && editor.IsFocused && editor.Text == draft &&
                        GetForegroundWindow() == foreground, "A closed notice carrying stale coordinates restores the layout without changing focus or the foreground", checks);

                await ResizeTestViewport(window, 1280, 880, cloaked: true);
                editor.CaretIndex = 1;
                editor.BringIntoView();
                await WaitForLayout();
                Rect wideCaret = Caret();
                Point wideForm = form.TranslatePoint(default, window)!.Value;
                var widePane = AlignToScreenPixels(new Rect(wideCaret.X - 6, wideForm.Y, 240, wideCaret.Bottom - wideForm.Y + 20));
                await InputPane(widePane);
                Require(Caret().Top >= widePane.Bottom && CaretInsideForm() && editor.IsFocused && model.LiveComposerMargin.Bottom == 0,
                    "The wide form clears the active line below a floating keyboard when the upper side has no room", checks);

                await InputPane(null);
                form.ScrollToHome();
                await WaitForLayout();
                var originalExtent = form.Extent;
                wideCaret = Caret();
                widePane = AlignToScreenPixels(new Rect(wideCaret.X - 6, wideForm.Y, 240, wideCaret.Bottom - wideForm.Y + 20));
                Require(form.Offset.Y == 0 && widePane.Intersects(wideCaret),
                    "The floating fixture at the top of the form has no reverse scroll travel", checks);
                await InputPane(widePane);
                Require(Caret().Top >= widePane.Bottom && CaretInsideForm() && editor.IsFocused &&
                        model.LiveComposerMargin.Bottom == 0 && form.Extent.Height > originalExtent.Height,
                    "A covered row at the top gains only the extra space it needs to clear the floating keyboard", checks);
                double fullHeight = form.Viewport.Height;
                footer.MinHeight = footer.Bounds.Height + 42;
                await WaitForLayout();
                Require(form.Viewport.Height < fullHeight - 30, "A taller footer shortens the floating keyboard viewport", checks);
                footer.ClearValue(Control.MinHeightProperty);
                await WaitForLayout();
                Require(Math.Abs(form.Viewport.Height - fullHeight) <= 1 && CaretInsideForm() &&
                        !widePane.Intersects(Caret()) && editor.IsFocused,
                    "A shrinking footer releases the viewport while the same floating keyboard and caret stay active", checks);
                var optional = Named<TextBox>(window, "LiveOptional");
                Require(optional.Focus(), "Focus can move from the body to the optional text", checks);
                await WaitForLayout();
                var optionalPresenter = optional.GetVisualDescendants().OfType<TextPresenter>().First();
                Rect optionalCaret = TextCaret(optionalPresenter);
                Require(form.Extent == originalExtent && !widePane.Intersects(optionalCaret) &&
                        FormViewport().Inflate(1).Contains(optionalCaret) && editor.Text == draft,
                    "An uncovered second text field releases the old empty space and retains a visible caret", checks);
                await InputPane(null);
                Require(form.Extent == originalExtent && optional.IsFocused && TextCaret(optionalPresenter) == optionalCaret && editor.Text == draft,
                    "Closing the floating pane after that focus change does not jump the second field", checks);

                Require(editor.Focus(), "The body keeps its draft after focusing the optional field", checks);
                await WaitForLayout();

                var wholeViewport = new Rect(widePane.Left, wideForm.Y, widePane.Width, form.Viewport.Height);
                var beforeCover = form.Offset;
                await InputPane(wholeViewport);
                Require(model.LiveComposerMargin.Bottom == 0 && form.Offset == beforeCover && editor.IsFocused && editor.Text == draft,
                    "When the pane covers every visible position for the line, the form remains stable and keeps the draft", checks);

                await InputPane(null);
                await ResizeTestViewport(window, 840, 600, cloaked: true);
                editor.BringIntoView();
                await WaitForLayout();
                Rect beforeMoving = Caret();
                var offToTheSide = new Rect(beforeMoving.Left + 380, beforeMoving.Top - 4, 170, 50);
                var screenStart = window.PointToScreen(offToTheSide.TopLeft);
                var screenEnd = window.PointToScreen(offToTheSide.BottomRight);
                await InputPane(offToTheSide);
                Require(Caret() == beforeMoving, "The reported floating pane initially avoids the whole text line", checks);
                var origin = window.Position;
                const int moveBy = 395;
                window.Position = new PixelPoint(origin.X + (int)Math.Round(moveBy * window.RenderScaling), origin.Y);
                await WaitForLayout();
                Rect afterMoving = new(window.PointToClient(screenStart), window.PointToClient(screenEnd));
                Require(window.Position != origin && afterMoving.Intersects(beforeMoving) && !afterMoving.Intersects(Caret()) &&
                        CaretInsideForm() && editor.IsFocused && editor.Text == draft,
                    "Dragging the real window across a stationary floating keyboard reprojects the last reported screen rectangle", checks);

                Rect tallDocked = new(0, 140, window.ClientSize.Width, window.ClientSize.Height - 140);
                await InputPane(tallDocked);
                var normalClose = Named<Button>(window, "LiveCloseEditor");
                var normalPublish = Named<Button>(window, "LivePublish");
                Require(normalClose.IsEffectivelyVisible && normalPublish.IsEffectivelyVisible &&
                        Bottom(normalClose) <= tallDocked.Top + 1 && Bottom(normalPublish) <= tallDocked.Top + 1 &&
                        !tallDocked.Intersects(Caret()) && CaretInsideForm() && editor.IsFocused,
                    "A tall docked keyboard leaves the full save and close controls plus one visible line above it", checks);

                const string materials = "实验记录本";
                const string carryDate = "2026-12-04";
                Require(model.FlushDrafts(), "The math draft is written before the native sharing lock", checks);
                string draftFile = Directory.GetFiles(Path.Combine(profile, "school-homework"), "*.json")
                    .Single(file => !Path.GetFileName(file).StartsWith("targets-", StringComparison.Ordinal));
                string originalDraft = File.ReadAllText(draftFile);
                int originalCaret = editor.CaretIndex;
                using (File.Open(draftFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    model.BringText = materials;
                    Require(!model.FlushDrafts() && File.ReadAllText(draftFile) == originalDraft,
                        "The write really fails under the sharing lock and the last committed draft remains on disk", checks);
                    await WaitForLayout();
                    Require(model.HasLiveDraftStorageError && model.LiveNeedsBringDate && model.EntryOpen,
                        "The blocked write and missing carry date are both active in one draft", checks);
                    Console.WriteLine($"Combined warnings at {window.ClientSize}, scale {window.RenderScaling:0.##}: " +
                        $"keyboardTop={tallDocked.Top}, caret={Caret()}, form={FormViewport()}");
                    Require(Caret().Height >= editor.LineHeight - 1 && CaretInsideForm() &&
                            !tallDocked.Intersects(Caret()) && editor.IsFocused && editor.CaretIndex == originalCaret && editor.Text == draft,
                        "Both warnings leave the full active body line visible, without replacing the input or insertion point", checks);
                    var dateHelp = Named<Button>(window, "LiveGoToBringDate");
                    var retryDraft = Named<Button>(window, "LiveRetryDraftWrite");
                    Require(new[] { dateHelp, retryDraft, normalClose }.All(control =>
                            control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                            control.Bounds.Height >= 44 - .001 && Bottom(control) <= tallDocked.Top + 1),
                        "The two issue actions and close are individually reachable above the tall docked pane", checks);
                    RequireTarget("数学 · 高二 4 班");
                    await Snapshot(window, output, "keyboard-two-warnings-simulated-occlusion.png");
                    await Invoke(retryDraft);
                    Require(model.HasLiveDraftStorageError && model.LiveNeedsBringDate && model.EntryOpen &&
                            model.EditorText == draft && File.ReadAllText(draftFile) == originalDraft,
                        "Retry while the file remains locked neither clears warning nor loses the current body", checks);

                    await Invoke(dateHelp);
                    var dateEditor = Named<TextBox>(window, "LiveBringDate");
                    Require(dateEditor.TransformToVisual(window) is { } datePosition && FormViewport().Intersects(
                            new Rect(dateEditor.Bounds.Size).TransformToAABB(datePosition)) && dateEditor.Focus(),
                        "The carry-date action takes the user to the actual editable date field", checks);
                    dateEditor.Text = carryDate;
                    await WaitForLayout();
                    Require(!model.LiveNeedsBringDate && model.HasLiveDraftStorageError && model.BringDateText == carryDate && !model.FlushDrafts(),
                        "Entering a valid date clears only its issue while the genuine storage conflict remains", checks);
                }
                await Invoke(Named<Button>(window, "LiveRetryDraftWrite"));
                using var savedDraft = JsonDocument.Parse(File.ReadAllText(draftFile));
                Require(!model.HasLiveDraftStorageError && !model.LiveNeedsBringDate && model.EntryOpen && model.EditorText == draft &&
                        model.BringText == materials && model.BringDateText == carryDate &&
                        savedDraft.RootElement.GetProperty("drafts").EnumerateArray().Any(value =>
                            value.GetProperty("subjectId").GetString() == "math" && value.GetProperty("body").GetString() == draft &&
                            value.GetProperty("bring").GetString() == materials && value.GetProperty("bringDate").GetString() == carryDate),
                    "Retry after unlocking persists the completed draft without closing the editor", checks);
                Require(editor.Focus(), "Focus can return to the body after resolving both issues", checks);
                await WaitForLayout();
                Require(CaretInsideForm() && !tallDocked.Intersects(Caret()) && Bottom(normalClose) <= tallDocked.Top + 1 &&
                        Bottom(normalPublish) <= tallDocked.Top + 1,
                    "Once both issues clear, the ordinary docked save and close controls and full body line still fit", checks);

                var half = new Rect(window.ClientSize.Width - 230, window.ClientSize.Height - 205, 230, 205);
                await InputPane(half);
                Require(Bottom(normalPublish) <= half.Top + 1 && Bottom(normalClose) <= half.Top + 1 &&
                        editor.IsFocused && editor.Text == draft, "A partial bottom keyboard clears the actions on the right", checks);
                var floatingFooter = new Rect(half.X, half.Y, 190, 180);
                await InputPane(floatingFooter);
                Require(Bottom(normalPublish) <= floatingFooter.Top + 1 && editor.IsFocused,
                    "A floating keyboard touching only the footer still leaves Save accessible", checks);
                var sidePane = new Rect(175, 56, window.ClientSize.Width - 175, window.ClientSize.Height - 56);
                await InputPane(sidePane);
                var emergencyClose = Named<Button>(window, "KeyboardCloseEntry");
                Require(emergencyClose.IsEffectivelyVisible && BoundsIn(emergencyClose, window).Right < sidePane.Left &&
                    Bottom(emergencyClose) > window.ClientSize.Height - 16, "An extreme side keyboard leaves Close in the free bottom corner", checks);
                await Snapshot(window, output, "12-close-beside-pane.png");
                Rect almostCovered = new(0, 50, window.ClientSize.Width, window.ClientSize.Height - 50);
                await InputPane(almostCovered);
                Require(emergencyClose.IsEffectivelyVisible && emergencyClose.Bounds.Height >= 44 &&
                        BoundsIn(emergencyClose, window).Left > window.ClientSize.Width / 2 &&
                        BoundsIn(emergencyClose, window).Right < BoundsIn(Named<Button>(window, "WindowMinimize"), window).Left &&
                        Bottom(emergencyClose) <= almostCovered.Top && !normalPublish.IsEffectivelyVisible && editor.IsFocused,
                    "With room only at the top, a full touch-size close control remains and the draft focus is not stolen", checks);
                await Snapshot(window, output, "keyboard-close-simulated-occlusion.png");
                presenter.PreeditText = "nihao";
                presenter.PreeditTextCursorPosition = 2;
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
                Require(editor.IsFocused && presenter.PreeditText == "nihao" && editor.Text == draft,
                    "The compact keyboard fallback leaves an active Pinyin candidate unchanged", checks);
                presenter.PreeditText = null;
                presenter.PreeditTextCursorPosition = null;
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
                Require(emergencyClose.IsFocused, "Tab can reach the visible close control after composition ends", checks);
                await Invoke(emergencyClose);
                Require(!model.EntryOpen && !emergencyClose.IsEffectivelyVisible, "The emergency close uses the normal protected draft-close action", checks);
                await InputPane(null);
                await Invoke(Named<Button>(window, "RecallDock"));
                var leftPane = new Rect(0, window.ClientSize.Height - 240, model.LiveComposerWidth, 240);
                await InputPane(leftPane);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.DockLeft && model.LiveComposerMargin.Bottom == 240 &&
                        Math.Abs(Bottom(footer) - leftPane.Top) <= 2 && BoundsIn(footer, window).Left <= 4,
                    "Opening on the left rechecks a keyboard already docked over that side", checks);
                await InputPane(almostCovered);
                Require(BoundsIn(emergencyClose, window).Left < 12 && Bottom(emergencyClose) <= almostCovered.Top,
                    "With no lower space the close action follows the chosen left side", checks);
                await InputPane(null);
                Require(editor.Text == draft && model.BringText == materials && model.BringDateText == carryDate &&
                        !editor.IsFocused && GetForegroundWindow() == foreground,
                    "Reopening retains the body, carry items and date without opening input or changing the foreground", checks);

                window.Close();
                var reopenedModel = SchoolEntryPreview.CreateBoard(profile);
                window = new MainWindow(BoardPresentation.Spread)
                {
                    DataContext = reopenedModel, Width = 840, Height = 600, AnimationPreference = () => false
                };
                CloakBeforeShow(window);
                window.Show();
                await WaitForLayout();
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                Require(Named<TextBox>(window, "LiveAssignmentEditor").Text == draft && reopenedModel.BringText == materials &&
                        reopenedModel.BringDateText == carryDate && !reopenedModel.HasLiveDraftStorageError && !reopenedModel.LiveNeedsBringDate &&
                        GetForegroundWindow() == foreground,
                    "A newly constructed window and workspace load the repaired draft from disk with both issues resolved", checks);

                // Exercise both rows of the same course under the real draft-file lock.
                foreach (string group in new[] { "A", "B" })
                {
                    await Invoke(Named<Button>(window, "LiveSwitchDestination"));
                    if (!reopenedModel.ShowLiveTargetPicker || reopenedModel.ActiveSubject != "物理")
                        await Invoke(SubjectButton(window, "物理"));
                    await Invoke(Target(window, reopenedModel.LiveTargets.Single(t => t.Scope.Contains(group)).Scope));
                    var physics = Named<TextBox>(window, "LiveAssignmentEditor");
                    physics.Text = $"物理 {group} 组作业";
                    physics.Focus();
                    await InputPane(tallDocked);
                    using (File.Open(draftFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        reopenedModel.BringText = materials;
                        Require(!reopenedModel.FlushDrafts() && reopenedModel.LiveNeedsBringDate,
                            $"Group {group} has two independent warning actions", checks);
                        await WaitForLayout();
                        string expected = $"物理 · 物理 {group} 组";
                        RequireTarget(expected);
                        var trigger = Named<Button>(window, "LiveShowDestination");
                        await Snapshot(window, output, $"keyboard-group-{group}.png");
                        await Invoke(trigger);
                        var flyout = (Flyout)trigger.Flyout!;
                        var full = VisibleText((Control)flyout.Content!).Single();
                        Require(flyout.IsOpen && Text(full) == reopenedModel.LiveSaveDestination &&
                            Text(full).Contains(expected) && Text(full).Contains(reopenedModel.LiveEntryDateText) &&
                            Bottom(full) <= tallDocked.Top && reopenedModel.EditorText == physics.Text,
                            $"Group {group} reveals its complete destination and date above the keyboard", checks);
                        await Snapshot(window, output, $"keyboard-target-{group}.png");
                        flyout.Hide();
                    }
                    await Invoke(Named<Button>(window, "LiveRetryDraftWrite"));
                    await InputPane(null);
                    Require(reopenedModel.LiveSaveDestination.Contains(reopenedModel.LiveEntryDateText) &&
                        !reopenedModel.HasLiveDraftStorageError && reopenedModel.LiveNeedsBringDate,
                        "Closing the keyboard and retrying keeps the date and outstanding field warning", checks);
                }

                void RequireTarget(string expected)
                {
                    var label = Named<TextBlock>(window, "LiveDestination");
                    Require(Text(label) == expected && !label.TextLayout.TextLines.Any(line => line.HasCollapsed) &&
                        KeyboardActionsFit(window, tallDocked.Top),
                        $"{expected} and all five actions fit without overlap or trimming", checks);
                }

                failure = null;

                Rect Caret() => TextCaret(presenter);

                Rect TextCaret(TextPresenter text)
                {
                    if (text.TransformToVisual(window) is not { } transform)
                        throw new InvalidOperationException("The live caret could not be transformed into window coordinates.");
                    return text.CursorRectangle.WithWidth(2).TransformToAABB(transform);
                }

                // InputPane reports a screen-pixel rectangle. Align synthetic edges before comparing them with a rendered caret.
                Rect AlignToScreenPixels(Rect area) => new(window.PointToClient(window.PointToScreen(area.TopLeft)),
                    window.PointToClient(window.PointToScreen(area.BottomRight)));

                Rect FormViewport() => new(form.TranslatePoint(default, window)!.Value, form.Viewport);
                bool CaretInsideForm() => FormViewport().Inflate(1).Contains(Caret());
                double Bottom(Control control) => control.TranslatePoint(new(0, control.Bounds.Height), window)!.Value.Y;

                Task InputPane(Rect? area, InputPaneState? state = null) => SimulateInputPane(window, area, state);
            }
            catch (Exception exception)
            {
                failure = exception.ToString();
                Console.Error.WriteLine(failure);
            }
            finally
            {
                window?.Close();
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        File.WriteAllText(Path.Combine(output, "keyboard-geometry.json"), JsonSerializer.Serialize(new { checks, failure }, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null ? 0 : 1;
    }

}
