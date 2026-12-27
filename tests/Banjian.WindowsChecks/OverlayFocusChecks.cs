using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    [SupportedOSPlatform("windows")]
    private static int CheckOverlayFocus(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var done = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var checks = new List<string>();
        var windows = new List<object>();
        string? error = null;
        bool completed = false;
        MainWindow? window = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                Require(InitializeTouchInjection(1, 3), $"Windows touch injection initializes ({Marshal.GetLastWin32Error()})", checks);
                var narrow = await Open(Path.Combine(profile, "spread-narrow"), 840, 600, BoardPresentation.Spread);
                window = narrow.Window;
                await Activate();
                windows.Add(WindowSize(window));
                var mode = narrow.Model.BoardDistanceActive;
                var dock = Named<Button>(window, "DockNotices");
                Named<Button>(window, "BoardModeDistance").Focus();
                await Tap(dock);
                var notice = Named<Control>(window, "NoticePanel");
                Require(narrow.Model.NoticeCenterOpen && Within(notice),
                    "Touch moves focus into notifications even when another board control was focused", checks);
                await Cycle(notice, "Notification list");
                var list = Named<ItemsControl>(window, "NoticeList");
                var item = list.GetVisualDescendants().OfType<Button>().First();
                Require(item.Focus(), "A notice row is reachable by keyboard focus", checks);
                await Key(0x20);
                Require(narrow.Model.NoticeCenterOpen && Within(notice) && narrow.Model.BoardDistanceActive == mode,
                    "Space activates a notice without toggling the board behind it", checks);
                await Snapshot(window, output, "01-notice-focus-840x600.png");

                var connect = Named<Button>(window, "OpenNoticeConnection");
                await Tap(connect);
                Require(narrow.Model.NoticeConnectionOpen && Within(notice), "Touch opens the school connection form in place", checks);
                await Cycle(notice, "School connection");
                Require(Named<TextBox>(window, "NoticeServer").Focus(), "Connection field takes keyboard focus", checks);
                await Snapshot(window, output, "02-connect-focus-840x600.png");
                var code = Named<TextBox>(window, "NoticeSchoolCode");
                var account = Named<TextBox>(window, "NoticeLoginCode");
                nint keyboard = GetKeyboardLayout(0);
                try
                {
                    var escapeInput = await ComposePinyin(code, "Escape");
                    await Key(0x1B);
                    Console.WriteLine($"Pinyin after Escape: preedit={escapeInput.PreeditText?.Length ?? 0}, form={narrow.Model.NoticeConnectionOpen}");
                    await WaitForNotice(() => string.IsNullOrEmpty(escapeInput.PreeditText));
                    Require(narrow.Model.NoticeConnectionOpen && code.IsFocused && string.IsNullOrEmpty(code.Text),
                        "Hardware Escape cancels Pinyin without leaving the school connection form", checks);

                    _ = ActivateKeyboardLayout(keyboard, 0);
                    await Task.Delay(250);
                    var enterInput = await ComposePinyin(account, "Enter");
                    await Key(0x0D);
                    Console.WriteLine($"Pinyin after Enter: preedit={enterInput.PreeditText?.Length ?? 0}, form={narrow.Model.NoticeConnectionOpen}");
                    await WaitForNotice(() => string.IsNullOrEmpty(enterInput.PreeditText));
                    Require(narrow.Model.NoticeConnectionOpen && account.IsFocused &&
                        !narrow.Model.NoticeConnectionActive && string.IsNullOrEmpty(narrow.Model.NoticeConnectionFeedback),
                        "Hardware Enter resolves Pinyin without submitting the school connection form", checks);
                }
                finally { _ = ActivateKeyboardLayout(keyboard, 0); }

                async Task<TextPresenter> ComposePinyin(TextBox target, string keyName)
                {
                    Require(target.Focus(), $"Native IME {keyName} check focuses its own form field", checks);
                    await WaitForLayout();
                    _ = LoadKeyboardLayout("00000804", 1);
                    var presenter = target.GetVisualDescendants().OfType<TextPresenter>().First();
                    long language = GetKeyboardLayout(0).ToInt64() & 0xffff;
                    Console.WriteLine($"Pinyin before {keyName}: language=0x{language:x}, focused={target.IsFocused}, preedit={presenter.PreeditText?.Length ?? 0}");
                    Require(language == 0x0804, "The guest activated its Microsoft Pinyin language layout", checks);
                    await Task.Delay(200);
                    await Key(0x4E);
                    await Task.Delay(150);
                    await Key(0x49);
                    Console.WriteLine($"Pinyin ready for {keyName}: focused={target.IsFocused}, preedit={presenter.PreeditText?.Length ?? 0}");
                    await WaitForNotice(() => !string.IsNullOrEmpty(presenter.PreeditText));
                    return presenter;
                }

                await Key(0x1B);
                Require(narrow.Model.NoticeCenterOpen && !narrow.Model.NoticeConnectionOpen && connect.IsFocused,
                    "First hardware Escape returns precisely to the connection opener", checks);
                await Tap(connect);
                await Tap(Named<Button>(window, "CloseNoticeConnection"));
                Require(narrow.Model.NoticeCenterOpen && !narrow.Model.NoticeConnectionOpen && connect.IsFocused,
                    "Touch Cancel follows the same single-level return", checks);
                await Key(0x1B);
                Require(!narrow.Model.NoticeCenterOpen && dock.IsFocused, "Second hardware Escape restores the touched dock button", checks);

                var display = Named<Button>(window, "DockDisplay");
                var displayPopup = (Flyout)display.Flyout!;
                await Tap(display);
                Require(displayPopup.IsOpen, "Touch opens the styled display menu", checks);
                await Key(0x1B);
                Require(!displayPopup.IsOpen && display.IsFocused,
                    "Escape closes the display menu and returns focus to its dock button", checks);

                var tools = Named<Button>(window, "DockTools");
                await Tap(tools);
                var toolsPanel = (Control)((Flyout)tools.Flyout!).Content!;
                var school = toolsPanel.GetVisualDescendants().OfType<Button>().First(button => button.Content is "学校接入");
                await Invoke(school);
                Require(narrow.Model.NoticeCenterOpen && narrow.Model.NoticeConnectionOpen && Within(notice),
                    "School setup in the dock flyout opens the settings form", checks);
                await Key(0x1B);
                Require(!narrow.Model.NoticeCenterOpen && !narrow.Model.NoticeConnectionOpen && tools.IsFocused,
                    "Escaping school settings from tools restores the tools dock button directly", checks);
                await CheckDetail(narrow.Model, "Spread 840×600", "03-detail-focus-spread-840x600.png");
                window.Close();

                var narrowLedger = await Open(Path.Combine(profile, "ledger-narrow"), 840, 600, BoardPresentation.Ledger);
                window = narrowLedger.Window;
                await Activate();
                windows.Add(WindowSize(window));
                await CheckDetail(narrowLedger.Model, "Ledger 840×600", "03-detail-focus-ledger-840x600.png");
                window.Close();

                foreach (var presentation in new[] { BoardPresentation.Spread, BoardPresentation.Ledger })
                {
                    // A fully visible, editable trial card opens the composer on the spread.
                    // Use a different group's read-only publication to exercise the reader as well.
                    var cards = TrialBoard.Cards.Select(c => c.SubjectId == "physics" ? c with { Group = "（走班 B 组）" } : c).ToArray();
                    var wide = await Open(Path.Combine(profile, presentation.ToString()), 1280, 720, presentation, trialCards: cards);
                    window = wide.Window;
                    await Activate();
                    windows.Add(WindowSize(window));
                    if (presentation == BoardPresentation.Spread)
                    {
                        var editable = CardButtons(window).First(b => b.Command == wide.Model.OpenCardCommand);
                        await Tap(editable);
                        await WaitForNotice(() => wide.Model.ShowLiveComposer && !window.IsQuickEntryAnimating);
                        Require(wide.Model.EditorText == ((BoardCard)editable.CommandParameter!).Body,
                            "Spread: a complete editable trial assignment opens its own original text", checks);
                        await Tap(Named<Button>(window, "LiveCloseEditor"));
                        await WaitForNotice(() => !wide.Model.EntryOpen && !window.IsQuickEntryAnimating);
                    }
                    var card = await CheckDetail(wide.Model, $"{presentation} 1280×720",
                        $"03-detail-focus-{presentation.ToString().ToLowerInvariant()}.png");

                    if (presentation == BoardPresentation.Spread)
                    {
                        await Tap(card);
                        wide.Model.PreviousBoardDateCommand.Execute(null);
                        await WaitForLayout();
                        var board = Named<ContentControl>(window, "BoardSurface");
                        Require(!wide.Model.HasDetail && !card.IsFocused && Within(board),
                            "An opener removed by a date change falls back to the usable board", checks);
                    }
                    else
                    {
                        var first = wide.Model.Notices.Single();
                        var original = first with { Id = "second-notice", Title = "续订通知 · 原标题" };
                        wide.Model.SetLayoutReplayNotices([first, original]);
                        await WaitForLayout();
                        var source = NoticeButton(original.Id);
                        await Tap(source);
                        Require(wide.Model.NoticeCenterOpen && wide.Model.SelectedNotice?.Id == original.Id,
                            "Ledger: touching a specific notice opens that exact item", checks);
                        var updated = original with { Title = "续订通知 · 新标题", Revision = original.Revision + 1 };
                        wide.Model.SetLayoutReplayNotices([first, updated]);
                        await WaitForLayout();
                        var replacement = NoticeButton(original.Id);
                        Require(!ReferenceEquals(source, replacement) && TopLevel.GetTopLevel(source) is null &&
                            (replacement.CommandParameter as SchoolNotice)?.Revision == updated.Revision,
                            "Ledger: an update detaches the old button and creates a new visual with the same notice ID", checks);
                        await Key(0x1B);
                        Require(!wide.Model.NoticeCenterOpen && replacement.IsFocused,
                            "Ledger: leaving notices restores focus to the replacement with the same ID", checks);
                        await Snapshot(window, output, "04-ledger-notice-restored.png");

                        Button NoticeButton(string id) => window.GetVisualDescendants().OfType<Button>().Single(button =>
                            button.Command == wide.Model.OpenNoticeFromBoardCommand &&
                            button.CommandParameter is SchoolNotice item && item.Id == id);
                    }

                    window.Close();
                }
                window = null;
                completed = true;
            }
            catch (Exception exception)
            {
                error = exception.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = completed ? "PASSED" : "FAILED", input = "Win32 touch and keyboard injection",
                    os = Environment.OSVersion.VersionString, windows, checks, error
                }, new JsonSerializerOptions { WriteIndented = true }));
                done.Cancel();
            }

            bool Within(Control region) => window?.FocusManager?.GetFocusedElement() is Control current &&
                current.IsEffectivelyVisible && current.IsEffectivelyEnabled &&
                (ReferenceEquals(region, current) || current.GetVisualAncestors().Contains(region));

            async Task<Button> CheckDetail(BoardViewModel model, string scenario, string screenshot)
            {
                var activeWindow = window!;
                var card = CardButtons(activeWindow).First(button => button.CommandParameter is BoardCard { SubjectId: "physics" });
                CardButtons(activeWindow).First(button => button != card).Focus();
                await Tap(card);
                var detail = Named<Control>(activeWindow, "DetailOverlay");
                var close = Named<Button>(activeWindow, "CloseAssignmentDetail");
                var back = Named<Button>(activeWindow, "ReturnFromAssignmentDetail");
                Require(model.HasDetail && ReferenceEquals(model.Detail, card.CommandParameter) && Within(detail),
                    $"{scenario}: touching the physics card enters that homework detail", checks);
                Require(close.Classes.Contains("quiet") && back.Classes.Contains("choice") &&
                    new[] { close, back }.All(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Classes.Contains("classroom-action") && button.Bounds.Width >= 48 && button.Bounds.Height >= 48),
                    $"{scenario}: both return controls keep their intended style and 48 DIP touch targets", checks);
                await Cycle(detail, $"{scenario} homework detail");
                Require(Named<ScrollViewer>(activeWindow, "DetailReader").Focus(),
                    $"{scenario}: body reader takes keyboard focus", checks);
                await Key(0x20);
                Require(model.HasDetail && ReferenceEquals(model.Detail, card.CommandParameter) && Within(detail),
                    $"{scenario}: Space in the reader never activates a board card", checks);
                await Snapshot(activeWindow, output, screenshot);
                await Key(0x1B);
                Require(!model.HasDetail && card.IsFocused, $"{scenario}: Escape returns exactly to the card touched", checks);
                await Key(0x20);
                Require(model.HasDetail && ReferenceEquals(model.Detail, card.CommandParameter),
                    $"{scenario}: Space on the restored card opens the same detail", checks);
                await Tap(close);
                Require(!model.HasDetail && card.IsFocused, $"{scenario}: touch Close restores the card", checks);
                await Tap(card);
                await Tap(back);
                Require(!model.HasDetail && card.IsFocused, $"{scenario}: touch Return to board restores the card", checks);
                return card;
            }

            async Task Activate()
            {
                window!.Activate();
                await WaitForNotice(() => GetForegroundWindow() == window.TryGetPlatformHandle()?.Handle);
            }

            async Task Key(byte key, bool shift = false)
            {
                EnsureForeground();
                if (shift) keybd_event(0x10, 0, 0, UIntPtr.Zero);
                try
                {
                    keybd_event(key, 0, 0, UIntPtr.Zero);
                    keybd_event(key, 0, 2, UIntPtr.Zero);
                }
                finally
                {
                    if (shift) keybd_event(0x10, 0, 2, UIntPtr.Zero);
                }
                await WaitForLayout();
            }

            async Task Cycle(Control region, string step)
            {
                for (int index = 0; index < 16; index++)
                {
                    await Key(0x09, shift: index >= 8);
                    if (!Within(region))
                        throw new InvalidOperationException($"{step} lost focus at Tab step {index + 1}");
                }
                Require(true, $"{step} contains eight Tabs and eight reverse Tabs", checks);
            }

            nint EnsureForeground() =>
                window?.TryGetPlatformHandle() is { Handle: var handle } && handle != 0 && GetForegroundWindow() == handle
                    ? handle : throw new InvalidOperationException("Isolated test window is not foreground.");

            Task Tap(Control target) => TapReaderControl(window!, target);
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        return completed ? 0 : 1;
    }

    private static async Task TapReaderControl(Window window, Control target)
    {
        target.BringIntoView();
        await WaitForLayout();
        if (!target.IsEffectivelyVisible || !target.IsEffectivelyEnabled || TopLevel.GetTopLevel(target) != window ||
            window.TryGetPlatformHandle() is not { Handle: var handle } || handle == 0 || GetForegroundWindow() != handle)
            throw new InvalidOperationException("Touch requires a visible, enabled control in the foreground test window.");
        PixelPoint pixel = target.PointToScreen(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2));
        var point = new TouchPoint { X = pixel.X, Y = pixel.Y };
        var hit = WindowFromPoint(point);
        if (hit != handle)
        {
            var name = new System.Text.StringBuilder(256);
            GetClassName(hit, name, name.Capacity);
            throw new InvalidOperationException($"Touch target {AutomationProperties.GetAutomationId(target)} at {pixel} is covered by {name}.");
        }
        SendTouch(PressTouchDown, point);
        try { await Task.Delay(40); }
        finally { SendTouch(PressTouchUp, point); }
        await WaitForLayout();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchPointer
    {
        public uint Type, Id, FrameId, Flags;
        public nint Device, Window;
        public TouchPoint Pixel, Himetric, RawPixel, RawHimetric;
        public uint Time, History;
        public int Data;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChange;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchContact
    {
        public TouchPointer Pointer;
        public uint Flags, Mask;
        public int Left, Top, Right, Bottom, RawLeft, RawTop, RawRight, RawBottom;
        public uint Orientation, Pressure;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InitializeTouchInjection(uint maxCount, uint feedbackMode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InjectTouchInput(uint count, in TouchContact contact);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(TouchPoint point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, System.Text.StringBuilder name, int max);

    private static void SendTouch(uint flags, TouchPoint point)
    {
        var contact = new TouchContact
        {
            Pointer = new TouchPointer { Type = 2, Flags = flags, Pixel = point },
            Mask = 7,
            Orientation = 90,
            Pressure = 32000,
            Left = point.X - 2,
            Top = point.Y - 2,
            Right = point.X + 2,
            Bottom = point.Y + 2
        };
        if (!InjectTouchInput(1, in contact))
            throw new InvalidOperationException($"Windows rejected overlay touch input {flags:X}: {Marshal.GetLastWin32Error()}");
    }
}
