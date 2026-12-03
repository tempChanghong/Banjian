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
                (window, var model) = await Open(profile, 840, 600, BoardPresentation.Spread, notices);
                await WaitForNotice(() => model.LiveTargets.Count == 2);
                await Invoke(Named<Button>(window, "OpenEntry"));

                var editor = Named<TextBox>(window, "LiveAssignmentEditor");
                var save = Named<Button>(window, "LivePublish");
                await Invoke(DestinationButton("b"));
                editor.Text = draftB;
                await Invoke(DestinationButton("a"));
                editor.Text = draftA;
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
                        Named<Border>(window, "LiveSingleTarget").IsEffectivelyVisible,
                    "A fresh scope still selects a lone destination automatically", checks);

                Button DestinationButton(string id) => window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "LiveTarget" &&
                    button.CommandParameter is EntryRow { LiveChoice.TargetId: var choiceId } && choiceId == id);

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
                    const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
                    foreach (string deadline in new[] { "_noticeNextRead", "_liveNextContextRead" })
                        typeof(BoardViewModel).GetField(deadline, fields)!.SetValue(model, DateTimeOffset.UtcNow.AddSeconds(-1));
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
