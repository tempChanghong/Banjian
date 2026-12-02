using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private const uint DwmCloak = 13;
    private const uint DwmCloaked = 14;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, in int value, uint size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out uint value, uint size);

    [SupportedOSPlatform("windows")]
    private static int CheckEntryPreview(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var checks = new List<string>();
        var sizes = new List<object>();
        string? error = null;
        bool complete = false;
        MainWindow? current = null;
        var desktop = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure(() => new App { Profile = profile, EntryPreview = true }).UsePlatformDetect().SetupWithLifetime(desktop);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                const string draft = "完成练习册第 18 页，写出推导过程。";
                var appWindow = desktop.MainWindow as MainWindow ??
                    throw new InvalidOperationException("App did not prepare the preview window.");
                var wide = await OpenPreview(1280, 720, appWindow);
                await Invoke(SubjectButton(wide, "数学"));
                var model = (BoardViewModel)wide.DataContext!;
                Require(model.HasSingleLiveTarget && model.SingleLiveTargetDescription == "行政班" &&
                    Named<Border>(wide, "LiveSingleTarget").IsEffectivelyVisible && model.CanEditLiveDraft,
                    "The administrative class is shown on one row and is selected automatically", checks);
                var editor = Named<TextBox>(wide, "LiveAssignmentEditor");
                editor.Text = draft;
                await WaitForLayout();
                Require(model.EditorText == draft && !model.CanPublishLive &&
                    !Named<Button>(wide, "LivePublish").IsEffectivelyEnabled,
                    "Preview lets the user write an otherwise publishable assignment while school publication is disabled", checks);
                await Snapshot(wide, output, "01-preview-1280x720.png");
                await Invoke(Named<Button>(wide, "LiveCloseEditor"));
                Require(!model.ShowLiveComposer, "The preview sheet can be collapsed in the same window", checks);
                wide.Close();

                var narrow = await OpenPreview(840, 600);
                model = (BoardViewModel)narrow.DataContext!;
                if (model.ActiveSubject != "数学")
                    await Invoke(SubjectButton(narrow, "数学"));
                Require(Named<TextBox>(narrow, "LiveAssignmentEditor").Text == draft,
                    "A new window and view model restore the original draft from the preview profile", checks);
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

                await Invoke(SubjectButton(narrow, "物理"));
                var targets = model.LiveTargets.Select(row => row.Scope).ToArray();
                Require(model.HasMultipleLiveTargets && targets.Length == 2 &&
                    targets.Any(target => target.Contains("A", StringComparison.Ordinal)) &&
                    targets.Any(target => target.Contains("B", StringComparison.Ordinal)) &&
                    model.LiveTargets.All(row => !row.IsSelected) && !model.CanEditLiveDraft,
                    "Physics A and B are both offered and no course group is chosen automatically", checks);
                await Snapshot(narrow, output, "02-preview-840x600.png");
                await Invoke(Target(narrow, targets.Single(target => target.Contains("B", StringComparison.Ordinal))));
                Require(model.CanEditLiveDraft && model.LiveTargets.Single(row => row.IsSelected).Scope.Contains("B", StringComparison.Ordinal),
                    "Explicitly choosing a course group opens its own editable draft", checks);
                var narrowEditor = Named<TextBox>(narrow, "LiveAssignmentEditor");
                var heading = Named<TextBlock>(narrow, "LiveBodyHeading");
                var form = Named<ScrollViewer>(narrow, "LiveFormScroll");
                await WaitForNotice(() => BodyPreviewVisible(form, heading, narrowEditor));
                Require(!narrowEditor.IsFocused,
                    "Choosing a course group reveals the editor heading and writing area without moving focus into the text box", checks);
                await Snapshot(narrow, output, "03-preview-840x600-group-b.png");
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
                DataContext = SchoolEntryPreview.CreateBoard(profile)
            };
            var model = (BoardViewModel)window.DataContext!;
            window.Width = width;
            window.Height = height;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
            int enabled = 1;
            if (handle == 0 || DwmSetWindowAttribute(handle, DwmCloak, in enabled, sizeof(int)) < 0)
                throw new InvalidOperationException("Could not hide the preview test window before showing it.");
            current = window;
            window.Show();
            await WaitForLayout();
            Require(window.TryGetPlatformHandle() is { Handle: not 0 } && window.ClientSize == new Size(width, height),
                $"Native Windows preview window measures {width}×{height} DIP", checks);
            Require(DwmGetWindowAttribute(handle, DwmCloaked, out uint cloak, sizeof(uint)) == 0 &&
                (cloak & 1) != 0 && GetForegroundWindow() != handle,
                $"The {width}×{height} test window stays hidden and does not activate", checks);
            sizes.Add(WindowSize(window));
            Require(model.SyncLabel == "录入预览" && window.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.IsEffectivelyVisible && label.Text == "录入预览"),
                $"The preview status is shown at {width}×{height}", checks);
            Require(!model.OpenNoticeConnectionCommand.CanExecute(null) && !model.ConnectNoticesCommand.CanExecute(null),
                $"The preview keeps school connection unavailable at {width}×{height}", checks);
            await Invoke(Named<Button>(window, "OpenEntry"));
            var surface = Named<Border>(window, "LiveEntrySurface");
            Require(model.ShowLiveComposer && surface.IsEffectivelyVisible &&
                !Named<Border>(window, "EntrySurface").IsEffectivelyVisible,
                $"The entry button opens the new same-window composer and the old editor stays hidden at {width}×{height}", checks);
            Require(surface.TranslatePoint(default, window) is { X: >= 0, Y: >= 0 } &&
                surface.TranslatePoint(new Point(surface.Bounds.Width, surface.Bounds.Height), window) is { } bottom &&
                bottom.X <= width + 1 && bottom.Y <= height + 1,
                $"The new composer fits within the {width}×{height} window", checks);
            return window;
        }
    }
}
