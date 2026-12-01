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
                await WaitForNotice(() => model.ShowEntryAction && model.LiveChoices.Count == 3);
                await Invoke(Named<Button>(window, "CloseNotices"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "物理"));
                Require(model.LiveTargets.Select(row => row.Scope).ToHashSet().SetEquals(["走班 · 物理走班 A 组", "走班 · 物理走班 C 组"]) &&
                    !model.CanEditLiveDraft && !model.CanReview && model.LiveTargets.All(row => !row.IsSelected),
                    "Only allowed course groups are shown and an ambiguous destination is never auto-selected", checks);
                await Snapshot(window, output, "00-course-targets-wide.png");
                await Invoke(SubjectButton(window, "数学"));
                Require(model.CanEditLiveDraft && model.HasSingleLiveTarget && model.SingleLiveTargetLabel == "行政班 · 高二 4 班" &&
                    Named<Border>(window, "LiveSingleTarget").IsEffectivelyVisible,
                    "The single administrative class is selected and visibly confirmed below the subject", checks);
                var body = Named<TextBox>(window, "LiveAssignmentEditor");
                body.Text = "中文输入验收：完成练习册第十八页。";
                Named<TextBox>(window, "LiveOptional").Text = "第九题选做。";
                Named<TextBox>(window, "LiveBring").Text = "实验记录本";
                await WaitForLayout();
                Require(!model.CanReview && model.LiveValidationText.Contains("携带日期", StringComparison.Ordinal),
                    "A bring item is kept as a draft and blocks review until its own date is set", checks);
                Named<CalendarDatePicker>(window, "LiveBringDate").SelectedDate =
                    fixture.Today.AddDays(2).ToDateTime(TimeOnly.MinValue);
                await WaitForLayout();
                Require(model.CanReview && model.BringDateValue?.Date == fixture.Today.AddDays(2).ToDateTime(TimeOnly.MinValue),
                    "The carry date is explicit and independent of the board date", checks);
                await Snapshot(window, output, "00-entry-wide.png");
                window.Width = 840;
                window.Height = 600;
                await WaitForNotice(() => window.ClientSize == new Size(840, 600));
                size = WindowSize(window);
                var form = Named<ScrollViewer>(window, "LiveEntryForm");
                await Snapshot(window, output, "01-entry-fields.png");
                var optional = Named<TextBox>(window, "LiveOptional");
                Console.WriteLine($"Viewport={form.Bounds.Size}, required={body.TranslatePoint(default, form)}+{body.Bounds.Height}, " +
                    $"optional={optional.TranslatePoint(default, form)}+{optional.Bounds.Height}, offset={form.Offset}");
                Require(IsInForm(body, form) && IsInForm(optional, form) &&
                    Named<Button>(window, "ReviewEntry").Bounds.Width < 200,
                    "At 840×600, required and optional editors fit above the fixed compact action row", checks);
                form.ScrollToEnd();
                await WaitForLayout();
                Require(IsInForm(Named<CalendarDatePicker>(window, "LiveBringDate"), form),
                    "The carry-date field is reachable in the same form", checks);
                await Snapshot(window, output, "01b-preparation.png");
                form.ScrollToHome();
                await WaitForLayout();

                body.Focus();
                model.Resize(840, 600, true, 240);
                await WaitForLayout();
                var reviewButton = Named<Button>(window, "ReviewEntry");
                Require(body.Text == "中文输入验收：完成练习册第十八页。" &&
                        reviewButton.TranslatePoint(new Point(0, reviewButton.Bounds.Height), window) is { Y: <= 370 },
                    "At 840×600, a docked keyboard inset keeps the draft and review control above the keyboard", checks);
                await Snapshot(window, output, "02-keyboard-inset.png");
                model.Resize(840, 600, false, 0);
                await WaitForLayout();

                if (Environment.GetEnvironmentVariable("BANJIAN_NATIVE_KEYBOARD") == "1")
                {
                    await CheckNativeEntryKeyboard(window, body, checks, output);
                    await WaitForNotice(() => model.ShowLiveChoices);
                }
                await Invoke(SubjectButton(window, "物理"));
                Require(!model.CanReview && !model.CanEditLiveDraft && model.EditorText.Length == 0,
                    "Switching subjects never carries the preceding class or its text into an ambiguous destination", checks);
                await Invoke(Target(window, "走班 · 物理走班 A 组"));
                body.Text = "物理真实录入：复核实验数据和单位。";
                await Control("offline");
                window.Close();
                live = await Open(profile, 840, 600, BoardPresentation.Spread, client);
                window = live.Window;
                model = live.Model;
                await WaitForNotice(() => model.ShowEntryAction);
                await Invoke(Named<Button>(window, "OpenEntry"));
                await Invoke(SubjectButton(window, "数学"));
                Require(model.EditorText == "中文输入验收：完成练习册第十八页。" &&
                    model.OptionalText == "第九题选做。" && model.BringText == "实验记录本" && model.BringDateValue is not null,
                    "Reopening offline restores original Chinese text, optional work and carry date", checks);
                await Invoke(SubjectButton(window, "物理"));
                await Invoke(Target(window, "走班 · 物理走班 A 组"));
                Require(model.EditorText == "物理真实录入：复核实验数据和单位。",
                    "Switching to the course group restores only its own draft", checks);
                await Invoke(Named<Button>(window, "ReviewEntry"));
                await Snapshot(window, output, "03-target-review.png");
                await Invoke(Named<Button>(window, "SubmitEntry"));
                await WaitForNotice(() => model.Feedback.Contains("暂时无法核对", StringComparison.Ordinal));
                Require((await Control("stats")).GetProperty("entryPosts").GetInt32() == 0 && model.Reviewing,
                    "An offline preflight preserves drafts before any POST", checks);

                await Control("online");
                await Control("lose-physics-response");
                await Invoke(Named<Button>(window, "SubmitEntry"));
                await WaitForNotice(() => model.ShowingResults && model.SubmittedCount == 1 && model.HasPendingRows &&
                    model.Feedback.Contains("待核实", StringComparison.Ordinal));
                EntryRow pending = model.ResultRows.Single(row => row.HasPending);
                Guid originalId = pending.LiveOperation!.RequestId;
                var seeded = await Control("stats");
                AssertWrites(seeded, originalId);
                Require(seeded.GetProperty("entryPosts").GetInt32() == 2 && pending.Scope == "走班 · 物理走班 A 组",
                    "KV committed both targets while the course-group response was lost", checks);
                await Snapshot(window, output, "04-lost-response.png");

                await Control("offline");
                window.Close();
                live = await Open(profile, 840, 600, BoardPresentation.Spread, client);
                window = live.Window;
                model = live.Model;
                await WaitForNotice(() => model.ShowEntryAction);
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.ShowingResults && model.ResultRows.Single(row => row.HasPending).LiveOperation!.RequestId == originalId,
                    "Reopening offline restores the original pending request and the accepted class result", checks);
                await Control("online");
                await Invoke(Named<Button>(window, "VerifyReceipt"));
                await WaitForNotice(() => model.SubmittedCount == 2 && !model.HasPendingRows);
                var afterLookup = await Control("stats");
                AssertWrites(afterLookup, originalId);
                Require(afterLookup.GetProperty("entryPosts").GetInt32() == 2 &&
                    afterLookup.GetProperty("receiptReads").GetInt32() == 1 &&
                    model.ResultRows.Any(row => row.LiveOperation is { Recovered: true } && row.LiveOperation.RequestId == originalId),
                    "Original-ID lookup is GET only and creates no duplicate publication", checks);
                await Snapshot(window, output, "05-original-receipt.png");
                await Invoke(Named<Button>(window, "CloseEntry"));
                await ConnectSchool(window, fixture.SecondLogin);
                await WaitForNotice(() => model.ClassName == "高二 5 班" && model.LiveChoices.Any(row => row.Scope.Contains("B 组")));
                await Invoke(Named<Button>(window, "CloseNotices"));
                await Invoke(Named<Button>(window, "OpenEntry"));
                Require(model.Editing && !model.ResultRows.Any() && model.LiveChoices.All(row => !row.HasBody),
                    "An actual switch to another binding cannot restore the first screen's drafts or receipts", checks);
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
            if (!correct) throw new InvalidOperationException("Database fields or class targets differ from the review.");
        }
    }

    private static bool IsInForm(Control field, ScrollViewer form) =>
        field.TranslatePoint(default, form) is { Y: >= 0 } top && top.Y + field.Bounds.Height <= form.Bounds.Height + 1;

    private static Button SubjectButton(Window window, string subject) => window.GetVisualDescendants().OfType<Button>().Single(
        control => control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == "LiveSubject" &&
        control.CommandParameter is LiveEntrySubject row && row.Name == subject);

    private static Button Target(Window window, string scope) => window.GetVisualDescendants().OfType<Button>().Single(
        control => control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == "LiveTarget" &&
        control.CommandParameter is EntryRow row && row.Scope == scope);
}
