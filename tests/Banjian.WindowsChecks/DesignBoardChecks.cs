using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckDesignBoard(string output)
    {
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "offline-" + Guid.NewGuid().ToString("N"));
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        string? error = null;
        Dispatcher.UIThread.Post(async () =>
        {
            MainWindow? window = null;
            try
            {
                var model = SchoolEntryPreview.CreateDesignBoard(profile);
                window = new MainWindow(BoardPresentation.Preview) { Width = 1280, Height = 720, DataContext = model };
                var handle = CloakBeforeShow(window);
                window.Show();
                await WaitForLayout();
                await FitCloakedClientArea(window, handle, new Size(1280, 720));
                Button Get(string id) => Named<Button>(window, id);
                Task Click(string id) => Invoke(Get(id));
                Task Shot(string name) => Snapshot(window, output, name + ".png");
                Require(!model.NoticeConnectionActive && !model.OpenNoticeConnectionCommand.CanExecute(null) &&
                        model.AllCards.Count == 6, "Six isolated assignments and no school connection", checks);
                foreach (var (w, h) in new[] { (1700, 936), (1500, 900), (1366, 768), (820, 540), (600, 420), (420, 280), (1280, 720) })
                {
                    await ResizeTestViewport(window, w, h, true);
                    await Shot($"board-{w}");
                    var read = model.AllCards.Select(card => Get("Read-" + card.SubjectId)).ToArray();
                    var viewer = read[0].GetVisualAncestors().OfType<ScrollViewer>().First();
                    Require(viewer.Extent.Width <= viewer.Viewport.Width + 1 &&
                        (w < 820 || viewer.Extent.Height <= viewer.Viewport.Height + 1) &&
                        read.All(button => button.Bounds.Height >= 43.5) &&
                        IsFullyInside(Get("PreviewRole"), window) && IsFullyInside(Get("OpenEntry"), window),
                        $"All six reading targets, role and entry fit at {w}x{h}, scroll {viewer.Extent.Height:0}/{viewer.Viewport.Height:0}", checks);
                }

                await Click("PreviewSupplies");
                Require(model.Detail?.Body.Contains("实验手册") == true && model.Detail.Body.Contains("直尺"),
                    "Supplies use both current records", checks);
                model.Back();
                await WaitForLayout();
                await Click("PreviewNotice");
                Require(model.Detail == DesignBoardSample.Notice, "Notice uses the same in-window reader", checks);
                model.Back();
                await WaitForLayout();
                await Click("Read-math-first");
                await Shot("reading");
                Require(model.Detail is { SubjectId: "math-first", HasCorrection: true } && !model.EntryOpen,
                    "Text opens the corresponding reader with its correction", checks);
                await Click("ReturnFromAssignmentDetail");
                Require(Get("Read-math-first").IsFocused, "Reading returns focus to the opening record", checks);
                await Click("PreviewRole");
                await Shot("read-only");
                var current = model.AllCards[1];
                model.OpenCardCommand.Execute(current);
                Require(model.PreviewReadOnly && !model.EntryOpen && !model.OpenEntryCommand.CanExecute(null) &&
                    !window.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                        b.Classes.Contains("homework-card-action")), "Read-only blocks both edit paths", checks);
                await Click("PreviewFar");
                await Shot("far");
                await Click("Read-lab-b");
                Require(model.Detail is { Group: "实验 B 班" }, "Far view addresses the correct class", checks);
                model.Back();
                await WaitForLayout();
                await Click("PreviewBoard");
                await Click("PreviewRole");
                window.AnimationPreference = () => false;
                await Click("Edit-lab-b");
                Require(model.IsEditingBoardCard && model.LiveSaveDestination.Contains("实验 B 班") &&
                    model.EditorText == model.AllCards[3].Body, "Motion-off edit addresses lab B only", checks);
                model.Back();
                await WaitForLayout();
                Require(Get("Edit-lab-b").IsFocused, "Edit dismissal restores the original pencil", checks);
                window.AnimationPreference = () => true;
                await Click("Edit-math-second");
                await Shot("edit");
                Require(model.IsEditingBoardCard && model.EditorText == current.Body, "Pencil opens only the second math item", checks);
                var editor = Named<TextBox>(window, "LiveAssignmentEditor");
                editor.Text = "整理本周错题，并标出易错步骤。";
                await WaitForLayout();
                await Click("LivePublish");
                Require(!model.EntryOpen && model.AllCards[1].Body.Contains("易错步骤") &&
                    model.AllCards[0] == DesignBoardSample.Cards[0], "Editing one record preserves the other math item", checks);
                await Click("OpenEntry");
                model.Resize(1280, 720, true, 336);
                await Shot("keyboard-340");
                var close = Get("LiveCloseEditor");
                Require(model.LiveComposerCompact && IsFullyInside(close, window) &&
                    close.TranslatePoint(new Point(0, close.Bounds.Height), window) is { Y: <= 385 },
                    "Entry can close with a simulated docked keyboard at 340 DIP", checks);
                model.Back();
                model.Resize(1280, 720, false, 0);
                await ResizeTestViewport(window, 420, 280, true);
                await Click("Read-math-first");
                await Shot("small-reading");
                Require(IsFullyInside(Get("CloseAssignmentDetail"), window) && Named<ScrollViewer>(window, "DetailReader").Viewport.Height > 100,
                    "Small window keeps a reader exit and a usable text viewport", checks);
                await Click("CloseAssignmentDetail");
                await WaitForLayout();
                await Click("OpenEntry");
                await Shot("small-entry");
                Require(IsFullyInside(Get("LiveCloseEditor"), window), "Small window keeps an editor exit", checks);
                await Invoke(SubjectButton(window, "数学"));
                await WaitForNotice(() => model.CanEditLiveDraft);
                var destination = Named<TextBlock>(window, "LiveDestination");
                Require(destination.Text == model.LiveSaveDestination && destination.Text!.StartsWith("数学") &&
                        IsCompleteText([destination], model.LiveSaveDestination) &&
                        IsFullyInside(Get("LivePublish"), window) && IsFullyInside(Get("LiveCloseEditor"), window),
                    "At 420 DIP the complete subject, target and board date fit above both actions", checks);
                await Shot("small-entry-target");
                window.Close();

                // Record the shipping layout's behavior before generalizing the new composition.
                var exercises = string.Join('\n', Enumerable.Range(1, 18).Select(n =>
                    $"{n}．完成第 {81 + n} 页的第 3、5、8 题，写出关键步骤。"));
                var sample = DesignBoardSample.Cards;
                var legacy = await Open(Path.Combine(profile, "legacy"), 1280, 720, BoardPresentation.Spread,
                    trialCards: [sample[0] with { Body = exercises, Correction = "" }, sample[5], sample[2]],
                    startReplay: true, layoutModes: true);
                window = legacy.Window;
                await Shot("legacy-list");
                var pages = window.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().Single().CaptureLayoutReplay().Pages;
                Require(pages.Sum(p => p.Slots.Length) == 3,
                    $"Legacy 18-item sample: {pages.Length} page(s), {pages.Sum(p => p.Slots.Count(s => s.Preview))} preview(s)", checks);
            }
            catch (Exception failure) { error = failure.ToString(); Console.Error.WriteLine(error); }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(
                    new { checks, error }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;
    }
}
