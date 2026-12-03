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
                var corner = new Rect(window.ClientSize.Width - 32, window.ClientSize.Height - 320, 32, 320);
                await InputPane(corner);
                Require(model.LiveComposerMargin.Bottom == 0 && form.Viewport == baseline.Viewport && form.Offset == baseline.Offset,
                    "A bottom-aligned keyboard outside the centered entry sheet leaves its viewport and offset alone", checks);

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

                Rect docked = new(0, window.ClientSize.Height - 240, window.ClientSize.Width, 240);
                await InputPane(docked);
                Point? footerBottom = footer.TranslatePoint(new(0, footer.Bounds.Height), window);
                Require(model.LiveComposerMargin.Bottom == 240 && footerBottom is { } point && Math.Abs(point.Y - docked.Top) <= 2 &&
                        CaretInsideForm() && !docked.Intersects(Caret()) && editor.IsFocused && editor.Text == draft,
                    "The docked keyboard remains flush with the footer, and the line and draft stay visible", checks);

                await InputPane(docked, InputPaneState.Closed);
                Require(model.LiveComposerMargin.Bottom == 0 && editor.IsFocused && editor.Text == draft &&
                        GetForegroundWindow() == foreground, "A closed notice carrying stale coordinates restores the layout without changing focus or the foreground", checks);

                window.Width = 1280;
                window.Height = 880;
                await WaitForLayout();
                editor.CaretIndex = 1;
                editor.BringIntoView();
                await WaitForLayout();
                Rect wideCaret = Caret();
                Point wideForm = form.TranslatePoint(default, window)!.Value;
                var widePane = new Rect(wideCaret.X - 6, wideForm.Y, 240, wideCaret.Bottom - wideForm.Y + 20);
                await InputPane(widePane);
                Require(Caret().Top >= widePane.Bottom && CaretInsideForm() && editor.IsFocused && model.LiveComposerMargin.Bottom == 0,
                    "The wide form clears the active line below a floating keyboard when the upper side has no room", checks);

                await InputPane(null);
                form.ScrollToHome();
                await WaitForLayout();
                var originalExtent = form.Extent;
                wideCaret = Caret();
                widePane = new Rect(wideCaret.X - 6, wideForm.Y, 240, wideCaret.Bottom - wideForm.Y + 20);
                Require(form.Offset.Y == 0 && widePane.Intersects(wideCaret),
                    "The floating fixture at the top of the form has no reverse scroll travel", checks);
                await InputPane(widePane);
                Require(Caret().Top >= widePane.Bottom && CaretInsideForm() && editor.IsFocused &&
                        model.LiveComposerMargin.Bottom == 0 && form.Extent.Height > originalExtent.Height,
                    "A covered row at the top gains only the extra space it needs to clear the floating keyboard", checks);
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
                window.Width = 840;
                window.Height = 600;
                await WaitForLayout();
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

                Rect almostCovered = new(0, 50, window.ClientSize.Width, window.ClientSize.Height - 50);
                await InputPane(almostCovered);
                var emergencyClose = Named<Button>(window, "KeyboardCloseEntry");
                Require(emergencyClose.IsEffectivelyVisible && emergencyClose.Bounds.Height >= 44 &&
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
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(editor.Text == draft && !editor.IsFocused && GetForegroundWindow() == foreground,
                    "Reopening retains the original draft without focusing the editor or changing the foreground", checks);

                failure = null;

                Rect Caret() => TextCaret(presenter);

                Rect TextCaret(TextPresenter text)
                {
                    if (text.TransformToVisual(window) is not { } transform)
                        throw new InvalidOperationException("The live caret could not be transformed into window coordinates.");
                    return text.CursorRectangle.WithWidth(2).TransformToAABB(transform);
                }

                Rect FormViewport() => new(form.TranslatePoint(default, window)!.Value, form.Viewport);
                bool CaretInsideForm() => FormViewport().Inflate(1).Contains(Caret());
                double Bottom(Control control) => control.TranslatePoint(new(0, control.Bounds.Height), window)!.Value.Y;

                async Task InputPane(Rect? area, InputPaneState? state = null)
                {
                    typeof(MainWindow).GetMethod("InputPaneChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(window, [null, new InputPaneStateEventArgs(state ?? (area is null ? InputPaneState.Closed : InputPaneState.Open),
                            null, area ?? default)]);
                    await WaitForLayout();
                }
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
