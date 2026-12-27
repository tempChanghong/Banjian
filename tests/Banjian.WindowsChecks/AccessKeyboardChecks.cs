using System.Net;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed class AccessRetryFeed : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            int attempt = ++Requests;
            if (attempt == 1) await Release.Task.WaitAsync(token);
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = JsonContent.Create(new { success = false, code = "RATE_LIMITED" })
            };
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(2));
            return response;
        }
    }

    private static async Task CheckAccessKeyboard(MainWindow window, BoardViewModel model, AccessRetryFeed feed,
        string output, List<string> checks)
    {
        var login = window.GetVisualDescendants().OfType<StartupLoginView>().Single();
        var workspace = window.GetVisualDescendants().OfType<NoticeWorkspace>().Single();
        var docked = new Rect(0, 300, 820, 240);
        var floating = new Rect(240, 292, 460, 196);
        bool Clear(Control control, Rect area)
        {
            var at = control.TranslatePoint(default, window);
            if (control is TextBox && control.FindAncestorOfType<SchoolAccessFields>()?.FindAncestorOfType<ScrollViewer>() is { } scroll &&
                !IsFullyInside(control, scroll)) return false;
            return at != null && control.IsEffectivelyVisible && at.Value.Y >= 0 &&
                at.Value.Y + control.Bounds.Height <= area.Top + 1 && IsInViewport(window, control);
        }

        foreach (bool startup in new[] { true, false })
        {
            string prefix = startup ? "Startup" : "Notice";
            var submit = Named<Button>(window, startup ? "StartupConnectButton" : "ConnectNotices");
            var cancel = Named<Button>(window, startup ? "StartupEnterDemoButton" : "CloseNoticeConnection");
            var keyboard = Named<Button>(window, prefix + "ToggleKeyboard");
            void Avoid(Rect rect, bool dock)
            {
                if (startup) login.AvoidKeyboard(rect, dock, window.ClientSize);
                else workspace.AvoidKeyboard(rect, dock, window.ClientSize);
            }

            Avoid(docked, true);
            await WaitForLayout();
            if (startup)
            {
                await Invoke(submit);
                Require(feed.Requests == 0 && model.StartupFeedback.Contains("https://") &&
                    Clear(Named<TextBlock>(window, "StartupFeedbackText"), docked) && Clear(submit, docked),
                    "invalid address feedback and action remain clear of the keyboard without a request", checks);
            }
            foreach (var (name, value) in new[] { ("Server", "https://a.invalid"), ("SchoolCode", "AAA"),
                ("LoginCode", "room"), ("Pin", "1234") })
            {
                var input = Named<TextBox>(window, prefix + name);
                input.Focus();
                input.Text = value[..1];
                await WaitForLayout();
                Require(Clear(input, docked) && Clear(submit, docked) && Clear(cancel, docked),
                    $"{prefix}{name}: first character keeps the editor and actions above the keyboard", checks);
                input.Text = value;
            }
            Avoid(floating, false);
            await WaitForLayout();
            var pin = Named<TextBox>(window, prefix + "Pin");
            Require(Clear(pin, floating) && Clear(submit, floating) && Clear(cancel, floating),
                prefix + " stays clear of the floating keyboard", checks);
            await Snapshot(window, output, prefix + "-keyboard.png");
            Avoid(default, false);
            await WaitForLayout();
            window.TouchKeyboardToggle = _ => Task.FromResult(false);
            await Invoke(keyboard);
            var hint = Named<TextBlock>(window, prefix + "KeyboardHelp");
            Require(hint.IsEffectivelyVisible,
                prefix + " reports a failed keyboard request", checks);
            window.TouchKeyboardToggle = _ => Task.FromResult(true);
            await Invoke(keyboard);
            Require(!hint.IsEffectivelyVisible,
                prefix + " clears the keyboard hint after recovery", checks);
            await Invoke(submit);
            if (startup)
            {
                var cancelRequest = Named<Button>(window, "StartupCancelRequest");
                Require(model.StartupLoginBusy && !pin.IsEffectivelyEnabled && !submit.IsEffectivelyEnabled &&
                    cancelRequest.IsEffectivelyEnabled, "pending access locks the login target and keeps an exit", checks);
                await Invoke(cancelRequest);
                feed.Release.TrySetResult();
                await WaitForLayout();
                Require(!model.StartupLoginBusy && model.StartupLoginOpen && model.NoticePin == "" &&
                    model.StartupFeedback.Contains("已取消") && !model.StartupRetryLimited,
                    "cancel interrupts a pending request without entering demo or retaining the PIN", checks);
                pin.Text = "5678";
                await Invoke(submit);
            }
            await WaitForNotice(() => model.StartupRetryLimited && !model.StartupLoginBusy);
            Require(model.NoticeConnectionFeedback == "" && submit.Content?.ToString()?.Contains("秒后重试") == true &&
                !submit.IsEffectivelyEnabled, prefix + " has one live retry countdown", checks);
            await WaitForNotice(() => submit.IsEffectivelyEnabled && !model.StartupRetryLimited);
            Require(!submit.Content!.ToString()!.Contains("秒") && model.NoticeConnectionFeedback == "",
                prefix + " clears the limit and re-enables login", checks);
            if (startup)
            {
                await Invoke(cancel);
                await WaitForNotice(() => !model.StartupLoginOpen);
                await Snapshot(window, output, "Demo-board.png");
                await Invoke(Named<Button>(window, "BoardConnectSchool"));
                await WaitForNotice(() => model.NoticeConnectionOpen && !window.IsReadingOverlayAnimating);
            }
        }
        Require(feed.Requests == 3, "one request per connection attempt", checks);
    }
}
