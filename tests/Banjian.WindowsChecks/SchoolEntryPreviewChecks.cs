using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private const uint DwmCloak = 13;
    private const uint DwmCloaked = 14;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, in int value, uint size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out uint value, uint size);

    private static bool CloakWindows => Environment.GetEnvironmentVariable("BANJIAN_WINDOWS_CHECKS_CLOAK") == "1";

    private static nint CloakBeforeShow(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        int enabled = 1;
        if (handle == 0 || DwmSetWindowAttribute(handle, DwmCloak, in enabled, sizeof(int)) < 0)
            throw new InvalidOperationException("Could not hide the test window before showing it.");
        return handle;
    }

    [SupportedOSPlatform("windows")]
    private static int CheckEntryPreview(string output, bool preview)
    {
        string scenario = preview ? "preview" : "local";
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        const string legacyDraft = "旧版草稿仍应保留。";
        const string legacyPublication = "旧版已发布的演示作业。";
        const string legacyLostResponse = "旧版写入成功但丢失回复的物理作业。";
        string? legacyFile = null;
        byte[]? legacyContents = null;
        if (!preview)
        {
            var legacy = new HomeworkWorkspace(profile, TrialBoard.Scope, TrialBoard.Subjects, new TrialTransport(profile));
            legacy.StageText("chinese", legacyPublication);
            legacy.Submit();
            legacy.Finish();
            legacy.StageText("physics", legacyLostResponse);
            legacy.Submit();
            if (!legacy.HasPending) throw new InvalidOperationException("Expected the old trial transport to lose the physics response.");
            legacy.StageText("math", legacyDraft);
            legacy.FlushDrafts();
            legacyFile = Directory.GetFiles(Path.Combine(profile, "boards"), "*.json").Single();
            legacyContents = File.ReadAllBytes(legacyFile);
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var checks = new List<string>();
        var sizes = new List<object>();
        string? error = null;
        bool complete = false;
        MainWindow? current = null;
        var desktop = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure(() => new App { Profile = profile, EntryPreview = preview }).UsePlatformDetect().SetupWithLifetime(desktop);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                const string draft = "完成练习册第 18 页，写出推导过程。";
                var appWindow = desktop.MainWindow as MainWindow ??
                    throw new InvalidOperationException("App did not prepare the classroom window.");
                var wide = await OpenPreview(1280, 720, appWindow);
                await Invoke(SubjectButton(wide, "数学"));
                var model = (BoardViewModel)wide.DataContext!;
                Require(model.HasSingleLiveTarget && model.SingleLiveTargetDescription == "行政班" &&
                    Named<Border>(wide, "LiveSingleTarget").IsEffectivelyVisible && model.CanEditLiveDraft,
                    "The administrative class is shown on one row and is selected automatically", checks);
                var editor = Named<TextBox>(wide, "LiveAssignmentEditor");
                if (!preview)
                    Require(editor.Text == legacyDraft &&
                        model.AllCards.Single(card => card.SubjectId == "chinese").Body.EndsWith(legacyPublication, StringComparison.Ordinal) &&
                        model.AllCards.Single(card => card.SubjectId == "physics").Body.EndsWith(legacyLostResponse, StringComparison.Ordinal),
                        "The shared composer imports the legacy draft and keeps old publications including a verified lost response", checks);
                editor.Text = draft;
                await WaitForLayout();
                Require(model.EditorText == draft && !model.CanPublishLive &&
                    !Named<Button>(wide, "LivePublish").IsEffectivelyEnabled,
                    "An otherwise valid local assignment can be edited while school publication is disabled", checks);
                await Snapshot(wide, output, $"01-{scenario}-1280x720.png");
                await Invoke(Named<Button>(wide, "LiveCloseEditor"));
                Require(!model.ShowLiveComposer, "The composer can be collapsed in the same window", checks);

                var physics = model.AllCards.Single(card => card.SubjectId == "physics");
                Button PhysicsCard() => wide.GetVisualDescendants().OfType<Button>().First(button =>
                    button.Command == model.OpenCardCommand && button.CommandParameter is BoardCard card &&
                    card.SubjectId == physics.SubjectId && button.IsEffectivelyVisible);
                await Invoke(PhysicsCard());
                Require(model.IsEditingBoardCard && model.LiveComposerHeading == "修改作业 · 物理" &&
                    model.SingleLiveTargetLabel == "物理 A 组" && !model.ShowLiveSubjectPicker && !model.ShowLiveTargetPicker &&
                    editor.Text == physics.Body && model.BringDateText == "2026-12-01",
                    "The homework card opens the shared editor with its original body and fixed course group", checks);
                const string corrected = "更新实验记录，并保留图表中的原始读数。";
                editor.Text = corrected;
                await Invoke(Named<Button>(wide, "LiveCloseEditor"));
                Require(model.AllCards.Single(card => card.SubjectId == "physics") == physics,
                    "Collapsing the card editor keeps the original on the board", checks);
                Require(ReferenceEquals(wide.FocusManager?.GetFocusedElement(), PhysicsCard()),
                    "Closing the editor returns focus to the same board card", checks);
                await Invoke(PhysicsCard());
                Require(editor.Text == corrected && model.CanPublishLive && model.LivePublishLabel == "保存修改",
                    "Reopening the same card resumes its own draft", checks);
                await Snapshot(wide, output, $"04-{scenario}-card-edit.png");
                await Invoke(Named<Button>(wide, "LivePublish"));
                var savedPhysics = model.AllCards.Single(card => card.SubjectId == "physics");
                Require(!model.ShowLiveComposer && savedPhysics == (physics with { Body = corrected }),
                    "Saving replaces the existing board item while preserving its original metadata", checks);
                Require(ReferenceEquals(wide.FocusManager?.GetFocusedElement(), PhysicsCard()),
                    "Saving returns focus to the replacement card even after the board rebuilds", checks);
                var recreated = preview ? SchoolEntryPreview.CreateBoard(profile) : new BoardViewModel(profile);
                var separate = preview ? new BoardViewModel(profile) : SchoolEntryPreview.CreateBoard(profile);
                Require(recreated.AllCards.Single(card => card.SubjectId == "physics") == savedPhysics &&
                    separate.AllCards.Single(card => card.SubjectId == "physics").Body != corrected,
                    "The edit persists on reopen and stays in its original local or preview profile mode", checks);

                Button PhysicsAction(string id) => wide.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == id &&
                    button.CommandParameter is BoardCard card && card.SubjectId == physics.SubjectId);
                var history = PhysicsAction("HomeworkHistoryAction");
                var pencil = PhysicsAction("HomeworkEditAction");
                Require(history.Bounds.Width >= 44 && history.Bounds.Height >= 44 &&
                    pencil.Bounds.Width >= 44 && pencil.Bounds.Height >= 44 &&
                    pencil.GetVisualParent() == history.GetVisualParent(),
                    "Edit and history are separate sibling touch targets in the assignment header", checks);
                await Invoke(history);
                Require(model.HistoryOpen && !model.ShowLiveComposer && model.HistoryRows is [{ IsCurrent: true }] &&
                    model.HistoryBody.Contains(corrected, StringComparison.Ordinal) &&
                    model.HistoryStatus.Contains("只保留当前版本", StringComparison.Ordinal),
                    "Local history opens the saved assignment current version and discloses the absence of earlier records", checks);
                await Snapshot(wide, output, $"05-{scenario}-card-history.png");
                await Invoke(Named<Button>(wide, "CloseHomeworkHistory"));
                Require(!model.HistoryOpen && ReferenceEquals(wide.FocusManager?.GetFocusedElement(), PhysicsAction("HomeworkHistoryAction")),
                    "Closing history returns focus to its exact assignment history action", checks);
                await Invoke(PhysicsAction("HomeworkEditAction"));
                Require(model.ShowLiveComposer && model.IsEditingBoardCard && !model.HistoryOpen && editor.Text == corrected,
                    "The pencil and the card body open the same prefilled assignment editor", checks);
                await Invoke(Named<Button>(wide, "LiveCloseEditor"));
                Require(ReferenceEquals(wide.FocusManager?.GetFocusedElement(), PhysicsAction("HomeworkEditAction")),
                    "Closing a session opened by the pencil returns focus to the pencil", checks);
                wide.Close();

                var narrow = await OpenPreview(840, 600);
                model = (BoardViewModel)narrow.DataContext!;
                if (model.ActiveSubject != "数学")
                    await Invoke(SubjectButton(narrow, "数学"));
                Require(Named<TextBox>(narrow, "LiveAssignmentEditor").Text == draft,
                    "A new window and view model restore the original draft from the local profile", checks);
                if (preview)
                {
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
                }

                await Invoke(SubjectButton(narrow, "物理"));
                var targets = model.LiveTargets.Select(row => row.Scope).ToArray();
                Require(model.HasMultipleLiveTargets && targets.Length == 2 &&
                    targets.Any(target => target.Contains("A", StringComparison.Ordinal)) &&
                    targets.Any(target => target.Contains("B", StringComparison.Ordinal)) &&
                    model.LiveTargets.All(row => !row.IsSelected) && !model.CanEditLiveDraft,
                    "Physics A and B are both offered and no course group is chosen automatically", checks);
                await Snapshot(narrow, output, $"02-{scenario}-840x600.png");
                await Invoke(Target(narrow, targets.Single(target => target.Contains("B", StringComparison.Ordinal))));
                Require(model.CanEditLiveDraft && model.LiveTargets.Single(row => row.IsSelected).Scope.Contains("B", StringComparison.Ordinal),
                    "Explicitly choosing a course group opens its own editable draft", checks);
                var narrowEditor = Named<TextBox>(narrow, "LiveAssignmentEditor");
                var heading = Named<TextBlock>(narrow, "LiveBodyHeading");
                var form = Named<ScrollViewer>(narrow, "LiveFormScroll");
                await WaitForNotice(() => BodyPreviewVisible(form, heading, narrowEditor));
                Require(!narrowEditor.IsFocused,
                    "Choosing a course group reveals the editor heading and writing area without moving focus into the text box", checks);
                await Snapshot(narrow, output, $"03-{scenario}-840x600-group-b.png");
                if (legacyFile is not null && legacyContents is not null)
                {
                    await Invoke(SubjectButton(narrow, "数学"));
                    Named<TextBox>(narrow, "LiveAssignmentEditor").Text = "";
                    await Invoke(Named<Button>(narrow, "LiveCloseEditor"));
                    narrow.Close();

                    var reopened = await OpenPreview(840, 600);
                    await Invoke(SubjectButton(reopened, "数学"));
                    Require(string.IsNullOrEmpty(Named<TextBox>(reopened, "LiveAssignmentEditor").Text) &&
                        File.ReadAllBytes(legacyFile).SequenceEqual(legacyContents),
                        "Clearing the migrated draft stays cleared after restart and leaves the legacy file unchanged", checks);
                }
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
                DataContext = preview ? SchoolEntryPreview.CreateBoard(profile) : new BoardViewModel(profile)
            };
            var model = (BoardViewModel)window.DataContext!;
            window.Width = width;
            window.Height = height;
            nint handle = CloakBeforeShow(window);
            current = window;
            window.Show();
            await WaitForLayout();
            var expected = new Size(width, height);
            await FitCloakedClientArea(window, handle, expected);
            if (window.ClientSize != expected)
                throw new InvalidOperationException($"Expected {expected} DIP, got {window.ClientSize} DIP at scale {window.RenderScaling}.");
            Require(window.TryGetPlatformHandle()?.Handle == handle,
                $"Native Windows window measures {width}×{height} DIP", checks);
            Require(DwmGetWindowAttribute(handle, DwmCloaked, out uint cloak, sizeof(uint)) == 0 &&
                (cloak & 1) != 0 && GetForegroundWindow() != handle,
                $"The {width}×{height} test window stays hidden and does not activate", checks);
            sizes.Add(WindowSize(window));
            if (preview)
            {
                Require(model.SyncLabel == "录入预览" && window.GetVisualDescendants().OfType<TextBlock>()
                    .Any(label => label.IsEffectivelyVisible && label.Text == "录入预览"),
                    $"The preview status is shown at {width}×{height}", checks);
                Require(!model.OpenNoticeConnectionCommand.CanExecute(null) && !model.ConnectNoticesCommand.CanExecute(null),
                    $"The preview keeps school connection unavailable at {width}×{height}", checks);
            }
            else
            {
                Require(!model.NoticeConnectionActive && model.AllCards.Count == 6 &&
                    model.OpenNoticeConnectionCommand.CanExecute(null) && model.ConnectNoticesCommand.CanExecute(null),
                    $"The unbound classroom keeps the sample board and allows school connection at {width}×{height}", checks);
            }
            await Invoke(Named<Button>(window, "OpenEntry"));
            var surface = Named<Border>(window, "LiveEntrySurface");
            Require(model.ShowLiveComposer && surface.IsEffectivelyVisible &&
                window.FindControl<Border>("EntrySurface") is null,
                $"The entry button opens the new same-window composer with the legacy editor removed at {width}×{height}", checks);
            await WaitForNotice(() => !window.IsQuickEntryAnimating);
            Require(surface.TranslatePoint(default, window) is { X: >= 0, Y: >= 0 } &&
                surface.TranslatePoint(new Point(surface.Bounds.Width, surface.Bounds.Height), window) is { } bottom &&
                bottom.X <= width + 1 && bottom.Y <= height + 1,
                $"The new composer fits within the {width}×{height} window", checks);
            return window;
        }
    }
}
