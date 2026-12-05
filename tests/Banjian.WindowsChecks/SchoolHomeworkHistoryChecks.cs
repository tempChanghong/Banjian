using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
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
    private sealed record HomeworkHistoryFixture(string Origin, string Cert, string SchoolCode,
        string LoginCode, string Pin, string Control, HomeworkHistorySeed History);
    private sealed record HomeworkHistorySeed(string PublicationId, string ForbiddenId,
        string Title, string Original, string Updated);

    private static int CheckSchoolHomeworkHistory(string output, string fixturePath)
    {
        if (!CloakWindows) throw new InvalidOperationException("Run the fixture with the native window cloaked.");
        output = Path.GetFullPath(output);
        fixturePath = Path.GetFullPath(fixturePath);
        Directory.CreateDirectory(output);
        var fixture = JsonSerializer.Deserialize<HomeworkHistoryFixture>(File.ReadAllText(fixturePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var origin = new Uri(fixture.Origin);
        if (!origin.IsLoopback || origin.Scheme != Uri.UriSchemeHttps || fixture.History is null)
            throw new InvalidOperationException("Use the isolated loopback HTTPS homework history fixture.");

        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(
            Path.GetFullPath(fixture.Cert, Path.GetDirectoryName(fixturePath)!)));
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, peer, _, _) =>
                request.RequestUri?.GetLeftPart(UriPartial.Authority) == origin.GetLeftPart(UriPartial.Authority) &&
                peer is not null && peer.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span)
        };
        using var http = new HttpClient(handler) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(10) };
        var client = new SchoolNoticeClient(http);
        string profile = Path.Combine(output, "isolated-profile");
        if (Directory.Exists(profile)) throw new InvalidOperationException("Choose a new fixture output directory.");
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        MainWindow? window = null;
        string? error = null;
        object? outcome = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UsePlatformDetect().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                (window, var model) = await Open(profile, 840, 600, BoardPresentation.Spread, client);
                nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
                await Invoke(Named<Button>(window, "DockNotices"));
                await Invoke(Named<Button>(window, "OpenNoticeConnection"));
                Named<TextBox>(window, "NoticeServer").Text = fixture.Origin;
                Named<TextBox>(window, "NoticeSchoolCode").Text = fixture.SchoolCode;
                Named<TextBox>(window, "NoticeLoginCode").Text = fixture.LoginCode;
                Named<TextBox>(window, "NoticePin").Text = fixture.Pin;
                await Invoke(Named<Button>(window, "ConnectNotices"));
                await WaitForNotice(() => model.AllCards.Any(card => card.Title == fixture.History.Title));
                if (model.NoticeCenterOpen) await Invoke(Named<Button>(window, "CloseNotices"));
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                Require(model.AllCards.Single(card => card.Title == fixture.History.Title) is { } physics &&
                    physics.SubjectId == fixture.History.PublicationId && physics.Group.Contains("走班 A 组", StringComparison.Ordinal) &&
                    physics.Body == fixture.History.Updated && model.AllCards.All(card => card.SubjectId != fixture.History.ForbiddenId),
                    "The authenticated board contains the current A-group assignment and omits the B-group assignment", checks);

                Button? FindHistoryAction() => window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "HomeworkHistoryAction" &&
                    button.CommandParameter is BoardCard card && card.SubjectId == fixture.History.PublicationId);
                await WaitForNotice(() => FindHistoryAction() is not null);
                var action = FindHistoryAction()!;
                Require(action.Bounds.Width >= 44 && action.Bounds.Height >= 44 && action.Focus(),
                    "The A-group history icon is stationary, keyboard focusable, and touch sized in the 840 × 600 board", checks);
                await Snapshot(window, output, "01-history-card.png");

                var baseline = await HistoryStats();
                await Invoke(action);
                await WaitForNotice(() => model.HistoryOpen && model.HistoryRows.Count >= 2 && !model.HistoryLoading);
                var versions = Named<ListBox>(window, "HomeworkHistoryRows");
                var reader = Named<Control>(window, "HomeworkHistoryReader");
                var heading = window.GetVisualDescendants().OfType<Control>()
                    .Single(control => control.Name == "HistoryPanel" && control.IsEffectivelyVisible);
                Require(TopLevel.GetTopLevel(heading) == window && reader.IsEffectivelyVisible &&
                    model.HistoryRows.Count == 2 && model.SelectedHistoryRow is { Revision: 2, IsCurrent: true } &&
                    model.HistoryBody.Contains(fixture.History.Updated, StringComparison.Ordinal),
                    "The same-window history opens on the exact current version from PostgreSQL", checks);
                await Snapshot(window, output, "02-history-current.png");

                versions.SelectedItem = model.HistoryRows.Single(row => row.Revision == 1);
                await WaitForNotice(() => model.SelectedHistoryRow is { Revision: 1, IsCurrent: false } &&
                    model.HistoryBody.Contains(fixture.History.Original, StringComparison.Ordinal));
                Require(reader.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                    text.Text?.Contains(fixture.History.Original, StringComparison.Ordinal) == true),
                    "Selecting the older version renders its original body", checks);
                await Snapshot(window, output, "03-history-older.png");

                await Invoke(Named<Button>(window, "CloseHomeworkHistory"));
                await WaitForNotice(() => !model.HistoryOpen && FindHistoryAction() is { IsFocused: true });
                Require(model.AllCards.Single(card => card.Title == fixture.History.Title).Body == fixture.History.Updated,
                    "Closing returns focus to the same history icon and keeps the current board content", checks);

                var beforeDelay = await HistoryStats();
                await HistoryStats("hold-next-history");
                await Invoke(FindHistoryAction()!);
                await WaitForNotice(async () => model.HistoryLoading && (await HistoryStats()).Reads > beforeDelay.Reads);
                await Invoke(Named<Button>(window, "CloseHomeworkHistory"));
                var mathAction = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    AutomationProperties.GetAutomationId(button) == "HomeworkHistoryAction" &&
                    button.CommandParameter is BoardCard { Subject: "数学" });
                await Invoke(mathAction);
                await WaitForNotice(() => model.HistoryOpen && !model.HistoryLoading &&
                    model.HistoryBody.Contains("练习册第 82 页。", StringComparison.Ordinal));
                await HistoryStats("release-history");
                await WaitForLayout();
                Require(model.HistoryTitle == "历史版本 · 数学" && model.HistoryRows.Count == 1 &&
                    model.HistoryBody.Contains("练习册第 82 页。", StringComparison.Ordinal) &&
                    !model.HistoryBody.Contains(fixture.History.Original, StringComparison.Ordinal),
                    "Closing a pending A-group read and opening math never replaces the new history with the released response", checks);
                await Invoke(Named<Button>(window, "CloseHomeworkHistory"));

                var session = new SchoolNoticeProfile(profile).Load()?.Session ??
                    throw new InvalidOperationException("The fixture did not persist its own classroom binding.");
                using var unauthorized = new HttpRequestMessage(HttpMethod.Get,
                    $"api/v2/classroom-screens/publications/{Uri.EscapeDataString(fixture.History.ForbiddenId)}/revisions?limit=2");
                unauthorized.Headers.Add("X-Classworks-Screen-Token", session.Token);
                using var rejected = await http.SendAsync(unauthorized);
                Require(rejected.StatusCode == HttpStatusCode.Forbidden,
                    "The same authenticated screen is denied the other group's revision list by KV", checks);

                var final = await HistoryStats();
                Require(final.Reads - baseline.Reads >= 5 && final.Writes == 0 && final.Versions == 2 && IsCloaked(window, handle),
                    "Reviewing history leaves both stored revisions intact, performs zero screen writes, and keeps the original window cloaked", checks);
                outcome = new { reads = final.Reads - baseline.Reads, writes = final.Writes, versions = final.Versions,
                    window = WindowSize(window) };
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "history-result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", checks, outcome, error
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task<(int Reads, int Writes, int Versions)> HistoryStats(string operation = "stats")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "__fixture/" + operation);
            request.Headers.Add("X-Fixture-Key", fixture.Control);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var payload = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("history");
            return (payload.GetProperty("reads").GetInt32(), payload.GetProperty("writes").GetInt32(),
                payload.GetProperty("revisions").GetInt32());
        }
    }
}
