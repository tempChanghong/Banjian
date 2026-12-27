using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckEntryDestinationRefresh(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string profile = NewProfile();
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();

        using var stop = new CancellationTokenSource();
        using var feed = new EntryDestinationFeed();
        using var http = new HttpClient(feed, disposeHandler: false);
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                const string draftA = "A 组原草稿，仍在录入";
                const string draftB = "B 组独立草稿";
                var notices = new SchoolNoticeClient(http);
                (window, var wideModel) = await Open(NewProfile(), 1280, 720, BoardPresentation.Spread, notices);
                await WaitForNotice(() => wideModel.LiveTargets.Count == 2);
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Snapshot(window, output, "00-awaiting-teaching-group-1280x720.png");
                Require(HasTargetGuidance(Named<Border>(window, "LiveFooter")) &&
                        !Named<Button>(window, "LivePublish").IsEffectivelyEnabled && wideModel.EditableLiveSelection is null,
                    "At 1280x720, the save area explains the choice and nothing is selected or publishable", checks);
                window.Close();

                (window, var model) = await Open(profile, 840, 600, BoardPresentation.Spread, notices);
                await WaitForNotice(() => model.LiveTargets.Count == 2);
                await Invoke(Named<Button>(window, "OpenEntry"));

                var editor = Named<LiveHomeworkComposer>(window, "LiveComposer").FindControl<TextBox>("LiveAssignmentEditor")!;
                var save = Named<Button>(window, "LivePublish");
                var footer = Named<Border>(window, "LiveFooter");
                var groupB = DestinationButton("b");
                await Invoke(Named<Button>(window, "LiveGoToTarget"));
                Require(DestinationButton("a").IsFocused && model.EditableLiveSelection is null,
                    "The footer focuses the first teaching group without choosing it", checks);
                Require(model.LiveTargets.All(target => !target.IsSelected) && model.EditableLiveSelection is null &&
                        !editor.IsEffectivelyVisible && !editor.IsEffectivelyEnabled && !save.IsEffectivelyEnabled &&
                        !model.PublishLiveCommand.CanExecute(null) && feed.PublicationAttempts == 0,
                    "With multiple teaching groups, nothing is selected or publishable before an explicit choice", checks);
                await Snapshot(window, output, "00-awaiting-teaching-group-840x600.png");
                Require(HasTargetGuidance(footer),
                    "The visible save area explains that the teacher must choose a teaching group first", checks);

                model.Resize(840, 600, true, 240);
                await WaitForLayout();
                Require(VisibleTargetHint(footer) is { } keyboardHint && keyboardHint.TranslatePoint(default, window) is { } hintOrigin &&
                        hintOrigin.Y + keyboardHint.Bounds.Height <= window.ClientSize.Height - 240 + 2 &&
                        !model.PublishLiveCommand.CanExecute(null),
                    "The guidance remains above simulated docked keyboard space and never enables publishing", checks);
                await Snapshot(window, output, "00-awaiting-teaching-group-keyboard.png");
                model.Resize(840, 600, false, 0);
                await WaitForLayout();

                Require(groupB.Focus(), "The real teaching group button accepts keyboard focus", checks);
                await Invoke(groupB);
                Require(model.EditableLiveSelection?.TargetId == "b" && editor.IsEffectivelyEnabled && !editor.IsFocused &&
                        !save.IsEffectivelyEnabled && VisibleTargetHint(footer) is null,
                    "Explicitly choosing B clears the guidance and allows editing without taking focus or permitting an empty save", checks);
                editor.Text = draftB;
                await WaitForLayout();
                Require(model.EditableLiveSelection?.TargetId == "b" && save.IsEffectivelyEnabled &&
                        model.PublishLiveCommand.CanExecute(null) && feed.PublicationAttempts == 0,
                    "Only a valid B draft enables Save and choosing the group sends nothing", checks);
                await Snapshot(window, output, "00-teaching-group-b-save-ready.png");
                await Invoke(Named<Button>(window, "LiveSwitchDestination"));
                Require(!editor.IsEffectivelyVisible && !save.IsEffectivelyEnabled &&
                        !model.PublishLiveCommand.CanExecute(null) && feed.PublicationAttempts == 0 &&
                        DestinationButton("b").IsFocused && VisibleText(DestinationButton("b")).Any(t => Text(t) == "有草稿") &&
                        !VisibleText(DestinationButton("a")).Any(t => Text(t) == "有草稿"),
                    "The low picker shows the saved draft on B only and blocks publishing until the choice is confirmed", checks);
                await Snapshot(window, output, "00-switch-group.png");
                await Invoke(DestinationButton("b"));
                Require(editor.IsEffectivelyVisible && editor.Text == draftB && save.IsEffectivelyEnabled,
                    "Choosing the current group resumes its draft", checks);
                await Invoke(Named<Button>(window, "LiveSwitchDestination"));
                await Invoke(DestinationButton("a"));
                Require(editor.Text == "" && !save.IsEffectivelyEnabled, "Switching from B to A starts with A's own empty body", checks);
                editor.Text = draftA;
                model.OptionalText = "选读第三节";
                model.BringText = "直尺";
                model.BringDateText = "2030-04-01";
                model.SetCustomDueAt(new DateOnly(2030, 4, 2), 8, 15);
                Require(model.EditableLiveSelection?.TargetId == "a" && save.IsEffectivelyEnabled,
                    "Both groups have drafts and A is the active publishable destination", checks);
                var scope = model.EditableLiveSelection!.Value.Scope;


                Require(editor.Focus() && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                    "The draft body has keyboard focus before the context changes", checks);
                await Refresh([("b", "物理 B 组")]);
                VerifyHeldDraft(draftA, "物理 A 组", "Removing the active group holds its original draft");
                Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                    "Passive refresh leaves focus on the original body", checks);
                editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "不能错写" });
                Require(editor.Text == draftA, "The real read-only text box rejects a text-input event", checks);
                Require(DestinationButton("b").IsEffectivelyEnabled,
                    "The single surviving group is still an explicit destination button", checks);
                await Snapshot(window, output, "01-readonly-original-draft.png");
                foreach (var (id, expected) in new[] { ("LiveOptional", "选读第三节"), ("LiveBring", "直尺"), ("LiveBringDate", "2030-04-01") })
                {
                    var field = Named<TextBox>(window, id);
                    field.SelectAll();
                    Require(field.IsReadOnly && field.IsEffectivelyEnabled && field.SelectedText == expected,
                        $"{id} remains selectable and read-only after losing the group", checks);
                }
                var deadline = Named<SelectableTextBlock>(window, "LiveReviewedDeadline");
                Require(deadline.Text?.Contains("2030年4月2日 08:15") == true, "A held draft exposes the complete deadline for copying", checks);
                deadline.BringIntoView();
                await Snapshot(window, output, "01b-readonly-fields.png");
                model.EditorText += "，刷新后不能错写";
                Require(model.FlushDrafts(), "The held drafts flush without error", checks);
                VerifyStoredDrafts();

                await Refresh([("b", "物理 B 组（新名称）")]);
                VerifyHeldDraft(draftA, "物理 A 组", "Another passive refresh leaves the same blocked selection");
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                VerifyHeldDraft(draftA, "物理 A 组", "Closing and reopening on the same date keeps the draft on hold");

                await Invoke(DestinationButton("b"));
                Require(model.EditableLiveSelection?.TargetId == "b" && editor.Text == draftB && save.IsEffectivelyEnabled &&
                        !HasReviewBanner(),
                    "Explicitly choosing B restores its own draft and only then enables saving", checks);
                await Snapshot(window, output, "02-explicit-surviving-destination.png");
                VerifyStoredDrafts();

                await Refresh([("a", "物理 A 组"), ("b", "物理 B 组（更新名称）")]);
                Require(model.EditableLiveSelection?.TargetId == "b" &&
                        model.LiveSaveDestination.Contains("物理 B 组（更新名称）", StringComparison.Ordinal) &&
                        editor.Text == draftB && save.IsEffectivelyEnabled,
                    "Renaming the selected group without changing its IDs retains the same draft and selection", checks);

                await Refresh([]);
                VerifyHeldDraft(draftB, "物理 B 组（更新名称）", "An empty target list keeps the current draft and composer visible");
                await Snapshot(window, output, "03-no-available-destination.png");
                await Refresh([("a", "物理 A 组（恢复）")]);
                VerifyHeldDraft(draftB, "物理 B 组（更新名称）", "A returning singleton still requires explicit selection");
                await Invoke(DestinationButton("a"));
                Require(model.EditableLiveSelection?.TargetId == "a" && editor.Text == draftA && save.IsEffectivelyEnabled,
                    "Explicitly choosing the restored group displays the original A draft", checks);
                VerifyStoredDrafts();
                window.Close();

                string singleProfile = NewProfile();
                (window, model) = await Open(singleProfile, 1280, 720, BoardPresentation.Spread, notices);
                await WaitForNotice(() => model.LiveTargets.Count == 1);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.EditableLiveSelection?.TargetId == "a" && !HasReviewBanner() &&
                        Named<Border>(window, "LiveSingleTarget").IsEffectivelyVisible &&
                        VisibleTargetHint(Named<Border>(window, "LiveFooter")) is null,
                    "A fresh scope still selects a lone destination automatically", checks);

                Button DestinationButton(string id) => window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "LiveTarget" &&
                    button.CommandParameter is EntryRow { LiveChoice.TargetId: var choiceId } && choiceId == id);

                bool HasTargetGuidance(Border saveFooter)
                {
                    if (VisibleTargetHint(saveFooter) is not { Focusable: false, IsHitTestVisible: false } hint ||
                        !IsCompleteText([hint], "先选教学班") ||
                        hint.TranslatePoint(default, saveFooter) is not { } position ||
                        Named<Button>(window, "LivePublish").TranslatePoint(default, saveFooter) is not { } savePosition)
                        return false;
                    var bounds = new Rect(position, hint.Bounds.Size);
                    return new Rect(saveFooter.Bounds.Size).Inflate(1).Contains(bounds) &&
                        savePosition.X - bounds.Right is >= 0 and <= 20 &&
                        !saveFooter.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                            label.IsEffectivelyVisible && AutomationProperties.GetAutomationId(label) == "LiveStatus");
                }

                TextBlock? VisibleTargetHint(Border saveFooter) => saveFooter.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(label =>
                    label.IsEffectivelyVisible && AutomationProperties.GetAutomationId(label) == "LiveChooseTargetHint");

                void VerifyHeldDraft(string expected, string targetLabel, string description)
                {
                    Require(model.EntryOpen && model.EditableLiveSelection is null && !model.CanEditLiveDraft &&
                            !model.CanPublishLive && !save.IsEffectivelyEnabled && editor.IsEffectivelyEnabled &&
                            editor.IsReadOnly && editor.Text == expected &&
                            !model.PublishLiveCommand.CanExecute(null) && feed.PublicationAttempts == 0, description, checks);
                    Require(HasReviewBanner() && window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                            label.IsEffectivelyVisible && label.Text?.Contains(targetLabel, StringComparison.Ordinal) == true),
                        "The blocked composer identifies the old destination", checks);
                }

                bool HasReviewBanner() => window.GetVisualDescendants().OfType<Control>().Any(control =>
                    control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == "LiveDestinationReview");

                void VerifyStoredDrafts()
                {
                    var stored = new SchoolEntryWorkspace(profile, scope);
                    Require(stored.Drafts.Single(draft => draft.TargetId == "a").Body == draftA &&
                            stored.Drafts.Single(draft => draft.TargetId == "b").Body == draftB &&
                            stored.Results.Count == 0 && feed.PublicationAttempts == 0,
                        "The local drafts remain separate and no operation is queued or sent", checks);
                }

                async Task Refresh((string Id, string Name)[] targets)
                {
                    feed.Targets = targets;
                    // Only move polling deadlines. The production dispatcher timer performs the refresh.
                    model.ResetNoticeNextRead();
                    model.ResetLiveContextRead();
                    await WaitForNotice(() => model.LiveChoices.Select(row => (row.LiveChoice!.TargetId, row.LiveChoice.Target))
                        .SequenceEqual(targets));
                }
            }
            catch (Exception failure) { error = failure.ToString(); }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(
                    new { status = error is null ? "PASSED" : "FAILED", checks, error },
                    new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        if (error is not null) Console.Error.WriteLine(error);
        return error is null ? 0 : 1;

        string NewProfile()
        {
            string path = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
            new SchoolNoticeProfile(path).Save(new("https://127.0.0.1/", "SAMPLE", "DISPLAY",
                new("isolated-entry-fixture", "fixture-binding", "fixture-school", "高二 4 班")));
            return path;
        }
    }

    private sealed class EntryDestinationFeed : HttpMessageHandler
    {
        internal (string Id, string Name)[] Targets { get; set; } = [("a", "物理 A 组"), ("b", "物理 B 组")];
        private int _publicationAttempts;
        internal int PublicationAttempts => Volatile.Read(ref _publicationAttempts);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Interlocked.Increment(ref _publicationAttempts);
                throw new InvalidOperationException("No POST is expected during the destination refresh check.");
            }
            var uri = request.RequestUri!;
            object data = uri.AbsolutePath switch
            {
                "/api/v2/classroom-screens/session" => new
                {
                    publicationReceiptLookup = true,
                    binding = new
                    {
                        schoolId = "fixture-school", id = "fixture-binding", administrativeClassId = "fixture-class",
                        administrativeClass = new { termId = "fixture-term" }, credentialVersion = 1
                    },
                    workspaces = Targets.Select(target => new
                    {
                        termId = "fixture-term", id = target.Id, name = target.Name, type = "COURSE_GROUP", subjectId = "physics"
                    })
                },
                "/api/v2/catalog/subjects" => new[] { new { id = "physics", name = "物理" } },
                "/api/v2/classroom-screens/feed" => new
                {
                    boardDate = System.Web.HttpUtility.ParseQueryString(uri.Query)["boardDate"],
                    generatedAt = DateTimeOffset.UtcNow,
                    workspaceIds = new[] { "fixture-class" },
                    nextAfterId = (string?)null,
                    items = Array.Empty<object>()
                },
                _ => throw new InvalidOperationException($"Unexpected request in the destination refresh check: {uri.AbsolutePath}")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { success = true, data })
            });
        }
    }
}
