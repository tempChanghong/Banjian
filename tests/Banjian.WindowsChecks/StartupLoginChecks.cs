using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckStartupLogin(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure(() => new App { Profile = output }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                string wideProfile = Path.Combine(output, "login-wide-" + Guid.NewGuid().ToString("N"));
                var wide = await OpenStartup(wideProfile, 1500, 900,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, presetReader: () => null));
                window = wide.Window;
                Require(wide.Model.StartupLoginOpen && wide.Model.StartupLoginEnabled,
                    "a clean profile opens the startup login page", checks);
                var card = Named<Button>(window, "StartupConnectButton");
                var demo = Named<Button>(window, "StartupEnterDemoButton");
                var scroll = Named<ScrollViewer>(window, "StartupLoginScroll");
                Require(card.Bounds.Height >= 44 && demo.Bounds.Height >= 44 &&
                    scroll.Extent.Width <= scroll.Viewport.Width + 1,
                    "the wide login page keeps touch targets and has no horizontal overflow", checks);
                await Snapshot(window, output, "01-startup-login-wide.png");
                var wideLogin = window.GetVisualDescendants().OfType<StartupLoginView>().Single();
                var floating = new Rect(1050, 450, 400, 380);
                wideLogin.AvoidKeyboard(floating, false, window.ClientSize);
                await WaitForLayout();
                var first = card.TranslatePoint(default, window);
                wideLogin.AvoidKeyboard(floating, false, window.ClientSize);
                await WaitForLayout();
                Require(first is { } position && position.Y + card.Bounds.Height <= floating.Top &&
                    card.TranslatePoint(default, window) == first, "repeated floating keyboard reports keep a stable wide layout", checks);
                wideLogin.AvoidKeyboard(default, false, window.ClientSize);
                await WaitForLayout();
                await Invoke(demo);
                await WaitForNotice(() => !wide.Model.StartupLoginOpen);
                Require(wide.Model.AllCards.Count == 6 && Named<Button>(window, "BoardConnectSchool").IsEffectivelyVisible &&
                    !File.Exists(Path.Combine(wideProfile, "notice-screen.dpapi")),
                    "the demo entry opens the local board without writing credentials", checks);
                window.Close();
                window = null;

                string narrowProfile = Path.Combine(output, "login-narrow-" + Guid.NewGuid().ToString("N"));
                using var accessFeed = new AccessRetryFeed();
                using var accessHttp = new HttpClient(accessFeed);
                var narrow = await OpenStartup(narrowProfile, 820, 540,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, presetReader: () => null), new SchoolNoticeClient(accessHttp));
                window = narrow.Window;
                var narrowScroll = Named<ScrollViewer>(window, "StartupLoginScroll");
                var loginView = window.GetVisualDescendants().OfType<StartupLoginView>().Single();
                var narrowConnect = Named<Button>(window, "StartupConnectButton");
                Require(narrow.Model.StartupLoginOpen && narrowScroll.Extent.Width <= narrowScroll.Viewport.Width + 1 &&
                    narrowConnect.Bounds.Height >= 44,
                    "the 820x540 login page stays scrollable with no horizontal overflow", checks);
                Require(IsFullyInside(narrowConnect, loginView) && narrowScroll.Offset.Y <= .5,
                    "at 820x540 the primary connect action is fully inside the login viewport without initial scrolling", checks);
                await Snapshot(window, output, "02-startup-login-820x540.png");

                loginView.AvoidKeyboard(new Rect(0, 300, 820, 240), docked: true, new Size(820, 540));
                var pin = Named<TextBox>(window, "StartupPin");
                pin.Focus();
                pin.BringIntoView();
                await WaitForLayout();
                Require(IsFullyInside(pin, narrowScroll) && IsInViewport(window, pin) &&
                    narrowConnect.TranslatePoint(new Point(0, narrowConnect.Bounds.Height), window) is { Y: <= 300 },
                    "a docked keyboard reserves the bottom inset and keeps the PIN field reachable", checks);
                narrowScroll.Offset = new Vector(0, narrowScroll.Extent.Height);
                await WaitForLayout();
                Require(IsInViewport(window, Named<Button>(window, "StartupConnectButton")),
                    "the primary action remains reachable after the keyboard inset", checks);
                await CheckAccessKeyboard(window, narrow.Model, accessFeed, output, checks);
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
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
        return error is null ? 0 : 1;
    }

    private static int CheckStartupPreset(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure(() => new App { Profile = output }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var preset = new SchoolAccessPreset("https://preset.example/", "示例中学", "TJ2HS",
                    SchoolAccessPresetSource.LocalDownloader);
                var currentPreset = preset;
                string profile = Path.Combine(output, "preset-" + Guid.NewGuid().ToString("N"));
                var opened = await OpenStartup(profile, 1280, 720,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, () => currentPreset, _ => preset));
                window = opened.Window;
                var model = opened.Model;
                Require(model.StartupLoginOpen && model.ShowStartupPresetCard &&
                    model.StartupPresetSchoolName == "示例中学" &&
                    model.StartupPresetSourceLabel == "本机暂存 · NPDownloader" &&
                    model.StartupServerSummary == "https://preset.example" &&
                    model.StartupPresetCodeLabel == "校码 TJ2HS",
                    "the preset is shown as a school summary with its trust source", checks);
                Require(string.IsNullOrEmpty(model.NoticeLoginCode) && string.IsNullOrEmpty(model.NoticePin) &&
                    !model.NoticeConnectionActive,
                    "a preset never auto-fills the screen account, PIN, or logs in", checks);
                var account = Named<TextBox>(window, "StartupLoginCode");
                account.Text = "screen-1";
                Named<TextBox>(window, "StartupPin").Text = "1234";
                await WaitForLayout();

                var preset2 = new SchoolAccessPreset("https://preset2.example", "第二所学校", "NEW",
                    SchoolAccessPresetSource.LocalDownloader);
                currentPreset = preset2;
                model.RefreshStartupPresetOnActivation();
                await WaitForLayout();
                Require(model.NoticeServer == preset.BackendUrl && model.StartupPresetSchoolName == preset.SchoolName &&
                    model.NoticeSchoolCode == "TJ2HS" && model.NoticeLoginCode == "screen-1" && model.NoticePin == "1234" &&
                    model.ShowDetectedPreset && model.DetectedPresetLabel.Contains(preset2.SchoolName),
                    "activation offers a new server without changing the active school or sending credentials", checks);

                await Invoke(Named<Button>(window, "StartupChangeServer"));
                var serverBox = Named<TextBox>(window, "StartupServer");
                serverBox.Text = "https://manual.example";
                await WaitForLayout();
                var preset3 = new SchoolAccessPreset("https://preset3.example", "第三所学校", "THREE",
                    SchoolAccessPresetSource.MachineBanjian);
                currentPreset = preset3;
                model.RefreshStartupPresetOnActivation();
                await WaitForLayout();
                Require(model.NoticeServer == "https://manual.example" &&
                    model.NoticeSchoolCode == "" && model.NoticeLoginCode == "" && model.NoticePin == "" &&
                    model.DetectedPresetLabel.Contains(preset3.SchoolName),
                    "manual changes clear the previous identity and a later candidate leaves the address intact", checks);

                var changeScroll = Named<ScrollViewer>(window, "StartupLoginScroll");
                Require(model.ShowStartupServerEditor && !model.ShowStartupPresetCard &&
                    Named<TextBox>(window, "StartupServer").IsEffectivelyVisible &&
                    string.IsNullOrEmpty(Named<TextBox>(window, "StartupLoginCode").Text),
                    "the manual address editor no longer displays the old account", checks);
                Require(NoVerticalOverflow(changeScroll) &&
                    Named<Button>(window, "UseDetectedPresetButton").IsEffectivelyVisible,
                    "at 1280x720 the server-change link state fits without vertical scrolling", checks);
                await Snapshot(window, output, "03-startup-preset-change.png");
                Require(model.Back() && model.ShowStartupPresetCard && model.NoticeServer == preset.BackendUrl &&
                    model.NoticeSchoolCode == preset.SchoolCode && model.NoticeLoginCode == "screen-1" && model.NoticePin == "1234",
                    "cancel restores the original school and its unsubmitted input", checks);
                await Invoke(Named<Button>(window, "UseDetectedPresetButton"));
                Require(model.NoticeServer == preset3.BackendUrl && model.NoticeSchoolCode == "THREE" &&
                    model.StartupPresetSourceLabel == preset3.SourceLabel && model.NoticeLoginCode == "" && model.NoticePin == "",
                    "explicit adoption replaces all school fields and clears the old identity", checks);
                model.NoticeLoginCode = "screen-3";
                model.NoticePin = "5678";
                currentPreset = preset3 with { SchoolName = "新校名", BackendUrl = "https://PRESET3.example:443/" };
                model.RefreshStartupPresetOnActivation();
                await Invoke(Named<Button>(window, "UseDetectedPresetButton"));
                Require(model.StartupPresetSchoolName == "新校名" && model.NoticeLoginCode == "screen-3" && model.NoticePin == "5678",
                    "renaming the same school at an equivalent origin keeps input", checks);
                currentPreset = preset3 with { SchoolCode = null };
                model.RefreshStartupPresetOnActivation();
                await Invoke(Named<Button>(window, "UseDetectedPresetButton"));
                Require(model.NoticeSchoolCode == "" && model.NoticeLoginCode == "" && model.NoticePin == "",
                    "a candidate without a school code never inherits a previous code or identity", checks);
                model.NoticeLoginCode = "screen-3";
                model.NoticePin = "1234";
                Require(model.TryImportStartupPreset("fixture.np-school.json") && model.NoticeServer == preset.BackendUrl &&
                    model.NoticeSchoolCode == preset.SchoolCode && model.NoticeLoginCode == "" && model.NoticePin == "",
                    "explicit import changes the entire school and clears entered credentials", checks);
                window.Close();
                window = null;

                string httpProfile = Path.Combine(output, "http-warning-" + Guid.NewGuid().ToString("N"));
                const string httpMessage = "检测到学校预配置，但地址不是 HTTPS，班笺无法连接；请管理员更新为 HTTPS 地址。";
                var httpOpened = await OpenStartup(httpProfile, 1280, 720,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, presetDetailReader: () =>
                        new SchoolAccessPresetReadResult(null, SchoolAccessPresetReadIssue.InsecureScheme, httpMessage)));
                window = httpOpened.Window;
                Require(httpOpened.Model.StartupLoginOpen && !httpOpened.Model.HasStartupPreset &&
                    string.IsNullOrEmpty(httpOpened.Model.NoticeServer) &&
                    httpOpened.Model.StartupFeedback == httpMessage &&
                    Named<TextBlock>(window, "StartupFeedbackText").IsEffectivelyVisible,
                    "an HTTP preset shows a calm warning and never pre-fills the insecure address", checks);
                await Snapshot(window, output, "05-startup-http-warning.png");
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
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
        return error is null ? 0 : 1;
    }

    private static int CheckStartupDisconnectAndRecovery(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure(() => new App { Profile = output }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                string corruptProfile = Path.Combine(output, "corrupt-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(corruptProfile);
                string corruptFile = Path.Combine(corruptProfile, "notice-screen.dpapi");
                File.WriteAllBytes(corruptFile, [1, 2, 3]);
                var corrupt = await OpenStartup(corruptProfile, 1280, 720,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, presetReader: () => null));
                window = corrupt.Window;
                Require(corrupt.Model.StartupLoginOpen &&
                    corrupt.Model.StartupFeedback.Contains("无法读取", StringComparison.Ordinal) &&
                    File.Exists(corruptFile),
                    "a damaged DPAPI file opens recovery without deleting the original file", checks);
                window.Close();
                window = null;

                string missingSessionProfile = Path.Combine(output, "session-missing-" + Guid.NewGuid().ToString("N"));
                new SchoolNoticeProfile(missingSessionProfile).Save(
                    new("https://school.example/", "SCH01", "screen-1", null));
                var otherPreset = new SchoolAccessPreset("https://other.example", "另一所学校", "OTHER",
                    SchoolAccessPresetSource.MachineNpeEduTools);
                var missing = await OpenStartup(missingSessionProfile, 1280, 720,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, () => otherPreset));
                window = missing.Window;
                Require(missing.Model.StartupLoginOpen &&
                    missing.Model.NoticeServer == "https://school.example/" &&
                    missing.Model.NoticeSchoolCode == "SCH01" &&
                    missing.Model.NoticeLoginCode == "screen-1" &&
                    string.IsNullOrEmpty(missing.Model.NoticePin),
                    "a missing session keeps the last origin and account instead of overwriting them with a preset", checks);
                window.Close();
                window = null;

                string liveProfile = Path.Combine(output, "live-" + Guid.NewGuid().ToString("N"));
                new SchoolNoticeProfile(liveProfile).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
                    new("token-original", "original", "school", "原试验屏")));
                using var liveFeed = new EntryReceiptFeed();
                using var liveHttp = new HttpClient(liveFeed);
                var live = await OpenStartup(liveProfile, 1280, 720,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, presetReader: () => otherPreset with { SchoolCode = null }),
                    new SchoolNoticeClient(liveHttp));
                window = live.Window;
                Require(!live.Model.StartupLoginOpen && live.Model.NoticeConnectionActive,
                    "usable credentials go straight to the school board without a login flash", checks);
                await WaitForNotice(() => live.Model.RefreshNoticesCommand.CanExecute(null));
                await OpenSchoolSettingsFromTools(window);
                await WaitForNotice(() => live.Model.NoticeConnectionOpen && !window.IsReadingOverlayAnimating);
                var server = Named<TextBox>(window, "NoticeServer");
                server.Text = "https://b.invalid";
                Named<TextBox>(window, "NoticeSchoolCode").Text = "OTHER";
                Named<TextBox>(window, "NoticeLoginCode").Text = "screen-b";
                Named<TextBox>(window, "NoticePin").Text = "1234";
                await WaitForLayout();
                Require(live.Model.HasAccessChange && live.Model.CurrentScreenLabel.Contains("original") &&
                    live.Model.AccessSummaryAddress == EntryReceiptFeed.Origin && live.Model.StartupActionLabel == "确认切换",
                    "editing B keeps the current A account and address separate", checks);
                await Snapshot(window, output, "06-switch-target.png");
                await Invoke(Named<Button>(window, "CloseNoticeConnection"));
                await WaitForNotice(() => !window.IsReadingOverlayAnimating);
                await OpenSchoolSettingsFromTools(window);
                await WaitForNotice(() => live.Model.NoticeConnectionOpen && !window.IsReadingOverlayAnimating);
                Require(server.Text == EntryReceiptFeed.Origin && live.Model.NoticeSchoolCode == "SYNTHETIC" &&
                    live.Model.NoticeLoginCode == "original" && live.Model.NoticePin == "" && !live.Model.HasAccessChange,
                    "cancel and reopen restores the saved A identity without a PIN", checks);
                server.Text = "https://b.invalid";
                await Invoke(Named<Button>(window, "RequestNoticeDisconnect"));
                Require(Named<TextBlock>(window, "DisconnectTarget").Text?.Contains("original") == true,
                    "the disconnect target is A even when the editor shows B", checks);
                await Invoke(Named<Button>(window, "ConfirmNoticeDisconnect"));
                await WaitForNotice(() => live.Model.StartupLoginOpen && !live.Model.NoticeConnectionActive);
                Require(!File.Exists(Path.Combine(liveProfile, "notice-screen.dpapi")) &&
                    live.Model.NoticeServer == EntryReceiptFeed.Origin &&
                    live.Model.NoticeLoginCode == "original" &&
                    string.IsNullOrEmpty(live.Model.NoticePin) &&
                    live.Model.StartupFeedback.Contains("已断开", StringComparison.Ordinal),
                    "disconnect in Auto mode clears credentials and immediately returns to the login page", checks);
                var disconnectedScroll = Named<ScrollViewer>(window, "StartupLoginScroll");
                Require(live.Model.HasStartupFeedback && NoVerticalOverflow(disconnectedScroll),
                    "at 1280x720 the disconnect advice banner still fits without vertical scrolling", checks);
                await Snapshot(window, output, "04-disconnected-login.png");
                Require(live.Model.ShowDetectedPreset && live.Model.NoticeSchoolCode == "SYNTHETIC",
                    "disconnect does not silently adopt another school's missing-code preset", checks);
                await Invoke(Named<Button>(window, "UseDetectedPresetButton"));
                Require(live.Model.NoticeServer == otherPreset.BackendUrl && live.Model.NoticeSchoolCode == "" &&
                    live.Model.NoticeLoginCode == "" && live.Model.NoticePin == "",
                    "switching schools after disconnect clears code, account and PIN", checks);
                window.Close();
                window = null;

                string revokedProfile = Path.Combine(output, "revoked-" + Guid.NewGuid().ToString("N"));
                new SchoolNoticeProfile(revokedProfile).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
                    new("token-original", "original", "school", "原试验屏")));
                using var revokedHttp = new HttpClient(new StartupRevokedFeed());
                var revoked = await OpenStartup(revokedProfile, 1280, 720,
                    new StartupSchoolContext(StartupLoginPolicy.Auto, presetReader: () => null),
                    new SchoolNoticeClient(revokedHttp));
                window = revoked.Window;
                await WaitForNotice(() => revoked.Model.StartupLoginOpen);
                Require(revoked.Model.StartupFeedback.Contains("绑定已失效", StringComparison.Ordinal) &&
                    new SchoolNoticeProfile(revokedProfile).Load()?.Session is null,
                    "a first-read binding rejection hands control back to the login page", checks);
                window.Close();
                window = null;

                var preview = new BoardViewModel(revokedProfile, null, null, TimeProvider.System,
                    entryPreview: true, startup: new StartupSchoolContext(StartupLoginPolicy.Auto));
                Require(!preview.StartupLoginOpen && preview.SyncLabel == "录入预览",
                    "entry preview bypasses the startup login gate", checks);
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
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
        return error is null ? 0 : 1;
    }

    private static bool NoVerticalOverflow(ScrollViewer scroll) =>
        scroll.Extent.Height <= scroll.Viewport.Height + 1;

    private static bool IsFullyInside(Control child, Control container)
    {
        if (child.TranslatePoint(new Point(0, 0), container) is not { } top) return false;
        return top.X >= -1 && top.Y >= -1 &&
            top.X + child.Bounds.Width <= container.Bounds.Width + 1 &&
            top.Y + child.Bounds.Height <= container.Bounds.Height + 1;
    }

    private static async Task<(MainWindow Window, BoardViewModel Model)> OpenStartup(string profile, int width,
        int height, StartupSchoolContext startup, SchoolNoticeClient? notices = null)
    {
        var model = new BoardViewModel(profile, notices, null, TimeProvider.System, startup: startup);
        var window = new MainWindow(BoardPresentation.Spread)
        {
            DataContext = model,
            Width = width,
            Height = height
        };
        nint handle = CloakBeforeShow(window);
        window.Show();
        await WaitForLayout();
        await FitCloakedClientArea(window, handle, new Size(width, height));
        await WaitForLayout();
        return (window, model);
    }

    private sealed class StartupRevokedFeed : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = JsonContent.Create(new { success = false, code = "SCREEN_TOKEN_INVALID" })
            });
    }
}
