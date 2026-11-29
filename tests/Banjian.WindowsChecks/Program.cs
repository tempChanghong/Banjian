using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static class DesktopChecks
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length != 1)
        {
            Console.Error.WriteLine("Usage on an interactive Windows desktop: Banjian.WindowsChecks <evidence-directory>");
            return 2;
        }
        string output = Path.GetFullPath(args[0]);
        // Creating a new profile per run ensures the test never opens user data.
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        var windowSizes = new List<object>();
        string? error = null;
        MainWindow? window = null;

        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var first = await Open(profile, 1500, 900);
                window = first.Window;
                Require(window.TryGetPlatformHandle() is { Handle: var handle } && handle != 0,
                    "Live Win32 main window", checks);
                Require(first.Model.BoardColumns == 3 && first.Model.BoardCards.Count == 5, "Six subjects including the featured assignment", checks);
                var allCards = window.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.CommandParameter is BoardCard).ToArray();
                Require(allCards.Length == 6 && allCards.All(button =>
                    button.TranslatePoint(new Point(0, button.Bounds.Height), window) is { } bottom &&
                    bottom.Y <= window.ClientSize.Height), "All six cards fit in the wide first viewport", checks);
                windowSizes.Add(WindowSize(window));
                await Snapshot(window, output, "01-board-wide.png");

                var feature = window.GetVisualDescendants().OfType<Button>().Single(button =>
                    ReferenceEquals(button.CommandParameter, first.Model.Featured));
                await Invoke(feature);
                Require(first.Model.HasDetail && first.Model.Detail!.Body.Contains("参数"), "Open original long assignment in the same window", checks);
                await Invoke(window.GetVisualDescendants().OfType<Button>().First(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, first.Model.CloseDetailCommand)));
                Require(!first.Model.HasDetail, "Close detail back to the board", checks);

                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(first.Model.Editing && first.Model.ShowBoard && first.Model.BoardColumns == 2, "Wide quick entry keeps a two-column public board", checks);
                var editor = Named<TextBox>(window, "AssignmentEditor");
                Require(editor.IsFocused, "Opening entry focuses the main editor", checks);
                string[] inputs = ["背诵《登高》，并补全赏析。", "完成圆锥曲线第 5 题。", "默写 Unit 5 词汇。", "第 41 页电容器第 4 题，提交到走班 A 组。"];

                for (int i = 0; i < inputs.Length; i++)
                {
                    var row = first.Model.EntryRows[i];
                    var tab = window.GetVisualDescendants().OfType<Button>().Single(button =>
                        ReferenceEquals(button.Command, first.Model.SelectSubjectCommand) && ReferenceEquals(button.CommandParameter, row));
                    if (i > 0) await Invoke(tab);
                    editor.SetCurrentValue(TextBox.TextProperty, inputs[i]);
                    await WaitForLayout();
                }
                Require(first.Model.EntryRows.Select(row => row.Body).SequenceEqual(inputs) &&
                    first.Model.TargetLabel == "走班 · 物理 A 组", "Four actual editor entries preserve their text and course-group target", checks);
                await Snapshot(window, output, "02-entry-wide.png");

                first.Model.Resize(window.ClientSize.Width, window.ClientSize.Height, true, 220);
                await WaitForLayout();
                var entry = Named<Border>(window, "EntrySurface");
                Require(!first.Model.ShowBoard && entry.Padding.Bottom == 220 && editor.Text == inputs[3],
                    "Keyboard-inset simulation switches the live editor to full width without clearing text", checks);
                await Snapshot(window, output, "03-keyboard-inset.png");
                first.Model.Resize(window.ClientSize.Width, window.ClientSize.Height, false, 0);

                await Invoke(Named<Button>(window, "CloseEntry"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(editor.Text == inputs[3] && first.Model.EntryRows.Select(row => row.Body).SequenceEqual(inputs),
                    "Closing and reopening editing on the same board retains drafts", checks);
                await Invoke(Named<Button>(window, "ReviewEntry"));
                Require(first.Model.Reviewing, "Normal review command opens an in-window review", checks);
                window.Close();
                window = null;

                var second = await Open(profile, 1160, 720);
                window = second.Window;
                Require(second.Model.BoardColumns == 2, "1160 DIP display retains two readable columns", checks);
                windowSizes.Add(WindowSize(window));
                await Snapshot(window, output, "04-board-narrow.png");
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(second.Model.Editing && !second.Model.ShowBoard &&
                    second.Model.EntryRows.Select(row => row.Body).SequenceEqual(inputs), "Restart recovers four drafts in a full-width narrow editor", checks);
                await Snapshot(window, output, "05-entry-narrow.png");
                await Invoke(Named<Button>(window, "ReviewEntry"));
                await Snapshot(window, output, "06-review-narrow.png");
                await Invoke(Named<Button>(window, "SubmitEntry"));
                Require(second.Model.ShowingResults && second.Model.SubmittedCount == 3 && second.Model.HasPendingRows,
                    "Normal submit shows three saved subjects and one uncertain result", checks);
                Guid original = second.Model.EntryRows.Single(row => row.HasPending).Receipt!.RequestId;
                string ledger = Path.Combine(profile, "trial-receipts.json");
                byte[] committed = File.ReadAllBytes(ledger);
                await Snapshot(window, output, "07-pending-narrow.png");
                window.Close();
                window = null;

                var third = await Open(profile, 1160, 720);
                window = third.Window;
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(third.Model.ShowingResults && third.Model.EntryRows.Single(row => row.HasPending).Receipt!.RequestId == original,
                    "Pending watermark reopens with the exact original request", checks);
                var verify = window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Name == "VerifyReceipt");
                await Invoke(verify);
                Require(!third.Model.HasPendingRows && third.Model.SubmittedCount == 4 &&
                        File.ReadAllBytes(ledger).SequenceEqual(committed), "Read-only UI lookup confirms four without rewriting the ledger", checks);
                await Snapshot(window, output, "08-verified-narrow.png");

                await Invoke(Named<Button>(window, "WindowMaximize"));
                Require(window.WindowState == WindowState.Maximized, "Window button maximizes the existing window", checks);
                await Invoke(Named<Button>(window, "WindowMaximize"));
                Require(window.WindowState == WindowState.Normal, "Window button restores the existing window", checks);
                await Invoke(Named<Button>(window, "WindowMinimize"));
                Require(window.WindowState == WindowState.Minimized, "Window button minimizes the existing window", checks);
                window.WindowState = WindowState.Normal;
                await WaitForLayout();
                await Invoke(Named<Button>(window, "WindowClose"));
                Require(!window.IsVisible, "Window close exits the same window", checks);
                window = null;
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                string status = error is null ? "PASSED" : "FAILED";
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status, checks, error, os = Environment.OSVersion.VersionString, windowSizes,
                    source = "Avalonia render of the live Win32 window; keyboard occlusion simulated"
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;
    }

    private static async Task<(MainWindow Window, BoardViewModel Model)> Open(string profile, int width, int height)
    {
        var model = new BoardViewModel(profile);
        var window = new MainWindow { DataContext = model, Width = width, Height = height };
        window.Show();
        await WaitForLayout();
        return (window, model);
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing UI element: {name}");

    private static async Task Invoke(Button button)
    {
        if (!button.IsEffectivelyVisible || !button.IsEnabled) throw new InvalidOperationException($"Unavailable UI element: {button.Name}");
        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        await WaitForLayout();
    }

    private static async Task WaitForLayout()
    {
        await Task.Delay(110);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static object WindowSize(Window window) =>
        new { window.ClientSize.Width, window.ClientSize.Height, scale = window.RenderScaling };

    private static async Task Snapshot(Window window, string output, string name)
    {
        await WaitForLayout();
        double scale = window.RenderScaling;
        var pixels = new PixelSize((int)Math.Ceiling(window.ClientSize.Width * scale), (int)Math.Ceiling(window.ClientSize.Height * scale));
        using var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(output, name), new PngBitmapEncoderOptions());
    }

    private static void Require(bool condition, string description, List<string> checks)
    {
        if (!condition) throw new InvalidOperationException(description);
        checks.Add(description);
        Console.WriteLine("PASS " + description);
    }
}
