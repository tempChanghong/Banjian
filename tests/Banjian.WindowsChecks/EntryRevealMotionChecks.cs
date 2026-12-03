using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Threading;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed record RevealFrame(double Milliseconds, double Offset, double Viewport, bool Animating,
        bool EditorFocused, bool InputPaneOpen);

    [SupportedOSPlatform("windows")]
    private static int CheckEntryRevealMotion(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var checks = new List<string>();
        var sizes = new List<object>();
        var traces = new Dictionary<string, List<RevealFrame>>();
        MainWindow? current = null;
        string? error = "The entry reveal checks did not finish.";
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                Require(CloakWindows || InitializeTouchInjection(1, 3),
                    CloakWindows ? "Cloaked fixture uses the same selection commands" : "Win32 touch injection is available", checks);
                foreach ((int width, int height) in new[] { (840, 600), (1280, 720) })
                {
                    string size = $"{width}x{height}";
                    var model = SchoolEntryPreview.CreateBoard(Path.Combine(profile, size));
                    var window = new MainWindow(BoardPresentation.Spread)
                    {
                        DataContext = model, Width = width, Height = height, AnimationPreference = () => true
                    };
                    current = window;
                    if (CloakWindows) CloakBeforeShow(window);
                    window.Show();
                    await WaitForLayout();
                    if (!CloakWindows)
                    {
                        window.Topmost = true;
                        window.Activate();
                        await Await(() => GetForegroundWindow() == window.TryGetPlatformHandle()?.Handle, "foreground window");
                    }
                    Require(window.ClientSize == new Size(width, height), $"{size}: expected client size", checks);
                    sizes.Add(WindowSize(window));

                    var dock = Named<Button>(window, "OpenEntry");
                    await Invoke(dock);
                    await Await(() => !window.IsQuickEntryAnimating, "open the editor");
                    var composer = Named<LiveHomeworkComposer>(window, "LiveComposer");
                    var form = Named<ScrollViewer>(window, "LiveFormScroll");
                    var editor = Named<TextBox>(window, "LiveAssignmentEditor");
                    var heading = Named<TextBlock>(window, "LiveBodyHeading");
                    var close = Named<Button>(window, "LiveCloseEditor");
                    const string draft = "画出电路图，逐步说明选择测量位置的理由。";

                    await ResetCourse();
                    Require(form.Offset.Y <= 1 && !model.CanEditLiveDraft && !composer.IsBodyRevealAnimating,
                        $"{size}: selecting physics alone does not reveal an unchosen course group", checks);
                    if (width == 1280)
                    {
                        Require(PreviewVisible(), $"{size}: the first two lines already fit before choosing a group", checks);
                        var still = await Record("already-visible", () => SelectGroup(touch: true));
                        Require(model.CanEditLiveDraft && still.All(frame => !frame.Animating && frame.Offset <= 1) &&
                                FocusStaysOutOfEditor(),
                            $"{size}: choosing a visible group leaves the viewport and input focus in place", checks);
                        window.Close();
                        current = null;
                        continue;
                    }

                    bool simulatedInset = ExpectedOffset() < 24;
                    if (simulatedInset)
                    {
                        // The sample board has only four subjects. Reduce its available height without
                        // opening the native keyboard so the reveal path has real content to scroll.
                        model.Resize(width, height, true, 160);
                        await WaitForLayout();
                    }
                    Require(!PreviewVisible(), $"{size}: the course preview needs room ({(simulatedInset ? "simulated bottom inset" : "ordinary viewport")})", checks);
                    var group = model.LiveTargets[0];
                    var selectButton = Target(window, group.Scope);
                    if (!CloakWindows) selectButton.Focus();
                    double exactOffset = ExpectedOffset();
                    var animated = await Record("valid-course", () => SelectGroup(touch: true));
                    Require(exactOffset > 0 && Math.Abs(form.Offset.Y - exactOffset) <= 2 && PreviewVisible() &&
                            animated.Any(frame => frame.Animating && frame.Offset > .1 && frame.Offset < exactOffset - .1) &&
                            animated.Zip(animated.Skip(1)).All(pair => pair.First.Offset <= pair.Second.Offset + .1),
                        $"{size}: course selection eases forward to just reveal the heading and first two lines", checks);
                    Require((CloakWindows || selectButton.IsFocused) && FocusStaysOutOfEditor() &&
                            animated.All(frame => !frame.EditorFocused && !frame.InputPaneOpen),
                        $"{size}: the destination retains focus without opening the input pane", checks);

                    await ResetCourse();
                    await Record("replaced", async () =>
                    {
                        await StartInFlight();
                        SelectSubject("数学");
                        SelectSubject("物理");
                        form.ScrollToHome();
                    });
                    Require(!model.CanEditLiveDraft && form.Offset.Y <= 1 && !composer.IsBodyRevealAnimating,
                        $"{size}: an invalid replacement destination stops the old reveal", checks);

                    await ResetCourse();
                    double manualOffset = -1;
                    await Record("manual-scroll", async () =>
                    {
                        await StartInFlight();
                        form.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.PageDown });
                        form.Offset = new Vector(0, 120);
                        manualOffset = form.Offset.Y;
                    });
                    Require(manualOffset > 0 && Math.Abs(form.Offset.Y - manualOffset) <= 1 &&
                            !composer.IsBodyRevealAnimating && model.CanEditLiveDraft,
                        $"{size}: manual navigation keeps its own scroll position and course group", checks);

                    await ResetCourse();
                    await Record("external-offset", async () =>
                    {
                        await StartInFlight();
                        form.Offset = new Vector(0, 144);
                        manualOffset = form.Offset.Y;
                    });
                    Require(manualOffset > 0 && Math.Abs(form.Offset.Y - manualOffset) <= 1 &&
                            !composer.IsBodyRevealAnimating && model.CanEditLiveDraft,
                        $"{size}: a new offset without a key event cancels the reveal and stays put", checks);

                    await ResetCourse();
                    await Record("resize", async () =>
                    {
                        await StartInFlight();
                        window.Height = height + 36;
                        await Await(() => window.ClientSize.Height == height + 36, "resize the entry viewport");
                    });
                    Require(!composer.IsBodyRevealAnimating && model.CanEditLiveDraft && FocusStaysOutOfEditor(),
                        $"{size}: a resize leaves the selected group in place and cancels the moving viewport", checks);
                    window.Height = height;
                    await WaitForLayout();
                    if (simulatedInset)
                    {
                        model.Resize(width, height, true, 160);
                        await WaitForLayout();
                    }

                    await ResetCourse();
                    await Record("close", async () =>
                    {
                        await StartInFlight();
                        RunCommand(close);
                    });
                    Require(!composer.IsBodyRevealAnimating && !model.EntryOpen &&
                            (CloakWindows || dock.IsFocused),
                        $"{size}: close cancels the reveal and returns to the dock", checks);
                    await Invoke(dock);
                    await Await(() => !window.IsQuickEntryAnimating, "reopen the composer");
                    await ResetCourse();
                    await SelectGroup();
                    await Await(() => PreviewVisible() && !composer.IsBodyRevealAnimating, "restore a valid course");
                    editor.Text = draft;
                    Require(model.FlushDrafts(), $"{size}: the selected course draft is saved locally", checks);
                    await Invoke(close);
                    await Await(() => !window.IsQuickEntryAnimating, "close the composer");
                    var restored = await Record("restore-draft", () =>
                    {
                        RunCommand(dock);
                        return Task.CompletedTask;
                    });
                    Require(model.EntryOpen && model.EditorText == draft && PreviewVisible() &&
                            restored.All(frame => !frame.Animating) && FocusStaysOutOfEditor(),
                        $"{size}: reopening presents the original draft without a scrolling animation or focus theft", checks);

                    await ResetCourse();
                    window.AnimationPreference = () => false;
                    double reducedOffset = ExpectedOffset();
                    var reduced = await Record("reduced-motion", () => SelectGroup());
                    Require(reducedOffset > 0 && Math.Abs(form.Offset.Y - reducedOffset) <= 2 && PreviewVisible() &&
                            reduced.All(frame => !frame.Animating) && FocusStaysOutOfEditor(),
                        $"{size}: reduced motion reaches the same preview in one step", checks);
                    window.Close();
                    current = null;

                    async Task ResetCourse()
                    {
                        SelectSubject("数学");
                        SelectSubject("物理");
                        form.ScrollToHome();
                        await WaitForLayout();
                    }

                    async Task SelectGroup(bool touch = false)
                    {
                        var button = Target(window, model.LiveTargets[0].Scope);
                        if (!touch || CloakWindows)
                        {
                            RunCommand(button);
                            return;
                        }
                        nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
                        PixelPoint pixel = button.PointToScreen(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));
                        var point = new TouchPoint { X = pixel.X, Y = pixel.Y };
                        if (handle == 0 || GetForegroundWindow() != handle || WindowFromPoint(point) != handle)
                            throw new InvalidOperationException("The course group is outside the foreground test window.");
                        SendTouch(PressTouchDown, point);
                        try { await Task.Delay(45, stop.Token); }
                        finally { SendTouch(PressTouchUp, point); }
                        await Await(() => model.CanEditLiveDraft, "select the course group");
                    }

                    async Task StartInFlight()
                    {
                        await SelectGroup();
                        await Await(() => composer.IsBodyRevealAnimating && form.Offset.Y > .1, "a reveal frame in progress");
                    }

                    async Task<List<RevealFrame>> Record(string scenario, Func<Task> action)
                    {
                        var frames = new List<RevealFrame>();
                        traces.Add($"{size}/{scenario}", frames);
                        var clock = Stopwatch.StartNew();
                        bool recording = true;
                        window.RequestAnimationFrame(Sample);
                        try
                        {
                            await action();
                            await Task.Delay(250, stop.Token);
                            await Await(() => !composer.IsBodyRevealAnimating && !window.IsQuickEntryAnimating, "a settled entry viewport");
                        }
                        finally { recording = false; }
                        Require(frames.Count > 0, $"{size}: {scenario} produces UI frames", checks);
                        return frames;

                        void Sample(TimeSpan _)
                        {
                            if (!recording) return;
                            frames.Add(new(clock.Elapsed.TotalMilliseconds, form.Offset.Y, form.Viewport.Height,
                                composer.IsBodyRevealAnimating, editor.IsFocused, window.InputPane?.State == InputPaneState.Open));
                            window.RequestAnimationFrame(Sample);
                        }
                    }

                    void SelectSubject(string subject) => RunCommand(SubjectButton(window, subject));
                    bool PreviewVisible() => BodyPreviewVisible(form, heading, editor);
                    bool FocusStaysOutOfEditor() => !editor.IsFocused && window.InputPane?.State != InputPaneState.Open;
                    double ExpectedOffset()
                    {
                        double lines = editor.BorderThickness.Top + editor.Padding.Top + 2 * editor.LineHeight;
                        double end = editor.TranslatePoint(new Point(0, Math.Min(lines, editor.Bounds.Height)), form)!.Value.Y;
                        double limit = (model.LiveComposerCompact ? (Control)editor : heading).TranslatePoint(default, form)!.Value.Y;
                        double delta = Math.Max(0, Math.Min(end - form.Viewport.Height, limit));
                        return Math.Min(form.Offset.Y + delta, form.Extent.Height - form.Viewport.Height);
                    }
                }
                error = null;
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                current?.Close();
                var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
                File.WriteAllText(Path.Combine(output, "entry-reveal-frames.json"), JsonSerializer.Serialize(traces, json));
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", os = Environment.OSVersion.VersionString, sizes, checks, error,
                    input = CloakWindows ? "Cloaked command fixture" : "Win32 touch injection and deterministic interruption commands"
                }, json));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task Await(Func<bool> ready, string description)
        {
            var clock = Stopwatch.StartNew();
            while (!ready())
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(3)) throw new TimeoutException(description);
                await Task.Delay(8, stop.Token);
            }
        }

        static void RunCommand(Button button)
        {
            if (button.Command is not { } command || !command.CanExecute(button.CommandParameter))
                throw new InvalidOperationException($"Unavailable command: {button.Name}");
            command.Execute(button.CommandParameter);
        }
    }
}
