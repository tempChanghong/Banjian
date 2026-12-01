using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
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
    private sealed record EntryFixture(string Origin, string Cert, string SchoolCode, string LoginCode, string Pin,
        string Control, DateOnly Today, string SecondLogin, string RoomId, string CourseId);

    [SupportedOSPlatform("windows")]
    private static int CheckLiveEntry(string output, string fixturePath)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var fixture = JsonSerializer.Deserialize<EntryFixture>(File.ReadAllText(fixturePath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var origin = new Uri(fixture.Origin);
        if (!origin.IsLoopback || origin.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Use the isolated loopback HTTPS fixture.");
        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(Path.GetFullPath(fixture.Cert,
            Path.GetDirectoryName(Path.GetFullPath(fixturePath))!)));
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, peer, _, _) => request.RequestUri?.IsLoopback == true &&
                peer is not null && peer.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span)
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8), BaseAddress = origin };
        var client = new SchoolNoticeClient(http);
        string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;
        object? size = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var live = await Open(profile, 1280, 720, BoardPresentation.Spread, client);
                window = live.Window;
                BoardViewModel model = live.Model;
                Require(window.TryGetPlatformHandle() is { Handle: var handle } && handle != 0 &&
                    window.ClientSize == new Size(1280, 720), "Interactive Win32 main window at 1280×720 DIP", checks);
                await ConnectSchool(window, fixture.LoginCode);
                await WaitForNotice(() => model.ShowEntryAction && model.LiveChoices.Count == 7);
                await Invoke(Named<Button>(window, "CloseNotices"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "物理"));
                Require(model.LiveTargets.Select(row => row.Scope).ToHashSet().SetEquals(["走班 · 物理走班 A 组", "走班 · 物理走班 C 组"]) &&
                    !model.CanEditLiveDraft && !model.CanPublishLive && model.LiveTargets.All(row => !row.IsSelected),
                    "Multiple allowed course groups require an explicit destination", checks);
                await Snapshot(window, output, "00-course-targets-wide.png");
                await Invoke(Target(window, "走班 · 物理走班 A 组"));
                var body = Named<TextBox>(window, "LiveAssignmentEditor");
                const string mathDraft = "完成练习册第十八页。错题本补写第 5 题的两种解法。";
                const string physicsDraft = "复核实验数据和单位。将电路图和原始读数写在同一页。";
                body.Text = physicsDraft;
                await Invoke(SubjectButton(window, "数学"));
                Require(model.CanEditLiveDraft && model.HasSingleLiveTarget &&
                    Named<TextBlock>(window, "LiveDestination").Text!.Contains("高二 4 班", StringComparison.Ordinal) &&
                    Named<TextBlock>(window, "LiveSingleTarget").IsEffectivelyVisible,
                    "A single administrative class is selected and visible in the fixed action row", checks);
                body.Text = "练习册";
                body.Focus();
                body.CaretIndex = 0;
                await Invoke(Named<Button>(window, "LivePhraseComplete"));
                Require(body.Text == "完成练习册" && body.IsFocused, "Quick words insert at the original caret without taking focus", checks);
                body.Text = mathDraft;
                var optional = Named<TextBox>(window, "LiveOptional");
                optional.Text = "第九题选做。";
                Named<TextBox>(window, "LiveBring").Text = "实验记录本";
                await WaitForLayout();
                Require(!model.CanPublishLive && model.LiveValidationText.Contains("携带日期", StringComparison.Ordinal),
                    "A bring item is kept as a draft and blocks publication until its date is set", checks);
                var date = Named<CalendarDatePicker>(window, "LiveBringDate");
                date.SelectedDate = fixture.Today.AddDays(2).ToDateTime(TimeOnly.MinValue);
                await WaitForLayout();
                Require(model.CanPublishLive && model.BringDateValue?.Date == fixture.Today.AddDays(2).ToDateTime(TimeOnly.MinValue) &&
                    optional.TranslatePoint(default, window)?.X > body.TranslatePoint(default, window)?.X,
                    "Wide composition keeps optional fields to the right and the carry date independent", checks);
                await Snapshot(window, output, "01-entry-wide.png");

                window.Width = 840;
                window.Height = 600;
                await WaitForNotice(() => window.ClientSize == new Size(840, 600));
                await WaitForLayout();
                size = WindowSize(window);
                Require(body.Bounds.Height > 220 && body.Bounds.Width > 480 &&
                    Named<Button>(window, "LivePublish").Bounds.Height >= 44 && !optional.IsEffectivelyVisible &&
                    model.ShowLiveNarrowExtras && !window.GetVisualDescendants().OfType<Button>().Any(button =>
                        button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "ReviewEntry"),
                    "At 840×600 the dominant editor, extras shortcuts and direct action fit together", checks);
                await Snapshot(window, output, "02-entry-narrow.png");
                await Invoke(Named<Button>(window, "LiveOpenBring"));
                Require(optional.IsEffectivelyVisible && date.IsEffectivelyVisible && !body.IsEffectivelyVisible,
                    "Narrow extras open only once in the same sheet and retain their data", checks);
                await Snapshot(window, output, "03-narrow-extras.png");
                await Invoke(Named<Button>(window, "LiveCloseExtras"));
                Require(body.IsEffectivelyVisible && body.Text == mathDraft && model.OptionalText == "第九题选做。",
                    "Returning from extras keeps both drafts intact", checks);
                body.Focus();
                model.Resize(840, 600, true, 240);
                await WaitForLayout();
                var publish = Named<Button>(window, "LivePublish");
                Require(!model.ShowLiveChoices && body.Bounds.Height > 100 &&
                    publish.TranslatePoint(new Point(0, publish.Bounds.Height), window) is { Y: <= 360 } &&
                    Named<TextBlock>(window, "LiveDestination").Text!.Contains("高二 4 班", StringComparison.Ordinal),
                    "Docked inset retains the editor, full destination and publish action above the keyboard", checks);
                await Snapshot(window, output, "04-keyboard-inset.png");
                model.Resize(840, 600, false, 0);
                await WaitForLayout();

                await Control("offline");
                window.Close();
                live = await Open(profile, 840, 600, BoardPresentation.Spread, client);
                window = live.Window;
                model = live.Model;
                await WaitForNotice(() => model.ShowEntryAction);
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                Require(model.EditorText == mathDraft && model.OptionalText == "第九题选做。" &&
                    model.BringText == "实验记录本" && model.BringDateValue is not null,
                    "Reopening offline restores original Chinese text, optional work and carry date", checks);
                await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => model.Feedback.Contains("暂时无法发布", StringComparison.Ordinal) && !model.HasLiveJob);
                Require((await Control("stats")).GetProperty("entryPosts").GetInt32() == 0 && model.Editing && !model.HasLiveRecovery,
                    "An offline authorization request retains drafts before any POST", checks);
                await Control("online");
                if (Environment.GetEnvironmentVariable("BANJIAN_NATIVE_KEYBOARD") == "1")
                {
                    await CheckNativeEntryKeyboard(window, Named<TextBox>(window, "LiveAssignmentEditor"), checks, output);
                    await WaitForNotice(() => model.ShowLiveChoices);
                }
                else await Invoke(Named<Button>(window, "LivePublish"));
                await WaitForNotice(() => model.Feedback.Contains("数学已发布到", StringComparison.Ordinal) && !model.HasLiveJob);
                var first = await Control("stats");
                Require(model.Editing && model.EditorText.Length == 0 && first.GetProperty("entryPosts").GetInt32() == 1 &&
                    first.GetProperty("writes").EnumerateArray().Single().GetProperty("targets")[0].GetProperty("workspaceId").GetString() == fixture.RoomId,
                    "One tap publishes only the selected class, in place, even with other drafts", checks);
                await Snapshot(window, output, "05-published-in-place.png");

                await Invoke(SubjectButton(window, "物理"));
                Require(!model.CanPublishLive && !model.CanEditLiveDraft && model.EditorText.Length == 0,
                    "Switching subjects never carries class or body into an ambiguous destination", checks);
                await Invoke(Target(window, "走班 · 物理走班 A 组"));
                Require(model.EditorText == physicsDraft, "Publishing another class leaves the course-group draft available", checks);
                await Control("lose-physics-response");
                var direct = Named<Button>(window, "LivePublish");
                direct.Click += (_, _) => model.PublishLiveCommand.Execute(null);
                await Invoke(direct);
                await WaitForNotice(() => model.Editing && model.ShowLiveRecovery &&
                    model.Feedback.Contains("待核实", StringComparison.Ordinal));
                EntryRow pending = model.LiveRecovery!;
                Guid originalId = pending.LiveOperation!.RequestId;
                var seeded = await Control("stats");
                AssertWrites(seeded, originalId);
                Require(seeded.GetProperty("entryPosts").GetInt32() == 2 && pending.Scope == "走班 · 物理走班 A 组",
                    "Two immediate clicks only POST once when the course-group response is lost after commit", checks);
                await Snapshot(window, output, "06-lost-response.png");

                await Control("offline");
                window.Close();
                live = await Open(profile, 840, 600, BoardPresentation.Spread, client);
                window = live.Window;
                model = live.Model;
                await WaitForNotice(() => model.ShowEntryAction);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.Editing && model.LiveRecovery?.LiveOperation?.RequestId == originalId,
                    "Reopening offline shows the original pending request inside the editor", checks);
                await Control("online");
                await Invoke(Named<Button>(window, "LiveVerifyReceipt"));
                await WaitForNotice(() => !model.HasLiveRecovery && model.Feedback.Contains("原编号已查回", StringComparison.Ordinal));
                var afterLookup = await Control("stats");
                AssertWrites(afterLookup, originalId);
                Require(afterLookup.GetProperty("entryPosts").GetInt32() == 2 && afterLookup.GetProperty("receiptReads").GetInt32() == 1,
                    "Original-ID lookup is GET only and creates no duplicate publication", checks);
                await Snapshot(window, output, "07-original-receipt.png");
                await Invoke(Named<Button>(window, "LiveCloseEditor"));
                await ConnectSchool(window, fixture.SecondLogin);
                await WaitForNotice(() => model.ClassName == "高二 5 班" && model.LiveChoices.Any(row => row.Scope.Contains("B 组")));
                await Invoke(Named<Button>(window, "CloseNotices"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.Editing && !model.HasLiveRecovery && model.LiveChoices.All(row => !row.HasBody),
                    "An actual binding change isolates the first screen's drafts and receipts", checks);
                var otherSession = new SchoolNoticeProfile(profile).Load()!.Session!;
                Require(await client.FindEntryAsync(origin, otherSession, originalId, CancellationToken.None) is null,
                    "The HTTP receipt route hides the original request from the other binding", checks);
                await Snapshot(window, output, "06-new-binding.png");
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", checks, error, size,
                    os = Environment.OSVersion.VersionString, keyboard = Environment.GetEnvironmentVariable("BANJIAN_NATIVE_KEYBOARD") == "1"
                        ? "Native Windows touch keyboard and simulated inset" : "Simulated Windows input-pane inset"
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task ConnectSchool(MainWindow current, string code)
        {
            await Invoke(Named<Button>(current, "DockNotices"));
            await Invoke(Named<Button>(current, "OpenNoticeConnection"));
            Named<TextBox>(current, "NoticeServer").Text = fixture.Origin;
            Named<TextBox>(current, "NoticeSchoolCode").Text = fixture.SchoolCode;
            Named<TextBox>(current, "NoticeLoginCode").Text = code;
            Named<TextBox>(current, "NoticePin").Text = fixture.Pin;
            await Invoke(Named<Button>(current, "ConnectNotices"));
        }

        async Task<JsonElement> Control(string operation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/__fixture/" + operation);
            request.Headers.Add("X-Fixture-Key", fixture.Control);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        void AssertWrites(JsonElement stats, Guid original)
        {
            var writes = stats.GetProperty("writes").EnumerateArray().ToArray();
            if (writes.Length != 2) throw new InvalidOperationException("Exactly two classroom publications are required.");
            var course = writes.Single(item => item.GetProperty("creationRequestId").GetString() == original.ToString("N"));
            var math = writes.Single(item => item.GetProperty("creationRequestId").GetString() != original.ToString("N"));
            var metadata = math.GetProperty("contentJson");
            bool correct = course.GetProperty("targets")[0].GetProperty("workspaceId").GetString() == fixture.CourseId &&
                math.GetProperty("targets")[0].GetProperty("workspaceId").GetString() == fixture.RoomId &&
                metadata.GetProperty("optionalContent").GetString() == "第九题选做。" &&
                metadata.GetProperty("preparation").GetProperty("date").GetString() == fixture.Today.AddDays(2).ToString("yyyy-MM-dd") &&
                metadata.GetProperty("preparation").GetProperty("text").GetString() == "实验记录本" &&
                math.GetProperty("boardDate").GetDateTimeOffset().Date == fixture.Today.ToDateTime(TimeOnly.MinValue) &&
                writes.All(item => !item.GetProperty("isCertified").GetBoolean());
            if (!correct) throw new InvalidOperationException("Database fields or class targets differ from the selected draft.");
        }
    }

    private static Button SubjectButton(Window window, string subject) => window.GetVisualDescendants().OfType<Button>().Single(
        control => control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == "LiveSubject" &&
        control.CommandParameter is LiveEntrySubject row && row.Name == subject);

    private static Button Target(Window window, string scope) => window.GetVisualDescendants().OfType<Button>().Single(
        control => control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == "LiveTarget" &&
        control.CommandParameter is EntryRow row && row.Scope == scope);
}
