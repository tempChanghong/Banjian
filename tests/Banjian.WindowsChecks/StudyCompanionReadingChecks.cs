using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    internal static int CheckStudyCompanionReading(string output, Func<AppBuilder, AppBuilder>? configure = null)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var builder = AppBuilder.Configure(() => new App { Profile = Path.Combine(output, "profile") });
        if (configure is null) builder.UsePlatformDetect().SetupWithoutStarting();
        else configure(builder).SetupWithoutStarting();

        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        string? error = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var frame = new StudyBoardFrame(Guid.NewGuid(), new DateOnly(2026, 12, 5), 0, 0, 840, 600,
                    [new("study-work", "物理", "课堂习题", "写出解题过程。")],
                    [new("自习提醒", "完成后整理桌面。")], "高二四班");
                byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(frame,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)) + "\n");
                using var firstParent = new CompanionFrameStream(payload);
                var (window, model) = await Show(firstParent);
                try
                {
                    Require(model.BoardOnePageActive, "Companion starts in one-page mode", checks);
                    Require(model.NoticeHeading == "学校通知 · 1 条" &&
                            window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == model.NoticeHeading),
                        "A real study notice is labelled as a school notice on the board", checks);
                    int readingChanges = 0;
                    model.BoardReadingModeChangedByUser += () => readingChanges++;
                    var distance = window.GetVisualDescendants().OfType<Button>()
                        .Single(button => Equals(button.Content, "远观"));
                    await Invoke(distance);
                    Require(model.BoardDistanceActive && readingChanges == 1,
                        "Companion uses the shared reading-mode command", checks);

                    await Invoke(CardButtons(window).Single());
                    Require(model.HasDetail && Named<Button>(window, "ReturnFromDetail").IsFocused,
                        "Opening an assignment focuses its return control", checks);
                    await Escape(window, Named<Button>(window, "ReturnFromDetail"));
                    Require(window.IsVisible && !model.HasDetail && distance.IsFocused,
                        "Escape closes the assignment and refocuses the active reading tab", checks);

                    await Invoke(Named<Button>(window, "OpenNotices"));
                    Require(model.NoticeCenterOpen && Named<Button>(window, "ReturnFromNotice").IsFocused,
                        "Opening a notice list focuses its return control", checks);
                    await Escape(window, Named<Button>(window, "ReturnFromNotice"));
                    Require(window.IsVisible && !model.NoticeCenterOpen && distance.IsFocused,
                        "Escape closes the notices and keeps the companion open", checks);
                    await Escape(window, distance);
                    Require(!window.IsVisible, "Escape from the board returns to self-study", checks);
                }
                finally { if (window.IsVisible) window.Close(); }

                using var secondParent = new CompanionFrameStream(payload);
                var (second, secondModel) = await Show(secondParent);
                try
                {
                    await Invoke(Named<Button>(second, "OpenNotices"));
                    Require(secondModel.NoticeCenterOpen, "The second companion is in the notice reader", checks);
                    await Invoke(Named<Button>(second, "ReturnToStudy"));
                    Require(!second.IsVisible, "Return to self-study closes the window from the reader", checks);
                }
                finally { if (second.IsVisible) second.Close(); }
            }
            catch (Exception failure) { error = failure.ToString(); }
            finally
            {
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", checks, error,
                    platform = configure is null ? "Win32" : "Avalonia Headless"
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        if (error is not null) Console.Error.WriteLine(error);
        return error is null ? 0 : 1;

        async Task<(StudyCompanionWindow Window, BoardViewModel Model)> Show(Stream parent)
        {
            var session = await StudyCompanionSession.ReadAsync(parent, stop.Token);
            var window = new StudyCompanionWindow(session) { Width = 840, Height = 600 };
            if (configure is null && CloakWindows) CloakBeforeShow(window);
            window.Show();
            await WaitForLayout();
            return (window, (BoardViewModel)window.DataContext!);
        }

        async Task Escape(Window window, Button focused)
        {
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            focused.RaiseEvent(key);
            await WaitForLayout();
            if (!key.Handled) throw new InvalidOperationException($"Unhandled Escape in {window.Title}.");
        }
    }

    private sealed class CompanionFrameStream(byte[] frame) : MemoryStream(frame)
    {
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            Position < Length ? base.ReadAsync(buffer, token) : new(_exit.Task.WaitAsync(token));

        protected override void Dispose(bool disposing)
        {
            if (disposing) _exit.TrySetResult(0);
            base.Dispose(disposing);
        }
    }
}
