using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;
using CultureInfo = System.Globalization.CultureInfo;

internal static partial class DesktopChecks
{
    private sealed record EntryFixture(string Origin, string Cert, string SchoolCode, string LoginCode, string Pin,
        string Control, DateOnly Today, string SecondLogin, string RoomId, string CourseId);

    [SupportedOSPlatform("windows")]
    private static int CheckLiveEntry(string output, string fixturePath, bool transitionOnly = false)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var fixture = JsonSerializer.Deserialize<EntryFixture>(File.ReadAllText(fixturePath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var origin = new Uri(fixture.Origin);
        if (!origin.IsLoopback || origin.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Use the isolated loopback HTTPS fixture.");
        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(Path.GetFullPath(fixture.Cert,
            Path.GetDirectoryName(Path.GetFullPath(fixturePath))!)));
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, peer, _, _) => request.RequestUri?.IsLoopback == true &&
                peer is not null && peer.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span)
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8), BaseAddress = origin };
        var client = new SchoolNoticeClient(http);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;
        object? size = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var live = await Open(profile, 1280, 720, BoardPresentation.Spread, client);
                window = live.Window;
                BoardViewModel model = live.Model;
                Require(window.TryGetPlatformHandle() is { Handle: var handle } && handle != 0 &&
                    window.ClientSize == new Size(1280, 720), "Interactive Win32 main window at 1280×720 DIP", checks);
                const string localDraft = "学校接入前留在本机的草稿。";
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                Named<TextBox>(window, "LiveAssignmentEditor").Text = localDraft;
                Require(!model.CanPublishLive, "The unbound classroom draft cannot be published to school", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));

                await ConnectSchool(window, fixture.LoginCode);
                await WaitForNotice(() => model.ShowEntryAction && model.LiveChoices.Count == 7);
                await Invoke(Named<Button>(window, "CloseNotices"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                if (transitionOnly)
                {
                    await CheckLocalSchoolTransition(window, model, localDraft);
                    return;
                }
                var composer = window.GetVisualDescendants().OfType<LiveHomeworkComposer>().Single();
                Require(composer.IsKeyboardFocusWithin && window.FocusManager?.GetFocusedElement() is not TextBox &&
                    window.InputPane?.State != Avalonia.Controls.Platform.InputPaneState.Open,
                    "The quick-entry keyboard starts inside the sheet without opening the software keyboard", checks);
                if (!CloakWindows)
                {
                    window.Activate();
                    await WaitForNotice(() => GetForegroundWindow() == window.TryGetPlatformHandle()?.Handle);
                    HardwareKey(0x09);
                    await WaitForNotice(() => window.FocusManager?.GetFocusedElement() is Button first &&
                        AutomationProperties.GetAutomationId(first) == "LiveSubject");
                    Require(window.InputPane?.State != Avalonia.Controls.Platform.InputPaneState.Open,
                        "The first hardware Tab reaches a subject and keeps the software keyboard closed", checks);
                }
                await Invoke(SubjectButton(window, "物理"));
                Require(model.LiveTargets.Select(row => row.Scope).ToHashSet().SetEquals(["走班 · 物理走班 A 组", "走班 · 物理走班 C 组"]) &&
                    !model.CanEditLiveDraft && !model.CanPublishLive && model.LiveTargets.All(row => !row.IsSelected),
                    "Multiple allowed course groups require an explicit destination", checks);
                await Snapshot(window, output, "00-course-targets-wide.png");
                await Invoke(Target(window, "走班 · 物理走班 A 组"));
                var body = Named<TextBox>(window, "LiveAssignmentEditor");
                const string mathDraft = "完成练习册第十八页。错题本补写第 5 题的两种解法。";
                const string physicsDraft = "复核实验数据和单位。将电路图和原始读数写在同一页。";
                body.Text = physicsDraft;
                await Invoke(SubjectButton(window, "数学"));
                Require(string.IsNullOrEmpty(body.Text),
                    "Connecting to the school does not move the local draft into the school workspace", checks);
                var singleTarget = Named<Border>(window, "LiveSingleTarget");
                Require(model.CanEditLiveDraft && model.HasSingleLiveTarget && model.SingleLiveTargetDescription == "行政班" &&
                    Named<TextBlock>(window, "LiveDestination").Text!.Contains("高二 4 班", StringComparison.Ordinal) &&
                    singleTarget.IsEffectivelyVisible && singleTarget.Bounds.Height is >= 27 and <= 38,
                    "A single administrative class is shown in one compact row and in the fixed action row", checks);
                var form = Named<ScrollViewer>(window, "LiveFormScroll");
                var bodyHeading = Named<TextBlock>(window, "LiveBodyHeading");
                Require(form.Offset.Y <= 1 && BodyPreviewVisible(form, bodyHeading, body),
                    "Wide view stays at its original scroll position when the preview already fits", checks);
                body.Text = "练习册";
                body.Focus();
                body.CaretIndex = 0;
                await Invoke(Named<Button>(window, "LivePhraseComplete"));
                Require(body.Text == "完成练习册" && body.CaretIndex == 2 && body.IsFocused,
                    "Quick words insert at the original caret and leave it after the word", checks);
                body.Text = "甲乙丙丁";
                body.SelectionStart = 3;
                body.SelectionEnd = 1;
                await Invoke(Named<Button>(window, "LivePhraseComplete"));
                Require(body.Text == "甲完成丁" && body.CaretIndex == 3 && body.SelectionStart == body.SelectionEnd,
                    "A quick word replaces precisely the reverse selection and collapses the caret at its end", checks);
                if (!CloakWindows)
                {
                    body.Text = "练习册";
                    body.CaretIndex = 0;
                    var keyboardWord = Named<Button>(window, "LivePhraseComplete");
                    HardwareKey(0x09);
                    await WaitForNotice(() => keyboardWord.IsFocused);
                    HardwareKey(0x0D);
                    await WaitForNotice(() => body.IsFocused && body.Text == "完成练习册");
                    Require(body.CaretIndex == 2, "Tab and Enter insert a quick word at the original caret", checks);
                }
                body.Text = mathDraft;
                var optional = Named<TextBox>(window, "LiveOptional");
                optional.Text = "第九题选做。";
                Named<TextBox>(window, "LiveBring").Text = "实验记录本";
                await WaitForLayout();
                Require(!model.CanPublishLive && model.LiveValidationText.Contains("携带日期", StringComparison.Ordinal),
                    "A bring item is kept as a draft and blocks publication until its date is set", checks);
                var date = Named<TextBox>(window, "LiveBringDate");
                var validCarryDate = fixture.Today.AddDays(2);
                string validCarryText = validCarryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                date.Text = validCarryText;
                await WaitForLayout();
                var sheet = Named<Border>(window, "LiveEntrySurface");
                var footer = Named<Border>(window, "LiveFooter");
                Require(model.CanPublishLive && model.BringDateValue?.Date == fixture.Today.AddDays(2).ToDateTime(TimeOnly.MinValue) &&
                    model.LiveSubjectColumns == 6 &&
                    body.TranslatePoint(default, window)?.X == optional.TranslatePoint(default, window)?.X &&
                    body.TranslatePoint(default, window)?.Y < optional.TranslatePoint(default, window)?.Y,
                    "All fields align in the original single-column order above the fixed footer", checks);
                Require(Math.Abs(sheet.Bounds.Width - 896) <= 1 && Math.Abs(sheet.Bounds.Height - 595) <= 1,
                    "The wide sheet keeps its bottom-sheet footprint", checks);
                double shortBodyHeight = body.Bounds.Height;
                Require(shortBodyHeight is >= 100 and <= 120 && footer.Bounds.Height is >= 60 and <= 68,
                    "A short assignment and ordinary footer leave their spare height to the form", checks);
                body.Text = string.Join(Environment.NewLine, Enumerable.Repeat("整理课堂笔记，并写出推导过程。", 8));
                await WaitForLayout();
                Require(body.Bounds.Height >= shortBodyHeight + 100,
                    "A long assignment grows in the scrollable form", checks);
                body.Text = mathDraft;
                await WaitForLayout();
                var quick = Named<ItemsControl>(window, "LiveQuickInput");
                Require(quick.GetVisualDescendants().OfType<Button>().Count() == 12,
                    "The quick input toolbar retains all twelve actions", checks);
                Named<Button>(window, "LiveCloseEditor").Focus();
                form.ScrollToHome();
                await WaitForLayout();
                Require(quick.GetVisualDescendants().OfType<Button>().All(button =>
                    BoundsIn(button, window).Top >= BoundsIn(form, window).Bottom - 1 &&
                    BoundsIn(button, window).Bottom <= BoundsIn(footer, window).Top + 1 &&
                    button.Bounds is { Width: >= 48, Height: >= 48 }),
                    "Wide view keeps all twelve quick words between form and footer", checks);
                await Snapshot(window, output, "01-entry-wide.png");

                window.Width = 840;
                window.Height = 600;
                await WaitForNotice(() => window.ClientSize == new Size(840, 600));
                await WaitForLayout();
                size = WindowSize(window);
                form.ScrollToHome();
                await WaitForLayout();
                var subjects = window.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "LiveSubject").ToArray();
                Require(Math.Abs(sheet.Bounds.Width - 588) <= 1 && Math.Abs(sheet.Bounds.Height - 489) <= 1 &&
                    form.Viewport.Height >= 359 &&
                    subjects.GroupBy(button => button.TranslatePoint(default, window)?.Y).Select(row => row.Count()).SequenceEqual([4, 2]) &&
                    Named<Button>(window, "LivePublish").Bounds.Height >= 44 &&
                    !window.GetVisualDescendants().OfType<Button>().Any(button =>
                        button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "ReviewEntry"),
                    "At 840×600, the reference width and four-plus-two subject grid preserve direct save", checks);
                var ordinarySheetBounds = sheet.Bounds;
                double? ordinaryFooterBottom = footer.TranslatePoint(new(0, footer.Bounds.Height), window)?.Y;
                model.Resize(840, 600, true, 0);
                await WaitForLayout();
                var unobscuredSheetBounds = sheet.Bounds;
                double? unobscuredFooterBottom = footer.TranslatePoint(new(0, footer.Bounds.Height), window)?.Y;
                const double layoutTolerance = 1;
                bool FooterIsDocked(double expectedBottom) =>
                    footer.TranslatePoint(new(0, footer.Bounds.Height), window) is { Y: var footerBottom } &&
                    sheet.TranslatePoint(new(0, sheet.Bounds.Height), window) is { Y: var sheetEdge } &&
                    Math.Abs(footerBottom - sheetEdge) <= layoutTolerance &&
                    Math.Abs(sheetEdge - expectedBottom) <= layoutTolerance + 1 / window.RenderScaling;
                bool sheetStaysDocked = Math.Abs(unobscuredSheetBounds.Left - ordinarySheetBounds.Left) <= layoutTolerance &&
                    Math.Abs(unobscuredSheetBounds.Top - ordinarySheetBounds.Top) <= layoutTolerance &&
                    Math.Abs(unobscuredSheetBounds.Width - ordinarySheetBounds.Width) <= layoutTolerance &&
                    Math.Abs(unobscuredSheetBounds.Height - ordinarySheetBounds.Height) <= layoutTolerance;
                double? sheetBottom = sheet.TranslatePoint(new(0, sheet.Bounds.Height), window)?.Y;
                Require(sheetStaysDocked && sheetBottom is { } bottom &&
                    Math.Abs(bottom - window.ClientSize.Height) <= layoutTolerance + 1 / window.RenderScaling &&
                    ordinaryFooterBottom is { } initialFooter && unobscuredFooterBottom is { } finalFooter &&
                    Math.Abs(finalFooter - initialFooter) <= layoutTolerance,
                    $"An open input pane without bottom overlap leaves the sheet docked at the window edge " +
                    $"({ordinarySheetBounds} → {unobscuredSheetBounds}; sheet bottom {sheetBottom}; footer {ordinaryFooterBottom} → {unobscuredFooterBottom})", checks);
                model.Resize(840, 600, false, 0);
                await Snapshot(window, output, "02-entry-narrow.png");
                var selectedMath = SubjectButton(window, "数学");
                var unselectedChinese = SubjectButton(window, "语文");
                Require(form.Offset.Y <= 1 && BodyPreviewVisible(form, bodyHeading, body, 1),
                    "The narrow default position shows the first line of the draft below the compact destination", checks);
                Require(selectedMath.Classes.Contains("selected") && !unselectedChinese.Classes.Contains("selected") &&
                    AutomationProperties.GetItemStatus(selectedMath) == "已选择" &&
                    string.IsNullOrEmpty(AutomationProperties.GetItemStatus(unselectedChinese)) &&
                    selectedMath.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "✓" && text.IsEffectivelyVisible) &&
                    selectedMath.BorderThickness == unselectedChinese.BorderThickness &&
                    selectedMath.BorderBrush is ISolidColorBrush selectedLine && selectedLine.Color.A >= 128 &&
                    selectedMath.Foreground is ISolidColorBrush selectedText && selectedText.Color.R > 210,
                    "The selected subject has bright text and a visible outline in the same-sized button", checks);

                var chinese = SubjectButton(window, "语文");
                if (CloakWindows) await Invoke(chinese);
                else
                {
                    window.Activate();
                    chinese.Focus();
                    await WaitForLayout();
                    if (GetForegroundWindow() != window.TryGetPlatformHandle()!.Handle || !chinese.IsFocused)
                        throw new InvalidOperationException("The subject button does not have foreground keyboard focus.");
                    keybd_event(0x20, 0, 0, UIntPtr.Zero);
                    keybd_event(0x20, 0, 2, UIntPtr.Zero);
                }
                await WaitForNotice(() => model.LiveSaveDestination.StartsWith("语文", StringComparison.Ordinal));
                await WaitForLayout();
                await Snapshot(window, output, "02a-single-target-reveal.png");
                Require(BodyPreviewVisible(form, bodyHeading, body) && (CloakWindows ? !body.IsFocused : chinese.IsFocused) &&
                    window.InputPane?.State != Avalonia.Controls.Platform.InputPaneState.Open,
                    CloakWindows ? "Selecting a single-class subject reveals the heading and two lines without moving focus into the editor"
                        : "Selecting the single-class subject with Space reveals the heading and two lines without moving focus", checks);

                form.ScrollToHome();
                await WaitForLayout();
                // An immediate change to a subject that still needs a target cancels the earlier reveal.
                model.SelectLiveSubjectCommand.Execute(SubjectButton(window, "数学").CommandParameter);
                model.SelectLiveSubjectCommand.Execute(SubjectButton(window, "物理").CommandParameter);
                await WaitForLayout();
                Require(form.Offset.Y <= 1 && !model.CanEditLiveDraft,
                    "Switching to a multiple-target subject cancels any reveal until a destination is chosen", checks);
                var firstTarget = Target(window, "走班 · 物理走班 A 组");
                firstTarget.Focus();
                await Invoke(firstTarget);
                Require(firstTarget.Classes.Contains("selected") && model.EditorText == physicsDraft,
                    "The explicitly selected first course group keeps its own draft", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.EditorText == physicsDraft && firstTarget.Classes.Contains("selected") &&
                    BodyPreviewVisible(form, bodyHeading, body) && !body.IsFocused &&
                    window.InputPane?.State != Avalonia.Controls.Platform.InputPaneState.Open,
                    "Reopening an explicitly chosen course group reveals only that draft with the keyboard closed", checks);
                await Snapshot(window, output, "02c-course-draft-reopened.png");
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await Invoke(Named<Button>(window, "BoardPreviousDate"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(!model.BoardDateIsToday && model.LiveTargets.Count == 2 &&
                    model.LiveTargets.All(row => !row.IsSelected) && model.EditorText.Length == 0 && form.Offset.Y <= 1,
                    "A different board date does not reuse the previously selected course group or reveal its draft", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await Invoke(Named<Button>(window, "BoardToday"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(Target(window, "走班 · 物理走班 A 组"));
                Require(model.BoardDateIsToday && model.EditorText == physicsDraft,
                    "Explicitly choosing the original course group on the original date restores its own draft", checks);
                var liveComposer = Named<LiveHomeworkComposer>(window, "LiveComposer");
                await WaitForNotice(() => !liveComposer.IsBodyRevealAnimating && form.Offset.Y > 0 &&
                    BodyPreviewVisible(form, bodyHeading, body));
                double targetOffset = form.Offset.Y;
                var otherTarget = Target(window, "走班 · 物理走班 C 组");
                otherTarget.Focus();
                await Invoke(otherTarget);
                Require(targetOffset > 0 && Math.Abs(form.Offset.Y - targetOffset) <= 1 &&
                    BodyPreviewVisible(form, bodyHeading, body) && otherTarget.IsFocused && !body.IsFocused &&
                    window.InputPane?.State != Avalonia.Controls.Platform.InputPaneState.Open,
                    "An explicit course group reveals the preview; switching groups keeps the position and selection focus", checks);
                await Snapshot(window, output, "02b-course-target-reveal.png");

                form.ScrollToHome();
                await WaitForLayout();
                model.SelectLiveSubjectCommand.Execute(SubjectButton(window, "数学").CommandParameter);
                form.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.PageDown });
                form.Offset = new Vector(0, 150);
                await WaitForLayout();
                Require(Math.Abs(form.Offset.Y - 150) <= 1 && model.EditorText == mathDraft,
                    "A manual offset supersedes a queued reveal without changing the selected draft", checks);

                form.Offset = new Vector(0, Math.Max(0, form.Offset.Y + body.TranslatePoint(default, form)!.Value.Y - 16));
                await Snapshot(window, output, "02c-narrow-body.png");
                date.Text = "";
                form.ScrollToHome();
                await WaitForLayout();
                var jumpToDate = Named<Button>(window, "LiveGoToBringDate");
                Require(!model.CanPublishLive && !model.ShowLiveFooterStatus && jumpToDate.IsEffectivelyVisible &&
                    FooterIsDocked(window.ClientSize.Height),
                    "Missing carry date leaves a single actionable link in the fixed footer", checks);
                await Snapshot(window, output, "03a-carry-date-link.png");
                var footerTop = footer.TranslatePoint(default, window)!.Value.Y;
                await Invoke(jumpToDate);
                await WaitForLayout();
                Require(form.Offset.Y > 0 && footer.TranslatePoint(default, window)!.Value.Y == footerTop &&
                    date.TranslatePoint(default, form) is { Y: >= 0 } &&
                    date.TranslatePoint(new(0, date.Bounds.Height), form) is { Y: var dateBottom } && dateBottom <= form.Viewport.Height + 1 &&
                    Named<TextBlock>(window, "LiveBringDateHint").IsEffectivelyVisible,
                    "The date link uses the existing scroll surface and exposes the inline hint without moving the footer", checks);
                await Snapshot(window, output, "03-narrow-preparation.png");
                var calendarButton = Named<Button>(window, "LiveBringCalendar");
                await Invoke(calendarButton);
                var calendarFlyout = (Flyout)calendarButton.Flyout!;
                var calendar = (Calendar)calendarFlyout.Content!;
                var datePresenter = calendar.GetVisualAncestors().OfType<FlyoutPresenter>().Single();
                var dayButtons = calendar.GetVisualDescendants().OfType<CalendarDayButton>()
                    .Where(day => day.IsEffectivelyVisible).ToArray();
                Require(calendarFlyout.IsOpen && datePresenter.CornerRadius.TopLeft == 14 && dayButtons.Length >= 28 &&
                    dayButtons.All(day => day.Bounds.Width >= 43.5 && day.Bounds.Height >= 43.5),
                    "The carry-date popup uses the shared frame and a touch-sized native calendar", checks);
                var today = dayButtons.Single(day => day.DataContext is DateTime value && value.Date == DateTime.Today);
                Require(today.GetVisualDescendants().OfType<Border>().Any(border => border.Name == "Root" &&
                        border.Background is ISolidColorBrush fill && fill.Color == Color.Parse("#493827")),
                    "The native calendar marks today with a warm fill distinct from the selected date outline", checks);
                var nextMonth = calendar.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Name == "PART_NextButton");
                var displayMonth = calendar.DisplayDate;
                await Invoke(nextMonth);
                Require(calendar.DisplayDate.Month == displayMonth.AddMonths(1).Month && date.Text.Length == 0,
                    "Navigating the calendar changes month without writing the draft date", checks);
                var selectedDate = validCarryDate.ToDateTime(TimeOnly.MinValue);
                calendar.DisplayDate = selectedDate;
                await WaitForLayout();
                if (CloakWindows)
                {
                    calendar.SelectedDate = selectedDate;
                }
                else
                {
                    Require(InitializeTouchInjection(1, 3), $"Windows calendar touch injection initializes ({Marshal.GetLastWin32Error()})", checks);
                    var day = VisibleCarryDay();
                    var point = day.PointToScreen(new Point(day.Bounds.Width / 2, day.Bounds.Height / 2));
                    var touch = new TouchPoint { X = point.X, Y = point.Y };
                    var popupHandle = TopLevel.GetTopLevel(day)?.TryGetPlatformHandle()?.Handle;
                    if (popupHandle is null or 0 || WindowFromPoint(touch) != popupHandle)
                        throw new InvalidOperationException("The day cell does not belong to the visible calendar popup.");
                    SendTouch(0x10006, touch);
                    await Task.Delay(40);
                    SendTouch(0x40000, touch);
                    await WaitForNotice(() => !calendarFlyout.IsOpen);
                }
                await WaitForLayout();
                Require(!calendarFlyout.IsOpen && date.Text == validCarryText &&
                    model.CanPublishLive && !jumpToDate.IsEffectivelyVisible && !model.LiveNeedsBringDate,
                    CloakWindows ? "Choosing a valid carry date clears the link and re-enables saving"
                        : "Tapping a native calendar day fills the carry date, closes the popup and re-enables saving", checks);
                await Invoke(calendarButton);
                Require(calendar.SelectedDate == selectedDate && VisibleCarryDay().GetVisualDescendants().OfType<Border>()
                        .Any(border => border.Name == "Border" &&
                            border.BorderBrush is ISolidColorBrush { Color: { R: >= 210, G: >= 160, B: < 160 } }),
                    "Reopening the calendar marks the saved carry date with the shared amber outline", checks);
                datePresenter = calendar.GetVisualAncestors().OfType<FlyoutPresenter>().Single();
                double dateScale = TopLevel.GetTopLevel(datePresenter)!.RenderScaling;
                using (var popup = new RenderTargetBitmap(new PixelSize(
                    (int)Math.Ceiling(datePresenter.Bounds.Width * dateScale),
                    (int)Math.Ceiling(datePresenter.Bounds.Height * dateScale)), new Vector(96 * dateScale, 96 * dateScale)))
                {
                    popup.Render(datePresenter);
                    popup.Save(Path.Combine(output, "03b-calendar.png"), new PngBitmapEncoderOptions());
                }
                calendarFlyout.Hide();
                await WaitForLayout();
                CalendarDayButton VisibleCarryDay() => calendar.GetVisualDescendants().OfType<CalendarDayButton>()
                    .Single(day => day.IsEffectivelyVisible && day.DataContext is DateTime value && value.Date == selectedDate);
                bool HasPrimaryFace(Button action) => action.GetVisualDescendants()
                    .OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                    .Any(presenter => presenter.Background is ISolidColorBrush { Color: { R: > 175, G: > 130, B: < 160 } });
                Require(HasPrimaryFace(Named<Button>(window, "LivePublish")) &&
                        !HasPrimaryFace(Named<Button>(window, "LiveCloseEditor")),
                    "A valid draft gives the warm primary action to Save alone", checks);
                body.Focus();
                model.Resize(840, 600, true, 240);
                await WaitForLayout();
                body.BringIntoView();
                await WaitForLayout();
                var publish = Named<Button>(window, "LivePublish");
                Require(body.Bounds.Height >= 90 && publish.TranslatePoint(new Point(0, publish.Bounds.Height), window) is { Y: <= 360 } &&
                    FooterIsDocked(360) &&
                    Named<TextBlock>(window, "LiveDestination").Text!.Contains("高二 4 班", StringComparison.Ordinal),
                    "Docked inset retains the editor, full destination and save action above the keyboard", checks);
                body.Text = string.Join(Environment.NewLine, Enumerable.Repeat("整理课堂笔记，并写出推导过程。", 16));
                await WaitForLayout();
                Require(FooterIsDocked(360) &&
                    body.GetVisualDescendants().OfType<ScrollViewer>().Any(scroll => scroll.Extent.Height > scroll.Viewport.Height),
                    "Long homework scrolls within the field when the docked keyboard limits its height", checks);
                body.Text = mathDraft;
                await Snapshot(window, output, "04-keyboard-inset.png");
                model.Resize(840, 600, false, 0);
                await WaitForLayout();
                Require(sheet.Bounds == ordinarySheetBounds && Math.Abs(body.Bounds.Height - shortBodyHeight) <= 1,
                    "Removing the inset restores ordinary sheet and body sizes", checks);

                var close = Named<Button>(window, "LiveCloseEditor");
                Require(close.Content is "收起", "The close action names its actual draft-preserving behavior", checks);
                await Invoke(close);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(BodyPreviewVisible(form, bodyHeading, body) && model.EditorText == mathDraft &&
                    model.OptionalText == "第九题选做。" && !body.IsFocused &&
                    window.InputPane?.State != Avalonia.Controls.Platform.InputPaneState.Open,
                    "Reopening the same administrative draft reveals its beginning without taking focus or opening the keyboard", checks);
                await Snapshot(window, output, "04a-administrative-draft-reopened.png");

                const string invalidCarryText = "2026-02-30";
                date.Text = invalidCarryText;
                await WaitForLayout();
                Require(date.Text == invalidCarryText && model.BringDateValue is null && model.LiveNeedsBringDate &&
                    !model.CanPublishLive && !Named<Button>(window, "LivePublish").IsEffectivelyEnabled,
                    "A mistyped carry date takes effect before leaving the field and cannot fall back to the previous date", checks);
                await Control("offline");
                window.Close();
                live = await Open(profile, 840, 600, BoardPresentation.Spread, client);
                window = live.Window;
                model = live.Model;
                await WaitForNotice(() => model.ShowEntryAction);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(Named<ScrollViewer>(window, "LiveFormScroll").Offset.Y <= 1 && !model.CanEditLiveDraft,
                    "A restarted window starts with subject selection instead of guessing a previous destination", checks);
                await Invoke(SubjectButton(window, "数学"));
                date = Named<TextBox>(window, "LiveBringDate");
                Require(model.EditorText == mathDraft && model.OptionalText == "第九题选做。" &&
                    model.BringText == "实验记录本" && date.Text == invalidCarryText &&
                    model.BringDateValue is null && !model.CanPublishLive,
                    "Reopening offline restores the raw invalid carry date and keeps publication blocked", checks);
                date.Text = validCarryText;
                await WaitForLayout();
                await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => model.Feedback.Contains("暂时无法发布", StringComparison.Ordinal) && !model.HasLiveJob);
                Require((await Control("stats")).GetProperty("entryPosts").GetInt32() == 0 && model.Editing && !model.HasLiveRecovery,
                    "An offline authorization request retains drafts before any POST", checks);
                await Control("online");
                if (!CloakWindows && Environment.GetEnvironmentVariable("BANJIAN_NATIVE_KEYBOARD") == "1")
                {
                    await CheckNativeEntryKeyboard(window, Named<TextBox>(window, "LiveAssignmentEditor"), checks, output);
                }
                else await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => model.LiveSaveNotice.Contains("数学已保存到", StringComparison.Ordinal) && !model.HasLiveJob);
                var first = await Control("stats");
                Require(!model.EntryOpen && model.ShowLiveSaveNotice && model.EditorText.Length == 0 && first.GetProperty("entryPosts").GetInt32() == 1 &&
                    first.GetProperty("writes").EnumerateArray().Single().GetProperty("targets")[0].GetProperty("workspaceId").GetString() == fixture.RoomId,
                    "One save writes only the chosen class and closes to the board, retaining other drafts", checks);
                await Snapshot(window, output, "05-return-to-board.png");
                await Invoke(Named<Button>(window, "OpenEntry"));

                await Invoke(SubjectButton(window, "物理"));
                Require(!model.CanPublishLive && !model.CanEditLiveDraft && model.EditorText.Length == 0,
                    "Switching subjects never carries class or body into an ambiguous destination", checks);
                await Invoke(Target(window, "走班 · 物理走班 A 组"));
                Require(model.EditorText == physicsDraft, "Publishing another class leaves the course-group draft available", checks);
                await Control("lose-physics-response");
                var direct = Named<Button>(window, "LivePublish");
                direct.Click += (_, _) => model.PublishLiveCommand.Execute(null);
                await Invoke(direct);
                await WaitForNotice(() => model.Editing && model.ShowLiveRecovery &&
                    model.LiveRecoveryDetail.Contains("未能确认", StringComparison.Ordinal));
                EntryRow pending = model.LiveRecovery!;
                Guid originalId = pending.LiveOperation!.RequestId;
                var seeded = await Control("stats");
                AssertWrites(seeded, originalId);
                Require(seeded.GetProperty("entryPosts").GetInt32() == 2 && pending.Scope == "走班 · 物理走班 A 组",
                    "Two immediate clicks only POST once when the course-group response is lost after commit", checks);
                Require(!model.ShowLiveFooterStatus && pending.RequestDisplay.Contains(originalId.ToString("N"), StringComparison.Ordinal),
                    "Pending state, destination and complete operation ID stay in the single recovery area", checks);
                var pendingLookup = Named<Button>(window, "LiveVerifyReceipt");
                Require(pendingLookup.IsEffectivelyEnabled && HasPrimaryFace(pendingLookup) &&
                        !HasPrimaryFace(Named<Button>(window, "LivePublish")),
                    "Unresolved publication gives the primary action to the original receipt lookup", checks);
                await Snapshot(window, output, "06-lost-response.png");

                await Control("offline");
                window.Close();
                live = await Open(profile, 840, 600, BoardPresentation.Spread, client);
                window = live.Window;
                model = live.Model;
                await WaitForNotice(() => model.ShowEntryAction);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.Editing && model.LiveRecovery?.LiveOperation?.RequestId == originalId,
                    "Reopening offline shows the original pending request inside the editor", checks);
                var recovery = Named<Border>(window, "LiveRecovery");
                var recoveryBounds = recovery.Bounds;
                await Invoke(SubjectButton(window, "语文"));
                var compactBody = Named<TextBox>(window, "LiveAssignmentEditor");
                var compactForm = Named<ScrollViewer>(window, "LiveFormScroll");
                var compactClose = Named<Button>(window, "LiveCloseEditor");
                var compactVerify = Named<Button>(window, "LiveVerifyReceipt");
                compactBody.Focus();
                model.Resize(840, 600, true, 400);
                await WaitForLayout();
                compactBody.BringIntoView();
                await WaitForLayout();
                var editorTextTop = compactBody.TranslatePoint(new(0, compactBody.Padding.Top), compactForm);
                Require(model.LiveComposerCompact && compactBody.IsFocused && editorTextTop is { Y: >= 0 } &&
                    editorTextTop.Value.Y + compactBody.LineHeight <= compactForm.Viewport.Height + 1 &&
                    compactVerify.Bounds.Height >= 44 && compactClose.Bounds.Height >= 44 &&
                    compactVerify.TranslatePoint(new(0, compactVerify.Bounds.Height), window) is { Y: <= 200 } &&
                    compactClose.TranslatePoint(new(0, compactClose.Bounds.Height), window) is { Y: <= 200 },
                    "With 400 DIP occlusion and a pending receipt, an editable body line, receipt lookup and close all fit above the keyboard", checks);
                await Snapshot(window, output, "06d-receipt-keyboard-400.png");
                model.Resize(840, 600, false, 0);
                await WaitForLayout();
                await Invoke(Named<Button>(window, "LiveVerifyReceipt"));
                await WaitForNotice(() => !model.HasLiveJob && model.LiveRecoveryDetail.Contains("请重试", StringComparison.Ordinal));
                Require(model.ShowLiveRecovery && !model.ShowLiveFooterStatus && recovery.Bounds == recoveryBounds,
                    "Offline lookup shows failure in the same recovery area without reflowing the editor", checks);
                await Snapshot(window, output, "06a-receipt-lookup-failed.png");
                await Control("online");
                await Control("hold-receipt");
                var verify = Named<Button>(window, "LiveVerifyReceipt");
                await Invoke(verify);
                Require(model.HasLiveJob && model.ShowLiveRecovery && !model.ShowLiveFooterStatus &&
                    !verify.IsEffectivelyEnabled && model.LiveRecovery?.LiveOperation?.RequestId == originalId &&
                    model.LiveRecoveryDetail == "正在查询原回执…" && recovery.Bounds == recoveryBounds,
                    "A delayed lookup keeps the ID, area and editor position stable with local progress", checks);
                Require(!HasPrimaryFace(verify),
                    "The busy receipt button keeps its position and visibly withdraws its enabled fill", checks);
                await Snapshot(window, output, "06b-receipt-lookup-progress.png");
                await Invoke(SubjectButton(window, "语文"));
                const string otherDraft = "核对物理回执时写下的语文草稿。";
                Named<TextBox>(window, "LiveAssignmentEditor").Text = otherDraft;
                Require(model.HasLiveJob && model.CanEditLiveDraft && model.EditorText == otherDraft,
                    "A read-only lookup does not lock another subject's draft", checks);
                await Control("release-receipt");
                await WaitForNotice(() => !model.HasLiveRecovery && !model.HasLiveJob &&
                    model.EntryOpen && model.Feedback.Contains("原编号已查回", StringComparison.Ordinal));
                Require(model.EditorText == otherDraft, "An original receipt does not close or wipe the draft being edited", checks);
                var afterLookup = await Control("stats");
                AssertWrites(afterLookup, originalId);
                Require(afterLookup.GetProperty("entryPosts").GetInt32() == 2 && afterLookup.GetProperty("receiptReads").GetInt32() == 2,
                    "Failed and successful lookups use GET only and create no duplicate publication", checks);
                await Snapshot(window, output, "07-original-receipt.png");
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await ConnectSchool(window, fixture.SecondLogin);
                await WaitForNotice(() => model.ClassName == "高二 5 班" && model.LiveChoices.Any(row => row.Scope.Contains("B 组")));
                await Invoke(Named<Button>(window, "CloseNotices"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.Editing && !model.HasLiveRecovery && model.LiveChoices.All(row => !row.HasBody),
                    "An actual binding change isolates the first screen's drafts and receipts", checks);
                var otherSession = new SchoolNoticeProfile(profile).Load()!.Session!;
                Require(await client.FindEntryAsync(origin, otherSession, originalId, CancellationToken.None) is null,
                    "The HTTP receipt route hides the original request from the other binding", checks);
                await Snapshot(window, output, "06-new-binding.png");

                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await AssertDisconnectReturnsLocalDraft(window, model, localDraft);
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", checks, error, size,
                    os = Environment.OSVersion.VersionString, keyboard = !CloakWindows && Environment.GetEnvironmentVariable("BANJIAN_NATIVE_KEYBOARD") == "1"
                        ? "Native Windows touch keyboard and simulated inset" : "Simulated Windows input-pane inset"
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task CheckLocalSchoolTransition(MainWindow window, BoardViewModel model, string localDraft)
        {
            var session = new SchoolNoticeProfile(profile).Load()?.Session ??
                throw new InvalidOperationException("The school connection did not save its isolated session.");
            await Invoke(SubjectButton(window, "数学"));
            var editor = Named<TextBox>(window, "LiveAssignmentEditor");
            Require(model.HasSingleLiveTarget && editor.Text == "",
                "The linked school composer opens the real class without copying the local draft", checks);
            const string classWork = "行政班联验数学作业。";
            const string groupWork = "走班联验物理作业。";
            editor.Text = classWork;
            await Control("offline");
            await Invoke(Named<Button>(window, "LivePublish"));
            await WaitForNotice(() => !model.HasLiveJob && model.Feedback.Contains("暂时无法发布", StringComparison.Ordinal));
            Require(model.ShowSchoolNoticeBoard && model.CanEditLiveDraft && editor.Text == classWork &&
                (await Control("stats")).GetProperty("entryPosts").GetInt32() == 0,
                "Offline retains the bound school draft, makes no publication POST and does not open the local workspace", checks);
            await Control("online");
            await Invoke(Named<Button>(window, "LivePublish"));
            await WaitForNotice(() => !model.EntryOpen && model.LiveSaveNotice.Contains("数学已保存到", StringComparison.Ordinal));
            await Snapshot(window, output, "01-school-class-saved.png");

            await Invoke(Named<Button>(window, "OpenEntry"));
            await Invoke(SubjectButton(window, "物理"));
            Require(model.HasMultipleLiveTargets && !model.CanEditLiveDraft,
                "The linked school composer still requires an explicit real course group", checks);
            await Invoke(Target(window, "走班 · 物理走班 A 组"));
            editor.Text = groupWork;
            await Invoke(Named<Button>(window, "LivePublish"));
            await WaitForNotice(() => !model.EntryOpen && model.LiveSaveNotice.Contains("物理已保存到", StringComparison.Ordinal));
            await Snapshot(window, output, "02-school-group-saved.png");

            var stats = await Control("stats");
            var writes = stats.GetProperty("writes").EnumerateArray().ToArray();
            Require(stats.GetProperty("entryPosts").GetInt32() == 2 && writes.Length == 2,
                "Two saves produce exactly two durable PostgreSQL publications", checks);
            foreach (var (body, target) in new[] { (classWork, fixture.RoomId), (groupWork, fixture.CourseId) })
            {
                var write = writes.Single(item => item.GetProperty("content").GetString() == body);
                Guid requestId = Guid.ParseExact(write.GetProperty("creationRequestId").GetString()!, "N");
                var receipt = await client.FindEntryAsync(origin, session, requestId, CancellationToken.None);
                Require(write.GetProperty("targets").EnumerateArray().Single().GetProperty("workspaceId").GetString() == target &&
                    receipt?.ClientRequestId == requestId.ToString("N") && receipt.TargetWorkspaceId == target,
                    "The original school receipt matches the real chosen target and PostgreSQL row", checks);
            }
            await AssertDisconnectReturnsLocalDraft(window, model, localDraft);
        }

        async Task AssertDisconnectReturnsLocalDraft(MainWindow window, BoardViewModel model, string localDraft)
        {
            await OpenSchoolSettingsFromTools(window);
            await Invoke(Named<Button>(window, "RequestNoticeDisconnect"));
            await Invoke(Named<Button>(window, "ConfirmNoticeDisconnect"));
            await WaitForNotice(() => !model.ShowSchoolNoticeBoard && !model.NoticeCenterOpen && model.AllCards.Count == 6);
            await Invoke(Named<Button>(window, "OpenEntry"));
            await Invoke(SubjectButton(window, "数学"));
            Require(model.ShowLiveComposer && model.EditorText == localDraft && !model.HasLiveRecovery && !model.CanPublishLive,
                "Explicit disconnect returns to the same composer with the original local draft and no school receipts", checks);
            await Snapshot(window, output, "08-disconnect-local-draft.png");
        }

        async Task ConnectSchool(MainWindow current, string code)
        {
            if (current.DataContext is BoardViewModel { NoticeConnectionActive: true })
            {
                await OpenSchoolSettingsFromTools(current);
            }
            else
            {
                await Invoke(Named<Button>(current, "DockNotices"));
                await Invoke(Named<Button>(current, "OpenNoticeConnection"));
            }
            Named<TextBox>(current, "NoticeServer").Text = fixture.Origin;
            Named<TextBox>(current, "NoticeSchoolCode").Text = fixture.SchoolCode;
            Named<TextBox>(current, "NoticeLoginCode").Text = code;
            Named<TextBox>(current, "NoticePin").Text = fixture.Pin;
            await Invoke(Named<Button>(current, "ConnectNotices"));
        }

        void HardwareKey(byte key)
        {
            if (GetForegroundWindow() != window?.TryGetPlatformHandle()?.Handle)
                throw new InvalidOperationException("The quick-entry test window does not own the keyboard.");
            keybd_event(key, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, 2, UIntPtr.Zero);
        }

        async Task<JsonElement> Control(string operation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/__fixture/" + operation);
            request.Headers.Add("X-Fixture-Key", fixture.Control);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        void AssertWrites(JsonElement stats, Guid original)
        {
            var writes = stats.GetProperty("writes").EnumerateArray().ToArray();
            if (writes.Length != 2) throw new InvalidOperationException("Exactly two classroom publications are required.");
            var course = writes.Single(item => item.GetProperty("creationRequestId").GetString() == original.ToString("N"));
            var math = writes.Single(item => item.GetProperty("creationRequestId").GetString() != original.ToString("N"));
            var metadata = math.GetProperty("contentJson");
            bool correct = course.GetProperty("targets")[0].GetProperty("workspaceId").GetString() == fixture.CourseId &&
                math.GetProperty("targets")[0].GetProperty("workspaceId").GetString() == fixture.RoomId &&
                metadata.GetProperty("optionalContent").GetString() == "第九题选做。" &&
                metadata.GetProperty("preparation").GetProperty("date").GetString() == fixture.Today.AddDays(2).ToString("yyyy-MM-dd") &&
                metadata.GetProperty("preparation").GetProperty("text").GetString() == "实验记录本" &&
                math.GetProperty("boardDate").GetDateTimeOffset().Date == fixture.Today.ToDateTime(TimeOnly.MinValue) &&
                writes.All(item => !item.GetProperty("isCertified").GetBoolean());
            if (!correct) throw new InvalidOperationException("Database fields or class targets differ from the selected draft.");
        }
    }

    private static bool BodyPreviewVisible(ScrollViewer form, TextBlock heading, TextBox body, int lines = 2)
    {
        double previewHeight = body.BorderThickness.Top + body.Padding.Top + lines * body.LineHeight;
        return heading.TranslatePoint(default, form) is { Y: >= -1 } &&
            body.TranslatePoint(new Point(0, previewHeight), form) is { } bottom && bottom.Y <= form.Viewport.Height + 1;
    }

    private static Button SubjectButton(Window window, string subject) => window.GetVisualDescendants().OfType<Button>().Single(
        control => control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == "LiveSubject" &&
        control.CommandParameter is LiveEntrySubject row && row.Name == subject);

    private static Button Target(Window window, string scope) => window.GetVisualDescendants().OfType<Button>().Single(
        control => control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == "LiveTarget" &&
        control.CommandParameter is EntryRow row && row.Scope == scope);
}
