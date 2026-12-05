using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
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
}
