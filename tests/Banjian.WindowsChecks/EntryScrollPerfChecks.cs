using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Rendering;
using Avalonia.Threading;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    [SupportedOSPlatform("windows")]
    private static int CheckEntryScrollPerf(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var checks = new List<string>();
        var steps = new List<object>();
        var metrics = new Dictionary<string, object?>();
        string? failure = "Entry scroll performance checks did not finish.";
        MainWindow? window = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var model = SchoolEntryPreview.CreateBoard(profile);
                window = new MainWindow(BoardPresentation.Spread)
                {
                    DataContext = model, Width = 1280, Height = 800, AnimationPreference = () => false
                };
                nint handle = CloakBeforeShow(window);
                window.RendererDiagnostics.DebugOverlays = RendererDebugOverlays.LayoutTimeGraph;
                window.Show();
                await WaitForLayout();
                await FitCloakedClientArea(window, handle, new Size(1280, 800));
                await WaitForLayout();
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                var boardSurface = Named<ContentControl>(window, "BoardSurface");
                var editor = Named<TextBox>(window, "LiveAssignmentEditor");
                var form = Named<ScrollViewer>(window, "LiveFormScroll");
                string longBody = string.Join("\n\n", Enumerable.Range(1, 16)
                    .Select(line => $"第 {line} 行：完成课本第 {line} 题，写出计算过程并检查单位。"));
                editor.Text = longBody;
                await WaitForLayout();

                Require(boardSurface.IsEffectivelyVisible,
                    "the board surface stays visible while the long draft is edited", checks);
                Require(ScrollViewer.GetVerticalScrollBarVisibility(editor) == ScrollBarVisibility.Disabled,
                    "without a keyboard the body editor leaves touch scrolling to the form", checks);

                double maxOffset = Math.Max(0, form.Extent.Height - form.Viewport.Height);
                Require(maxOffset > 1, "the long draft makes the composer form scrollable", checks);
                metrics["maxOffset"] = maxOffset;
                metrics["editorScrollBarWithoutKeyboard"] = ScrollBarVisibility.Disabled.ToString();

                var total = Stopwatch.StartNew();
                foreach (double fraction in new[] { .25, .5, .75, 1, .75, .5, .25, 0 })
                {
                    double target = maxOffset * fraction;
                    long started = Stopwatch.GetTimestamp();
                    form.Offset = new Vector(0, target);
                    await WaitForLayout();
                    double elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    double actual = form.Offset.Y;
                    bool reached = fraction == 0 ? actual <= 1 : Math.Abs(actual - target) <= 2;
                    Require(reached, $"the form scroll offset reaches {fraction:P0} of its range", checks);
                    steps.Add(new
                    {
                        fraction,
                        target,
                        actual,
                        elapsedMs = Math.Round(elapsedMs, 3),
                        lastLayoutPass = LastLayoutPass(window)
                    });
                }
                total.Stop();
                metrics["scrollSteps"] = steps;
                metrics["totalScrollMs"] = Math.Round(total.Elapsed.TotalMilliseconds, 3);

                Rect docked = new(0, window.ClientSize.Height - 240, window.ClientSize.Width, 240);
                typeof(MainWindow).GetMethod("InputPaneChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [null, new InputPaneStateEventArgs(InputPaneState.Open, null, docked)]);
                await WaitForLayout();
                Require(model.LiveEditorVerticalScrollBarVisibility == ScrollBarVisibility.Auto &&
                    ScrollViewer.GetVerticalScrollBarVisibility(editor) == ScrollBarVisibility.Auto,
                    "a docked keyboard gives the body editor its own scrollbar", checks);
                Require(boardSurface.IsEffectivelyVisible,
                    "the board surface stays visible when the docked keyboard is simulated", checks);
                metrics["editorScrollBarWithKeyboard"] = ScrollBarVisibility.Auto.ToString();
                metrics["boardSurfaceVisible"] = boardSurface.IsEffectivelyVisible;
                metrics["windowWidth"] = window.ClientSize.Width;
                metrics["windowHeight"] = window.ClientSize.Height;

                await Snapshot(window, output, "entry-scroll-perf-1280x800.png");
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
        File.WriteAllText(Path.Combine(output, "perf.json"), JsonSerializer.Serialize(new
        {
            status = failure is null ? "PASSED" : "FAILED",
            checks,
            failure,
            metrics
        }, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null ? 0 : 1;
    }

    private static object? LastLayoutPass(Window window)
    {
        try
        {
            object diagnostics = window.RendererDiagnostics;
            var property = diagnostics.GetType().GetProperty("LastLayoutPassTiming",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object? timing = property?.GetValue(diagnostics);
            if (timing is null) return new { available = false };
            var type = timing.GetType();
            object? pass = type.GetProperty("PassCounter")?.GetValue(timing);
            object? elapsed = type.GetProperty("Elapsed")?.GetValue(timing);
            return new
            {
                available = true,
                pass,
                elapsedMs = elapsed is TimeSpan value ? Math.Round(value.TotalMilliseconds, 3) : (double?)null
            };
        }
        catch (Exception error)
        {
            return new { available = false, error = error.GetType().Name };
        }
    }
}
