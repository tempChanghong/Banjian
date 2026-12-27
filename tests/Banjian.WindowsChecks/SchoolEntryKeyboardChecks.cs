using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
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
    [ComImport, Guid("37C994E7-432B-4834-A2F7-DCE1F13B834B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITipInvocation
    {
        void Toggle(IntPtr window);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadKeyboardLayout(string keyboardId, uint flags);
    [DllImport("user32.dll")]
    private static extern IntPtr ActivateKeyboardLayout(IntPtr layout, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extraInfo);

    [SupportedOSPlatform("windows")]
    private static async Task CheckNativeEntryKeyboard(Window window, TextBox editor, List<string> checks, string output,
        bool publishHomework = true, string screenshot = "02b-native-keyboard-docked.png")
    {
        IntPtr previous = GetKeyboardLayout(0);
        var keyboardExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            "microsoft shared", "ink", "TabTip.exe");
        var keyboardClass = Type.GetTypeFromCLSID(new Guid("4CE576FA-83DC-4F88-951C-9D0782B4E376"), throwOnError: true)!;
        var shell = (ITipInvocation)Activator.CreateInstance(keyboardClass)!;
        bool openedByTest = false;
        try
        {
            window.Activate();
            editor.Focus();
            await WaitForLayout();
            _ = LoadKeyboardLayout("00000804", 1);
            long activeLanguage = GetKeyboardLayout(0).ToInt64() & 0xffff;
            using var process = Process.Start(new ProcessStartInfo(keyboardExe) { UseShellExecute = true });
            await Task.Delay(750);
            if (window.InputPane?.State != InputPaneState.Open)
            {
                shell.Toggle(GetDesktopWindow());
                openedByTest = true;
            }
            var end = DateTime.UtcNow.AddSeconds(6);
            while (window.InputPane?.State != InputPaneState.Open && DateTime.UtcNow < end)
                await Task.Delay(100);
            var pane = window.InputPane;
            Console.WriteLine($"Native keyboard: active LANGID=0x{activeLanguage:x}, state={pane?.State}, bounds={pane?.OccludedRect}");
            Require(activeLanguage == 0x0804 && pane?.State == InputPaneState.Open && pane.OccludedRect.Height > 0,
                "The real Windows touch keyboard opens in the Chinese input layout", checks);
            await WaitForLayout();
            var action = Named<Button>(window, publishHomework ? "LivePublish" : "LiveCloseEditor");
            Rect overlap = pane!.OccludedRect.Intersect(new Rect(window.ClientSize));
            var form = Named<ScrollViewer>(window, "LiveFormScroll");
            Require(editor.TranslatePoint(default, form) is {Y: >= -1} && editor.TranslatePoint(new(0, editor.Bounds.Height), form) is
                    {Y: var editorBottom} && editorBottom <= form.Bounds.Height + 1,
                "Native input pane scrolls the focused editor fully into its viewport", checks);
            var footer = Named<Border>(window, "LiveFooter");
            Require(overlap.Height > 0 && footer.TranslatePoint(new(0, footer.Bounds.Height), window) is { Y: var footerBottom } &&
                    Math.Abs(footerBottom - overlap.Top) <= 1 &&
                    action.TranslatePoint(new Point(0, action.Bounds.Height), window) is { Y: var actionBottom } &&
                    actionBottom <= footerBottom && action.Bounds.Height >= 44 && editor.IsFocused,
                publishHomework
                    ? "The real docked keyboard meets the footer with no gap and leaves direct publish reachable"
                    : "The real docked keyboard meets the footer with no gap and leaves Close reachable", checks);
            IntPtr handle = window.TryGetPlatformHandle()!.Handle;
            string savedDraft = editor.Text ?? "";
            const string before = "请第 5 题。";
            editor.Text = before;
            const int insertAt = 1;
            editor.CaretIndex = insertAt;
            var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().First();
            var model = (BoardViewModel)window.DataContext!;
            await StartPinyin();
            string? preedit = presenter.PreeditText;
            Require(!string.IsNullOrEmpty(preedit) && editor.Text == before,
                "Microsoft Pinyin has real uncommitted preedit text inside the draft", checks);
            var quickWord = Named<Button>(window, "LivePhraseComplete");
            await Invoke(quickWord);
            Require(editor.Text == before && editor.IsFocused && presenter.PreeditText == preedit &&
                    Named<TextBlock>(window, "LiveQuickInputHint").IsEffectivelyVisible,
                "A quick word leaves the real Pinyin candidate and original draft untouched before confirmation", checks);

            SendKey(0x1B);
            await WaitForNotice(() => string.IsNullOrEmpty(presenter.PreeditText));
            Require(model.EntryOpen && !model.HasLiveJob && editor.IsFocused && editor.Text == before && editor.CaretIndex == insertAt,
                "Hardware Escape cancels real Pinyin without closing the sheet or changing the draft", checks);
            await StartPinyin();
            SendKey(0x0D);
            await WaitForNotice(() => string.IsNullOrEmpty(presenter.PreeditText));
            Require(model.EntryOpen && !model.HasLiveJob && editor.IsFocused,
                "Hardware Enter resolves real Pinyin without publishing the homework", checks);

            editor.Text = before;
            editor.CaretIndex = insertAt;
            await StartPinyin();
            SendKey(0x20);
            await WaitForNotice(() => string.IsNullOrEmpty(presenter.PreeditText) && editor.Text != before);
            string committed = editor.Text!;
            int candidateLength = committed.Length - before.Length;
            Require(candidateLength > 0 && committed[..insertAt] == before[..insertAt] &&
                    committed[(insertAt + candidateLength)..] == before[insertAt..] &&
                    committed.Substring(insertAt, candidateLength).All(ch => ch is >= '\u4e00' and <= '\u9fff'),
                "Only the manually confirmed Chinese candidate is committed at the original insertion point", checks);
            await Invoke(quickWord);
            int expectedCaret = insertAt + candidateLength + "完成".Length;
            Require(editor.Text == committed.Insert(insertAt + candidateLength, "完成") &&
                    editor.CaretIndex == expectedCaret && editor.IsFocused &&
                    !window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetAutomationId(label) == "LiveQuickInputHint"),
                "After confirmation, the next tap inserts at the candidate's end and clears the hint", checks);
            await Snapshot(window, output, screenshot);
            editor.Text = savedDraft;
            if (publishHomework)
            {
                await Invoke(action);
                await WaitForNotice(() => !model.HasLiveJob && model.LiveSaveNotice.Contains("已保存到", StringComparison.Ordinal));
                Require(!model.EntryOpen && model.ShowLiveSaveNotice, "While the native keyboard is up, save succeeds and returns to the homework board", checks);
            }
            else
            {
                await Invoke(action);
                var dock = Named<Button>(window, "OpenEntry");
                Require(!model.EntryOpen && !editor.IsEffectivelyVisible && dock.IsFocused &&
                        string.IsNullOrEmpty(presenter.PreeditText) && !model.HasLiveJob,
                    "Closing above the native keyboard returns focus to the dock without residual composition or publication", checks);
                if (openedByTest)
                {
                    if (window.InputPane?.State == InputPaneState.Open) shell.Toggle(GetDesktopWindow());
                    await WaitForNotice(() => window.InputPane?.State != InputPaneState.Open);
                    openedByTest = false;
                    Require(window.InputPane?.State != InputPaneState.Open,
                        "The fixture releases its manually opened native keyboard before reopening the editor", checks);
                }
                else
                {
                    await WaitForNotice(() => window.InputPane?.State != InputPaneState.Open);
                    Require(window.InputPane?.State != InputPaneState.Open,
                        "The automatically opened native input pane closes naturally after leaving the editor", checks);
                }
                Require(window is MainWindow { IsQuickEntryAnimating: false } && dock.IsFocused,
                    "The native input pane change leaves no pending sheet animation or lost dock focus", checks);
                await Invoke(dock);
                Require(editor.Text == savedDraft && !editor.IsFocused && window.InputPane?.State != InputPaneState.Open,
                    "Reopening restores the draft without re-opening the native input pane", checks);
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
            }

            async Task StartPinyin()
            {
                SendKey(0x4E);
                await Task.Delay(160);
                SendKey(0x49);
                await WaitForLayout();
                await WaitForNotice(() => !string.IsNullOrEmpty(presenter.PreeditText));
            }

            void SendKey(byte key)
            {
                if (GetForegroundWindow() != handle || !editor.IsFocused)
                    throw new InvalidOperationException("The test editor lost foreground input.");
                keybd_event(key, 0, 0, UIntPtr.Zero);
                keybd_event(key, 0, 2, UIntPtr.Zero);
            }
        }
        finally
        {
            if (openedByTest && window.InputPane?.State == InputPaneState.Open) shell.Toggle(GetDesktopWindow());
            _ = ActivateKeyboardLayout(previous, 0);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    [SupportedOSPlatform("windows")]
    private static int CheckTouchKeyboardTrigger(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var checks = new List<string>();
        string? failure = "Touch keyboard trigger checks did not finish.";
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
                int showCalls = 0;
                int toggleCalls = 0;
                window.TouchKeyboardShow = _ => { showCalls++; return Task.FromResult(true); };
                window.TouchKeyboardToggle = _ => { toggleCalls++; return Task.FromResult(true); };
                CloakBeforeShow(window);
                window.Show();
                await WaitForLayout();
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                var editor = Named<TextBox>(window, "LiveAssignmentEditor");
                var optional = Named<TextBox>(window, "LiveOptional");
                await WaitForLayout();

                Require(editor.Focus(), "the entry editor takes programmatic focus", checks);
                await WaitForLayout();
                Require(optional.Focus(NavigationMethod.Tab), "the optional field takes tab focus", checks);
                await WaitForLayout();
                RaisePointer(window, optional, PointerType.Mouse);
                Require(editor.Focus(), "the entry editor takes programmatic focus after a mouse press", checks);
                await WaitForLayout();
                Require(showCalls == 0,
                    "programmatic focus, tab focus and mouse presses never auto-show the touch keyboard", checks);

                RaisePointer(window, Named<Button>(window, "LiveToggleKeyboard"), PointerType.Touch);
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
                Require(optional.Focus(NavigationMethod.Tab) && showCalls == 0,
                    "Hardware Tab immediately after a composer touch cannot request the touch keyboard", checks);

                Require(optional.Focus(), "focus moves away from the editor before the touch sequence", checks);
                await WaitForLayout();
                RaisePointer(window, editor, PointerType.Touch);
                Require(editor.Focus(), "a touch pointer followed by focus moves to the editor", checks);
                await WaitForLayout();
                Require(showCalls == 1,
                    "a touch pointer press followed by text focus requests the touch keyboard once", checks);

                Require(optional.Focus(), "focus returns to the optional field after the keyboard is closed", checks);
                await WaitForLayout();
                Require(showCalls == 1, "programmatic focus after the touch sequence never auto-shows the keyboard", checks);

                RaisePointer(window, optional, PointerType.Touch);
                await WaitForLayout();
                Require(showCalls == 2,
                    "tapping the already focused editor requests the keyboard again after it was closed", checks);

                InjectInputPane(window, new Rect(0, window.ClientSize.Height - 240, window.ClientSize.Width, 240));
                await WaitForLayout();
                RaisePointer(window, optional, PointerType.Touch);
                await WaitForLayout();
                Require(showCalls == 2,
                    "tapping a focused editor never re-requests an input pane that is already open", checks);

                var toggle = Named<Button>(window, "LiveToggleKeyboard");
                Require(toggle.IsEffectivelyVisible && toggle.Bounds.Height >= 44,
                    "the explicit composer keyboard action is a visible touch-size control", checks);
                await Invoke(toggle);
                Require(toggleCalls == 1 && optional.IsFocused,
                    "the composer keyboard action toggles without stealing focus from the active editor", checks);
                await Snapshot(window, output, "touch-keyboard-composer-840x600.png");

                InjectInputPane(window, null, InputPaneState.Closed);
                await WaitForLayout();
                window.Close();
                window = null;

                string startupProfile = Path.Combine(output, "startup-" + Guid.NewGuid().ToString("N"));
                var startup = await OpenStartup(startupProfile, 820, 540,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, presetReader: () => null));
                window = startup.Window;
                int startupToggleCalls = 0;
                int startupShowCalls = 0;
                window.TouchKeyboardToggle = _ => { startupToggleCalls++; return Task.FromResult(true); };
                window.TouchKeyboardShow = _ => { startupShowCalls++; return Task.FromResult(true); };
                var startupToggle = Named<Button>(window, "StartupToggleKeyboard");
                var startupScroll = Named<ScrollViewer>(window, "StartupLoginScroll");
                Require(startup.Model.StartupLoginOpen && startupToggle.Bounds.Height >= 44 &&
                    startupScroll.Extent.Width <= startupScroll.Viewport.Width + 1,
                    "the 820x540 login page keeps the keyboard action touch-sized without horizontal overflow", checks);
                await Invoke(startupToggle);
                Require(startupToggleCalls == 1 && startupShowCalls == 0 && showCalls == 2,
                    $"the login keyboard action toggles exactly once, without a second auto-show from its fallback focus (toggle={startupToggleCalls}, startupShow={startupShowCalls}, prevShow={showCalls})", checks);
                await Snapshot(window, output, "touch-keyboard-login-820x540.png");
                RaisePointer(window, startupScroll, PointerType.Pen);
                Require(Named<TextBox>(window, "StartupSchoolCode").Focus(NavigationMethod.Tab) && startupShowCalls == 0,
                    "Touching the login surface does not arm automatic keyboard display for unrelated focus", checks);

                failure = null;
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
        File.WriteAllText(Path.Combine(output, "touch-keyboard-trigger.json"),
            JsonSerializer.Serialize(new { checks, failure }, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null ? 0 : 1;
    }

    private static void RaisePointer(MainWindow window, Control source, PointerType type)
    {
        using var pointer = new Avalonia.Input.Pointer(1, type, true);
        var args = new PointerPressedEventArgs(source, pointer, window, new Point(4, 4),
            (ulong)Environment.TickCount64, default, KeyModifiers.None, 1);
        source.RaiseEvent(args);
    }

    private static void InjectInputPane(MainWindow window, Rect? area, InputPaneState? state = null)
    {
        typeof(MainWindow).GetMethod("InputPaneChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [null, new InputPaneStateEventArgs(
                state ?? (area is null ? InputPaneState.Closed : InputPaneState.Open), null, area ?? default)]);
    }
}
