using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed class DeadlineClock(DateOnly today) : TimeProvider
    {
        public TimeSpan Elapsed { get; set; }
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(today.ToDateTime(new TimeOnly(4, 0)), TimeSpan.Zero) + Elapsed;
    }

    private static int CheckEntryDeadlines(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure(() => new App { Profile = output }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        var windows = new List<MainWindow>();
        string? error = null;

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await CheckLocalDeadline();
                await CheckSchoolDeadlines();
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                foreach (var window in windows) window.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(
                    new { status = error is null ? "PASSED" : "FAILED", checks, error },
                    new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task CheckLocalDeadline()
        {
            var clock = new DeadlineClock(new DateOnly(2026, 11, 30));
            var preset = HomeworkQuickDeadlines.Defaults.Single(item => item.Label == "明早 7:30");
            string expected = HomeworkQuickDeadlines.FormatUtcIso(HomeworkQuickDeadlines.Resolve(preset, clock.GetUtcNow()));
            string expectedDisplay = HomeworkQuickDeadlines.FormatDisplay(expected);
            string profile = Path.Combine(output, "profile-local-" + Guid.NewGuid().ToString("N"));
            var board = new MainWindow(BoardPresentation.Spread)
            {
                DataContext = new BoardViewModel(profile, null, null, clock, entryPreview: true),
                Width = 1280,
                Height = 720
            };
            windows.Add(board);
            board.Show();
            await WaitForLayout();
            var model = (BoardViewModel)board.DataContext!;
            Require(model.AllCards.Count == 6, "The preview starts from the six-subject sample board", checks);

            await Invoke(Named<Button>(board, "OpenEntry"));
            if (!model.CanEditLiveDraft) await Invoke(SubjectButton(board, "数学"));
            Require(model.CanEditLiveDraft, "A local subject draft is editable before choosing a deadline", checks);
            await WaitForLayout();

            var editor = Named<TextBox>(board, "LiveAssignmentEditor");
            var bring = Named<TextBox>(board, "LiveBring");
            Require(!model.ShowLiveBodyLink && !model.ShowLiveBringDateLink && !model.ShowLiveDeadlineLink,
                "Opening an empty draft does not report an error", checks);
            bring.Text = "量角器";
            await WaitForLayout();
            Require(model.ShowLiveBodyLink && !model.CanPublishLive,
                "A bring-only draft first asks for the required body", checks);
            await Snapshot(board, output, "04-bring-only.png");
            await Invoke(Named<Button>(board, "LiveGoToBody"));
            await WaitForLayout();
            Require(editor.IsFocused && VisibleInForm(editor), "The body action reveals and focuses the required field", checks);
            editor.Text = "   ";
            await WaitForLayout();
            Require(model.ShowLiveBodyLink, "Spaces cannot satisfy the body requirement", checks);
            editor.Text = "完成第 6 题";
            await WaitForLayout();
            await Invoke(Named<Button>(board, "LiveGoToBringDate"));
            var carry = Named<TextBox>(board, "LiveBringDate");
            Require(carry.IsFocused && VisibleInForm(carry), "The next action goes to the carry date", checks);
            bring.Text = "";
            await WaitForLayout();
            Require(!model.ShowLiveBringDateLink && !carry.IsEffectivelyVisible, "Clearing bring items collapses the date", checks);

            bool VisibleInForm(Control field)
            {
                var form = Named<ScrollViewer>(board, "LiveFormScroll");
                return field.TranslatePoint(default, form) is { } point && point.Y >= -1 &&
                    point.Y + field.Bounds.Height <= form.Viewport.Height + 1;
            }

            var presets = board.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible &&
                    AutomationProperties.GetAutomationId(button) == "LiveQuickDeadline").ToArray();
            Require(presets.Length == HomeworkQuickDeadlines.Defaults.Length &&
                    presets.Any(button => (button.Content as string) == "明早 7:30") &&
                    presets.All(button => button.Bounds.Height >= 44 && button.Bounds.Width >= 44),
                "Every quick deadline is a visible 44-DIP touch target", checks);

            await Invoke(presets.Single(button => (button.Content as string) == "明早 7:30"));
            await WaitForLayout();
            var badge = Named<Border>(board, "LiveDeadlineBadge");
            Require(model.DueAtText == expected && model.HasLiveDueAt && model.LiveDueAtDisplay == expectedDisplay &&
                    badge.IsEffectivelyVisible && badge.Bounds.Height >= 44 &&
                    board.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                        label.Text == $"截止 · {expectedDisplay}"),
                "A quick preset fills the selected deadline and shows the readable badge", checks);
            await Snapshot(board, output, "01-local-quick-deadline.png");

            await Invoke(Named<Button>(board, "LiveClearDeadline"));
            await WaitForLayout();
            Require(model.DueAtText.Length == 0 && !model.HasLiveDueAt && !DeadlineBadgeVisible(board),
                "Clearing the deadline removes both the stored value and the badge", checks);

            var customButton = Named<Button>(board, "LiveCustomDeadline");
            await Invoke(customButton);
            await WaitForLayout();
            var flyoutContent = ((Flyout)customButton.Flyout!).Content as Visual
                ?? throw new InvalidOperationException("Missing custom deadline flyout content.");
            var timeChip = flyoutContent.GetVisualDescendants().OfType<Button>()
                .Single(button => (button.Tag as string) == "21:30");
            await Invoke(timeChip);
            await Invoke(flyoutContent.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == "LiveApplyCustomDeadline"));
            await WaitForLayout();
            Require(model.HasLiveDueAt && model.LiveDueAtDisplay.EndsWith("21:30", StringComparison.Ordinal) &&
                    DeadlineBadgeVisible(board),
                "The custom deadline flyout applies a selected date and time chip", checks);

            var calendar = flyoutContent.GetVisualDescendants().OfType<Calendar>().Single();
            Button Step(string action) => flyoutContent.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "Live" + action);
            foreach (var (start, action, minutes) in new[]
            {
                (new DateTime(2028, 2, 28, 18, 55, 0), "DeadlineMinuteUp", 5),
                (new DateTime(2028, 2, 28, 23, 55, 0), "DeadlineMinuteUp", 5),
                (new DateTime(2028, 3, 1, 0, 0, 0), "DeadlineMinuteDown", -5),
                (new DateTime(2027, 12, 31, 23, 30, 0), "DeadlineHourUp", 60),
                (new DateTime(2027, 1, 1, 0, 30, 0), "DeadlineHourDown", -60),
            })
            {
                model.SetCustomDueAt(DateOnly.FromDateTime(start), start.Hour, start.Minute);
                await Invoke(customButton);
                await Invoke(Step(action));
                var end = start.AddMinutes(minutes);
                var apply = Step("ApplyCustomDeadline");
                Require(calendar.SelectedDate == end.Date && calendar.DisplayDate.Date == end.Date &&
                        apply.Content is string preview && preview.Contains($"{end:yyyy年M月d日 HH:mm}"),
                    $"{start:yyyy-MM-dd HH:mm} {action} updates the calendar and preview together", checks);
                if (start.Hour == 23 && minutes == 5)
                {
                    var panel = calendar.GetVisualAncestors().OfType<FlyoutPresenter>().Single();
                    var scale = TopLevel.GetTopLevel(panel)!.RenderScaling;
                    using var popup = new RenderTargetBitmap(PixelSize.FromSize(panel.Bounds.Size, scale), new Vector(96 * scale, 96 * scale));
                    popup.Render(panel);
                    popup.Save(Path.Combine(output, "05-leap-day.png"), new PngBitmapEncoderOptions());
                }
                await Invoke(apply);
                Require(model.DueAtText == HomeworkQuickDeadlines.FormatUtcIso(new DateTimeOffset(end, HomeworkQuickDeadlines.SchoolOffset)),
                    "The adjusted school time is applied exactly", checks);
            }

            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            var mathCard = CardButtons(board).Single(button => ((BoardCard)button.CommandParameter!).SubjectId == "math");
            await Invoke(mathCard);
            await WaitForNotice(() => model.IsEditingBoardCard && model.CanEditLiveDraft);
            await Invoke(board.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                AutomationProperties.GetAutomationId(button) == "LiveQuickDeadline" &&
                (button.Content as string) == "明早 7:30"));
            await WaitForNotice(() => model.CanPublishLive && model.LiveDueAtDisplay == expectedDisplay);
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.EntryOpen && !model.IsEditingBoardCard);
            Require(model.AllCards.Single(card => card.SubjectId == "math").Deadline == expectedDisplay,
                "Saving a local card edit writes the chosen deadline back to the board", checks);
            await Snapshot(board, output, "02-local-card-deadline.png");
            board.Close();

            var reopened = new MainWindow(BoardPresentation.Spread)
            {
                DataContext = new BoardViewModel(profile, null, null, clock, entryPreview: true),
                Width = 1280,
                Height = 720
            };
            windows.Add(reopened);
            CloakBeforeShow(reopened);
            reopened.Show();
            await WaitForLayout();
            var reopenedModel = (BoardViewModel)reopened.DataContext!;
            Require(reopenedModel.AllCards.Single(card => card.SubjectId == "math").Deadline == expectedDisplay,
                "The local card deadline survives closing and reopening the board", checks);
            await Invoke(CardButtons(reopened).Single(button => ((BoardCard)button.CommandParameter!).SubjectId == "math"));
            await WaitForNotice(() => reopenedModel.IsEditingBoardCard && reopenedModel.CanEditLiveDraft);
            reopenedModel.BringText = "实验手册";
            reopenedModel.BringDateText = "2028-02-29";
            reopenedModel.SetCustomDueAt(new DateOnly(2028, 2, 29), 7, 30);
            string leapDeadline = reopenedModel.DueAtText;
            await WaitForNotice(() => reopenedModel.CanPublishLive);
            await Invoke(Named<Button>(reopened, "LivePublish"));
            await WaitForNotice(() => !reopenedModel.EntryOpen);
            await Invoke(CardButtons(reopened).Single(button => ((BoardCard)button.CommandParameter!).SubjectId == "math"));
            await WaitForNotice(() => reopenedModel.IsEditingBoardCard);
            Require(reopenedModel.DueAtText == leapDeadline && reopenedModel.BringDateText == "2028-02-29" &&
                    !reopenedModel.CanPublishLive,
                "Re-editing a saved assignment keeps the exact deadline and carry date across years and leap days", checks);
            reopened.Close();
        }

        async Task CheckSchoolDeadlines()
        {
            var clock = new DeadlineClock(new DateOnly(2026, 11, 30));
            using var feed = new DeadlineFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            string profile = Path.Combine(output, "profile-school-" + Guid.NewGuid().ToString("N"));
            new SchoolNoticeProfile(profile).Save(new(DeadlineFeed.Origin, "SYNTHETIC", "original",
                new("token-original", "original", "school", "原试验屏")));
            var (board, model) = await Open(profile, 1280, 720, BoardPresentation.Spread,
                new SchoolNoticeClient(http), schoolClock: clock);
            windows.Add(board);
            await WaitForNotice(() => model.LiveSubjects.Count == 2 && model.AllCards.Count == 2);

            string quickExpected = HomeworkQuickDeadlines.FormatUtcIso(
                new DateTimeOffset(2026, 12, 1, 8, 0, 0, HomeworkQuickDeadlines.SchoolOffset));
            await Invoke(Named<Button>(board, "OpenEntry"));
            if (!model.CanEditLiveDraft) await Invoke(SubjectButton(board, "数学"));
            Named<TextBox>(board, "LiveAssignmentEditor").Text = "使用学校快捷截止时间的数学作业";
            await WaitForLayout();
            var custom = board.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible &&
                AutomationProperties.GetAutomationId(button) == "LiveQuickDeadline").ToArray();
            Require(custom.Length == 1 && (custom[0].Content as string) == "明早八点" && custom[0].Bounds.Height >= 44,
                "The school-defined quick deadline replaces the defaults and stays touch sized", checks);
            await Invoke(custom[0]);
            await WaitForNotice(() => model.CanPublishLive);
            Require(model.DueAtText == quickExpected && model.LiveDueAtDisplay == "12 月 1 日 08:00" &&
                    DeadlineBadgeVisible(board) && (board.GetVisualDescendants().OfType<Button>().Any(button =>
                        button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "LiveClearDeadline")),
                "The custom quick deadline resolves tomorrow at 08:00 and reveals clear", checks);
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.HasLiveJob && !model.EntryOpen);
            Require(feed.Posts is [var post] && post.HasDueAt && post.DueAt == quickExpected,
                "Publishing sends the exact UTC ISO dueAt derived from the school quick deadline", checks);

            await WaitForNotice(() => model.AllCards.Any(card => card.SubjectId == "pub-due-a"));
            var dueCard = board.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.Command == model.OpenCardCommand && button.CommandParameter is BoardCard { SubjectId: "pub-due-a" });
            await Invoke(dueCard);
            await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
            Require(model.HasLiveDueAt && model.DueAtText.Length > 0,
                "A school card with a deadline opens its existing dueAt", checks);
            await Invoke(board.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                AutomationProperties.GetAutomationId(button) == "LiveQuickDeadline"));
            await WaitForNotice(() => model.CanPublishLive && model.LiveDueAtDisplay == "12 月 1 日 08:00");
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.SchoolEditLoading && !model.EntryOpen, timeoutSeconds: 18);
            Require(feed.Patches is [var duePatch] && duePatch.PublicationId == "pub-due-a" && duePatch.HasDueAt &&
                    duePatch.DueAt == quickExpected,
                "Editing only the deadline enables save and PATCHes the new dueAt", checks);

            await WaitForNotice(() => model.AllCards.Any(card => card.SubjectId == "pub-due-b"));
            var clearCard = board.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.Command == model.OpenCardCommand && button.CommandParameter is BoardCard { SubjectId: "pub-due-b" });
            await Invoke(clearCard);
            await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft && model.HasLiveDueAt);
            await Invoke(Named<Button>(board, "LiveClearDeadline"));
            await WaitForNotice(() => !model.HasLiveDueAt && model.CanPublishLive);
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.SchoolEditLoading && !model.EntryOpen, timeoutSeconds: 18);
            Require(feed.Patches is [_, var clearPatch] && clearPatch.PublicationId == "pub-due-b" &&
                    clearPatch.HasDueAt && clearPatch.DueAt is null,
                "Clearing a school card deadline PATCHes an explicit null dueAt", checks);

            await WaitForNotice(() => model.OpenEntryCommand.CanExecute(null));
            await Invoke(Named<Button>(board, "OpenEntry"));
            if (!model.CanEditLiveDraft) await Invoke(SubjectButton(board, "数学"));
            Named<TextBox>(board, "LiveAssignmentEditor").Text = "提交时间早于当前的数学作业";
            var today = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(HomeworkQuickDeadlines.SchoolOffset).DateTime);
            model.SetCustomDueAt(today, 12, 1);
            await WaitForLayout();
            Require(Named<Button>(board, "LivePublish").IsEffectivelyEnabled, "A future deadline initially allows saving", checks);
            clock.Elapsed = TimeSpan.FromMinutes(3);
            model.RefreshSchoolDate();
            await WaitForLayout();
            Require(!Named<Button>(board, "LivePublish").IsEffectivelyEnabled && Named<Button>(board, "LiveGoToDeadline").IsEffectivelyVisible,
                "An elapsed deadline disables saving and exposes the fix without another keystroke", checks);
            model.SetCustomDueAt(today.AddDays(-1), 8, 0);
            await WaitForLayout();
            var hint = Named<TextBlock>(board, "LiveDeadlineHint");
            Require(model.HasLiveDueAtWarning && model.LiveDueAtWarning.Contains("不能早于当前时间", StringComparison.Ordinal) &&
                    hint.IsEffectivelyVisible && hint.Text == model.LiveDueAtWarning &&
                    !model.CanPublishLive && !Named<Button>(board, "LivePublish").IsEffectivelyEnabled,
                "A new school entry with yesterday's deadline warns and cannot be published", checks);
            await Invoke(Named<Button>(board, "LiveGoToDeadline"));
            Require(Named<Button>(board, "LiveCustomDeadline").IsFocused, "A past deadline links to its picker", checks);
            await Snapshot(board, output, "03-school-past-deadline.png");
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            model.NextBoardDateCommand.Execute(null);
            await WaitForNotice(() => model.LiveEntryDateText.Contains("12 月 1 日"));
            await Invoke(Named<Button>(board, "OpenEntry"));
            if (!model.CanEditLiveDraft) await Invoke(SubjectButton(board, "数学"));
            var otherDay = Named<Button>(board, "LiveQuickDeadline");
            Require(otherDay.Content as string == "明早八点 · 12月1日", "A different board date exposes the actual preset date before selection", checks);
            await Invoke(otherDay);
            Require(model.DueAtText == quickExpected, "A preset remains relative to the school clock, not the viewed date", checks);
            board.Close();
        }

        static bool DeadlineBadgeVisible(Window window) => window.GetVisualDescendants().OfType<Border>()
            .Any(border => border.IsEffectivelyVisible &&
                AutomationProperties.GetAutomationId(border) == "LiveDeadlineBadge");
    }

    private sealed record DeadlinePost(string RequestId, string SubjectId, string Body, bool HasDueAt, string? DueAt);
    private sealed record DeadlinePatch(string PublicationId, bool HasDueAt, string? DueAt);

    private sealed class DeadlineFeed : HttpMessageHandler
    {
        internal const string Origin = "https://127.0.0.1/";
        private const string Today = "2026-11-30";
        private static readonly DateTimeOffset PublishedAt = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);
        private static readonly DateTimeOffset GeneratedAt = new(2026, 11, 30, 4, 0, 0, TimeSpan.Zero);
        private readonly List<DeadlinePost> _posts = [];
        private readonly List<DeadlinePatch> _patches = [];
        internal DeadlinePost[] Posts => [.. _posts];
        internal DeadlinePatch[] Patches => [.. _patches];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string screen = "/api/v2/classroom-screens/";
            var uri = request.RequestUri!;
            string path = uri.AbsolutePath;
            string binding = request.Headers.TryGetValues("X-Classworks-Screen-Token", out var headers)
                ? headers.Single()["token-".Length..] : "original";

            if (path == screen + "session") return Success(SessionData(binding));
            if (path == "/api/v2/catalog/subjects")
                return Success(new[] { new { id = "math", name = "数学" }, new { id = "chinese", name = "语文" } });
            if (path == screen + "feed") return Success(FeedData(uri));
            if (path == screen + "publications" && request.Method == HttpMethod.Post)
            {
                using var body = await request.Content!.ReadFromJsonAsync<JsonDocument>(cancellationToken);
                JsonElement root = body!.RootElement;
                bool hasDueAt = root.TryGetProperty("dueAt", out var dueAtValue);
                _posts.Add(new(root.GetProperty("clientRequestId").GetString()!,
                    root.GetProperty("subjectId").GetString()!, root.GetProperty("content").GetString()!,
                    hasDueAt, hasDueAt && dueAtValue.ValueKind == JsonValueKind.String ? dueAtValue.GetString() : null));
                return Success(new
                {
                    creationRequestId = root.GetProperty("clientRequestId").GetString(),
                    creationScreenBindingId = binding
                });
            }
            if (path.StartsWith(screen + "publications/", StringComparison.Ordinal))
            {
                string id = path[(screen + "publications/").Length..];
                if (request.Method == HttpMethod.Patch)
                {
                    using var body = await request.Content!.ReadFromJsonAsync<JsonDocument>(cancellationToken);
                    JsonElement root = body!.RootElement;
                    bool hasDueAt = root.TryGetProperty("dueAt", out var dueAtValue);
                    _patches.Add(new(id, hasDueAt,
                        hasDueAt && dueAtValue.ValueKind == JsonValueKind.String ? dueAtValue.GetString() : null));
                    return Success(new
                    {
                        clientRequestId = root.GetProperty("clientRequestId").GetString(),
                        originalPublicationId = id,
                        publicationId = id,
                        baseRevision = 2,
                        acceptedRevision = 3,
                        bindingId = binding,
                        schoolId = "school",
                        termId = "term",
                        administrativeClassId = "room",
                        boardDate = Today,
                        subjectId = root.GetProperty("subjectId").GetString(),
                        targetWorkspaceId = "room"
                    });
                }
                return Success(PublicationData(id));
            }
            throw new InvalidOperationException($"Unexpected deadline fixture request: {request.Method} {path}");
        }

        private static object SessionData(string binding) => new
        {
            publicationReceiptLookup = true,
            publicationTerminalRejection = true,
            publicationEditReceiptLookup = true,
            homeworkSettings = new
            {
                quickDeadlines = new[] { new { label = "明早八点", time = "08:00", dayOffset = 1 } }
            },
            binding = new
            {
                schoolId = "school",
                id = binding,
                administrativeClassId = "room",
                administrativeClass = new { termId = "term", name = "试验班" },
                credentialVersion = 1
            },
            workspaces = new[]
            {
                new
                {
                    termId = "term", id = "room", name = "试验班", type = "ADMIN_CLASS",
                    subjectRules = new[]
                    {
                        new { deliveryMode = "ADMIN_CLASS", subjectId = "math" },
                        new { deliveryMode = "ADMIN_CLASS", subjectId = "chinese" }
                    }
                }
            }
        };

        private static object FeedData(Uri uri)
        {
            string? date = System.Web.HttpUtility.ParseQueryString(uri.Query)["boardDate"];
            object[] items = date == Today
                ? [Assignment("pub-due-a", "math", "数学", "带截止时间的数学作业", "2026-12-05T10:00:00Z"),
                    Assignment("pub-due-b", "chinese", "语文", "待清除截止时间的语文作业", "2026-12-06T10:00:00Z")]
                : [];
            return new
            {
                boardDate = date, generatedAt = GeneratedAt, workspaceIds = new[] { "room" },
                nextAfterId = (string?)null, items
            };
        }

        private static object PublicationData(string id)
        {
            bool chinese = id == "pub-due-b";
            return new
            {
                id,
                revision = 2,
                boardDate = Today,
                type = "ASSIGNMENT",
                status = "PUBLISHED",
                subjectId = chinese ? "chinese" : "math",
                subject = new { id = chinese ? "chinese" : "math", name = chinese ? "语文" : "数学" },
                title = "",
                content = chinese ? "待清除截止时间的语文作业" : "带截止时间的数学作业",
                contentJson = new { },
                publishAt = PublishedAt,
                updatedAt = PublishedAt,
                dueAt = chinese ? "2026-12-06T10:00:00Z" : "2026-12-05T10:00:00Z",
                targets = new[] { new { workspaceId = "room", workspace = new { type = "ADMIN_CLASS", name = "试验班" } } }
            };
        }

        private static object Assignment(string id, string subjectId, string subjectName, string content, string? dueAt) => new
        {
            id,
            revision = 2,
            boardDate = Today,
            type = "ASSIGNMENT",
            status = "PUBLISHED",
            subjectId,
            subject = new { id = subjectId, name = subjectName },
            title = "",
            content,
            contentJson = new { },
            publishAt = PublishedAt,
            dueAt,
            targets = new[] { new { workspaceId = "room", workspace = new { type = "ADMIN_CLASS", name = "试验班" } } }
        };

        private static HttpResponseMessage Success(object data) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data }) };
    }
}
