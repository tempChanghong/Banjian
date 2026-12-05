using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    [SupportedOSPlatform("windows")]
    private static int CheckNativeDisplay(string output, bool restart)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile");
        string phase = restart ? "restart" : "write";
        string writeResult = Path.Combine(output, "write-result.json");
        var checks = new List<string>();
        var clicks = new List<object>();
        var layouts = new List<object>();
        string? error = null, anchor = null;
        bool exitedInDistance = false;
        MainWindow? current = null;
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var stop = new CancellationTokenSource();
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();

        Dispatcher.UIThread.Post(async () =>
        {
            try { await Run(); }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                current?.Close();
                File.WriteAllText(Path.Combine(output, $"{phase}-result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", phase, input = "Win32 mouse input",
                    os = Environment.OSVersion.VersionString, processId = Environment.ProcessId,
                    anchor, exitedInDistance, checks, clicks, layouts, error
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task Run()
        {
            Require(!CloakWindows, "Native display validation uses a visible foreground window", checks);
            if (restart)
            {
                using var prior = JsonDocument.Parse(File.ReadAllText(writeResult));
                Require(prior.RootElement.GetProperty("status").GetString() == "PASSED" &&
                        prior.RootElement.GetProperty("exitedInDistance").GetBoolean() &&
                        prior.RootElement.GetProperty("processId").GetInt32() != Environment.ProcessId,
                    "A different process previously closed in Distance with this profile", checks);
            }
            else
            {
                Require(!File.Exists(Path.Combine(profile, "board-display.json")), "The native input fixture starts with fresh display settings", checks);
                new SchoolNoticeProfile(profile).Save(new("https://127.0.0.1/", "SYNTHETIC", "native-display",
                    new("native-display-fixture", "native-display-binding", "native-display-school", "高二 4 班")));
            }

            string[] subjects = ["语文", "数学", "英语", "物理", "化学", "历史", "生物", "地理", "政治", "信息技术", "音乐", "美术"];
            string[] titles = ["实验记录与仪器归还安排", "下周各班复习教室调整", "图书馆专题资料借阅时间",
                "社团活动场地与材料清单", "校园开放日布置及交接地点"];
            var homework = subjects.Select((subject, index) => new NoticeReadingFeed.HomeworkRow($"native-work-{index:00}", subject,
                string.Join("\n", Enumerable.Range(1, index == 0 ? 70 : 6 + index % 4)
                    .Select(step => $"{subject}第 {step} 项，整理课堂记录，写清实验条件并结合课本上的示例逐项复核。")), false)).ToArray();
            var notices = titles.Select((title, index) => new NoticeReadingFeed.NoticeRowData($"native-notice-{index:00}", title,
                $"{title}请按教务处下发的要求执行。\n\n" + string.Join("\n\n", Enumerable.Range(1, 21)
                    .Select(step => $"第 {step} 项，请核对班级、日期和地点，准备完成后把检查结果交给本班负责老师。")),
                index switch { 0 => "URGENT", 1 => "IMPORTANT", _ => "NORMAL" })).ToArray();
            using var feed = new NoticeReadingFeed { Rows = notices, Homework = homework };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (window, model) = await Open(profile, 1280, 720, BoardPresentation.Spread, new SchoolNoticeClient(http));
            current = window;
            window.Activate();
            nint mainHandle = window.TryGetPlatformHandle()?.Handle ?? 0;
            await WaitForNotice(() => mainHandle != 0 && GetForegroundWindow() == mainHandle);
            await WaitForNotice(() => model.AllCards.Count == homework.Length && model.Notices.Count == notices.Length);
            var board = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single();
            await WaitForLayout();
            Require(IsNormalViewport() && model.BoardOnePageActive && !model.BoardDistanceActive,
                "The real 1280×720 client opens in One Page", checks);
            Record("start");

            if (restart)
            {
                Require(model.BoardDistanceLargeActive, "The new process restores the saved large Distance preference", checks);
                await ClickMode(distance: true);
                var body = CardButtons(window).SelectMany(VisibleText).Where(label => label.Classes.Contains("homework-paragraph")).ToArray();
                Require(model.BoardDistanceLargeActive && body.Length > 0 && body.Min(label => label.FontSize) >= 26,
                    "A real click enables Distance with the restored large body text", checks);
                var display = await OpenDisplay();
                Require(DisplayItem(display, "DockDistanceTextLarge").Classes.Contains("selected"),
                    "The visible settings menu shows the large preset selected after restart", checks);
                // Selecting the already saved size leaves the display unchanged and the menu available for inspection.
                await Click(DisplayItem(display, "DockDistanceTextLarge"), "saved-large-font");
                await SetScreen(display, full: true);
                await SetScreen(await OpenDisplay(), full: false);
            }
            else
            {
                Require(model.BoardDistanceStandardActive, "A fresh profile opens with the standard Distance preference", checks);
                var display = await OpenDisplay();
                await Click(DisplayItem(display, "DockDistanceTextLarge"), "choose-large-font");
                Require(display.IsOpen && model.BoardDistanceLargeActive && model.BoardOnePageActive,
                    "Choosing large keeps One Page active until the mode is explicitly switched", checks);

                await SetScreen(display, full: true);
                await ClickMode(distance: true);
                var fullDistance = Record("fullscreen-distance-reference");
                await SetScreen(await OpenDisplay(), full: false);
                var normalDistance = Record("window-distance-reference");
                await ClickMode(distance: false);
                var normalOnePage = Record("window-one-page-before-selecting");
                var moved = normalOnePage.Pages.SelectMany(page => page.Slots.Skip(1).Where(slot =>
                        PageOf(normalDistance, slot.Subject) > 0 &&
                        PageOf(normalDistance, slot.Subject) != PageOf(normalDistance, page.Slots[0].Subject)))
                    .OrderByDescending(slot =>
                        PageOf(normalDistance, fullDistance.Pages[PageOf(fullDistance, slot.Subject)].Slots[0].Subject) !=
                        PageOf(normalDistance, slot.Subject))
                    .ThenByDescending(slot => PageOf(normalDistance, slot.Subject) != PageOf(fullDistance, slot.Subject))
                    .FirstOrDefault() ?? throw new InvalidOperationException("The fixture lacks a non-leading subject that distinguishes reading continuity.");
                anchor = moved.Subject;
                while (Plan().CurrentPage != moved.Page)
                {
                    int before = Plan().CurrentPage;
                    bool forward = before < moved.Page;
                    await Click(Named<Button>(window, forward ? "NextBoardPage" : "PreviousBoardPage"), "prepare-subject-page");
                    Require(Plan().CurrentPage == before + (forward ? 1 : -1), "The physical pager click moves exactly one page", checks);
                }
                var card = CardButtons(window).Single(button => ((BoardCard)button.CommandParameter!).SubjectId == anchor);
                await Click(card, "select-non-leading-homework");
                await WaitForNotice(() => model.HasDetail && !window.IsReadingOverlayAnimating);
                Require(Named<TextBlock>(window, "FullAssignmentBody").Text == homework.Single(row => row.Id == anchor).Body,
                    "The clicked non-leading homework opens its complete original text", checks);
                await Click(Named<Button>(window, "ReturnFromAssignmentDetail"), "return-from-homework");
                await WaitForNotice(() => !model.HasDetail && !window.IsReadingOverlayAnimating);

                var headline = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    button.GetVisualAncestors().OfType<NoticeStrip>().Any() && button.CommandParameter is SchoolNotice notice &&
                    notice.Id == notices[0].Id);
                await Click(headline, "read-urgent-notice");
                await WaitForNotice(() => model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);
                Require(model.SelectedNotice?.Id == notices[0].Id && Named<TextBlock>(window, "NoticeBody").Text == notices[0].Body,
                    "The clicked urgent notice opens its complete original text", checks);
                await Click(Named<Button>(window, "CloseNotices"), "return-from-notice");
                await WaitForNotice(() => !model.NoticeCenterOpen && !window.IsReadingOverlayAnimating);

                await ClickMode(distance: true);
                CheckAnchor("window-distance-after-notice");
                await SetScreen(await OpenDisplay(), full: true);
                CheckAnchor("fullscreen-distance");
                await ClickMode(distance: false);
                CheckAnchor("fullscreen-one-page");
                await ClickMode(distance: true);
                CheckAnchor("fullscreen-distance-after-switch");
                await Snapshot(window, output, "fullscreen-distance-anchor.png");
                await SetScreen(await OpenDisplay(), full: false);
                CheckAnchor("window-distance-restored");
                Require(model.BoardDistanceLargeActive, "Exiting fullscreen retains Distance and the large font preset", checks);
                await Snapshot(window, output, "window-distance-anchor.png");
            }

            exitedInDistance = model.BoardDistanceActive;
            await Click(Named<Button>(window, "WindowClose"), "exit-window");
            Require(!window.IsVisible, "The titlebar close ends the native window", checks);
            current = null;

            bool IsNormalViewport() => window.WindowState == WindowState.Normal &&
                Math.Abs(window.ClientSize.Width - 1280) < 2 && Math.Abs(window.ClientSize.Height - 720) < 2;

            LayoutReplay Plan() => board.CaptureLayoutReplay();

            LayoutReplay Record(string label)
            {
                var plan = Plan();
                layouts.Add(new
                {
                    label, viewport = WindowSize(window), state = window.WindowState.ToString(), model.BoardDistanceActive,
                    model.BoardDistanceLargeActive, page = plan.CurrentPage + 1,
                    pages = plan.Pages.Select(page => page.Slots.Select(slot => slot.Subject).ToArray()).ToArray()
                });
                return plan;
            }

            void CheckAnchor(string label)
            {
                var plan = Record(label);
                Require(anchor is not null && plan.CurrentPage == PageOf(plan, anchor) &&
                        CardButtons(window).Any(button => ((BoardCard)button.CommandParameter!).SubjectId == anchor),
                    $"{label} keeps the exact previously clicked subject {anchor} on the active page", checks);
            }

            async Task ClickMode(bool distance)
            {
                await Click(Named<Button>(window, distance ? "BoardModeDistance" : "BoardModeOnePage"),
                    distance ? "mode-distance" : "mode-one-page");
                await WaitForNotice(() => model.BoardDistanceActive == distance && !board.IsBoardAnimating);
            }

            async Task<Flyout> OpenDisplay()
            {
                var dock = Named<Button>(window, "DockDisplay");
                var flyout = (Flyout)dock.Flyout!;
                await Click(dock, "open-display-settings");
                await WaitForNotice(() => flyout.IsOpen && (flyout as DockFlyout)?.IsEntranceAnimating != true);
                return flyout;
            }

            async Task SetScreen(Flyout display, bool full)
            {
                var toggle = DisplayItem(display, "FullScreenToggle");
                Require(Equals(toggle.Content, full ? "全屏" : "退出全屏"), "The visible fullscreen action matches the current window state", checks);
                await Click(toggle, full ? "enter-fullscreen" : "leave-fullscreen");
                await WaitForNotice(() => !display.IsOpen && !board.IsBoardAnimating &&
                    (full ? window.WindowState == WindowState.FullScreen &&
                        (window.ClientSize.Width > 1282 || window.ClientSize.Height > 722) : IsNormalViewport()));
                await WaitForLayout();
                Record(full ? "entered-fullscreen" : "left-fullscreen");
            }

            async Task Click(Button button, string label)
            {
                Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 && button.Bounds.Height > 0,
                    $"{label} has a visible, enabled click target", checks);
                PixelPoint pixel = button.PointToScreen(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));
                nint target = TopLevel.GetTopLevel(button)?.TryGetPlatformHandle()?.Handle ?? 0;
                nint foreground = GetForegroundWindow();
                nint hit = WindowFromPoint(new TouchPoint { X = pixel.X, Y = pixel.Y });
                if (target == 0 || (foreground != mainHandle && foreground != target) || hit != target)
                    throw new InvalidOperationException($"{label}: point {pixel} hits HWND 0x{hit:X}, target 0x{target:X}, foreground 0x{foreground:X}, main 0x{mainHandle:X}.");
                if (!SetDockTestCursorPosition(pixel.X, pixel.Y))
                    throw new InvalidOperationException($"{label}: Windows could not position the mouse at {pixel}.");
                var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                button.AddHandler(Button.ClickEvent, OnClick, RoutingStrategies.Bubble, handledEventsToo: true);
                try
                {
                    NativeDisplayMouse(0x0002, 0, 0, 0, 0);
                    try { await Task.Delay(45, budget.Token); }
                    finally { NativeDisplayMouse(0x0004, 0, 0, 0, 0); }
                    await clicked.Task.WaitAsync(TimeSpan.FromSeconds(3), budget.Token);
                    clicks.Add(new { label, pixel.X, pixel.Y, popup = target != mainHandle });
                }
                finally { button.RemoveHandler(Button.ClickEvent, OnClick); }
                await WaitForLayout();

                void OnClick(object? sender, RoutedEventArgs args) => clicked.TrySetResult();
            }
        }

        static int PageOf(LayoutReplay plan, string subject) =>
            Array.FindIndex(plan.Pages, page => page.Slots.Any(slot => slot.Subject == subject));

        static Button DisplayItem(Flyout flyout, string id) =>
            ((Control)flyout.Content!).GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == id);
    }

    [DllImport("user32.dll", EntryPoint = "mouse_event")]
    private static extern void NativeDisplayMouse(uint flags, uint dx, uint dy, uint data, nuint extraInfo);
}
