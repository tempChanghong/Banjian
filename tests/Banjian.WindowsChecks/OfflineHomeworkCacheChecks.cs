using Banjian;
using Banjian.Core;

internal static partial class DesktopChecks
{
    private sealed class ContinuityClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2030, 11, 30, 8, 20, 0, TimeSpan.Zero);
        public int Seconds { get; set; }
        public override long GetTimestamp() => Seconds * TimestampFrequency;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task CheckNoticeDelivery(string output, SavedNoticeScreen login, List<string> checks)
    {
        var folder = Path.Combine(output, "notice-delivery-" + Guid.NewGuid().ToString("N"));
        new SchoolNoticeProfile(folder).Save(login);
        var clock = new ContinuityClock();
        using var feed = new EntryReceiptFeed();
        using var http = new HttpClient(feed, disposeHandler: false);
        var model = new BoardViewModel(folder, new SchoolNoticeClient(http), null, clock,
            startup: new StartupSchoolContext(StartupLoginPolicy.Auto, () => null));
        int revision = 1;
        bool enabled = false;
        feed.BoardResponse = date => new
        {
            boardDate = date, generatedAt = clock.Now, workspaceIds = new[] { "room" }, nextAfterId = (string?)null,
            banjianNoticeDelivery = enabled,
            items = new[] { "first", "second" }.Select(id => new
            {
                id, revision, status = "PUBLISHED", type = "NOTICE", title = id, content = "测试通知", priority = "NORMAL",
                publishAt = clock.Now.AddMinutes(-1), targets = new[] { new { workspaceId = "room", workspace = new { name = "班级" } } }
            })
        };
        model.StartNotices();
        await WaitForNotice(() => model.Notices.Count == 2);
        await model.SendNoticeDeliveriesAsync();
        Require(feed.Deliveries.Count == 0, "A server without the delivery capability receives no reports", checks);
        async Task Refresh()
        {
            revision++;
            model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => model.Notices.FirstOrDefault()?.Revision == revision);
        }
        enabled = true;
        await Refresh();
        await model.SendNoticeDeliveriesAsync();
        Require(feed.Deliveries is [var received] && received.Length == 2 && received.All(item => !item.Displayed),
            "Receiving the board alone reports neither display nor confirmation", checks);
        var visible = model.Notices.Single(n => n.Id == "second");
        model.VisibleNoticeReader = () => [visible];
        await model.SendNoticeDeliveriesAsync();
        await model.SendNoticeDeliveriesAsync();
        Require(feed.Deliveries.Count == 2 && feed.Deliveries.Last() is [{ PublicationId: "second", Displayed: true }],
            "Only the visible notice advances to displayed, once per version", checks);
        feed.DropDelivery = true;
        await Refresh();
        await model.SendNoticeDeliveriesAsync();
        await model.SendNoticeDeliveriesAsync();
        Require(feed.Deliveries.Count == 3 && feed.Deliveries.Last().All(item => item.Revision == revision && !item.Displayed) &&
            !model.HasNoticeStatus, "A lost receipt cannot stall reading, repeat each tick or transfer display to a new version", checks);
        feed.DropDelivery = false;
        feed.Offline = true;
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => model.HasNoticeStatus);
        feed.Offline = false;
        await model.SendNoticeDeliveriesAsync();
        Require(feed.Deliveries.Count == 3, "Cached notices cannot generate a delivery during a failed read", checks);
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => !model.HasNoticeStatus);
        await model.SendNoticeDeliveriesAsync();
        Require(feed.Deliveries.Count == 4, "Fresh verified feed retries lost delivery without replaying homework", checks);
        feed.RevokeDelivery = true;
        await Refresh();
        await model.SendNoticeDeliveriesAsync();
        await model.SendNoticeDeliveriesAsync();
        Require(feed.Deliveries.Count == 5 && model.Notices.Count == 0 && model.NoticeStatus.Contains("绑定已失效"),
            "A canonical revocation during delivery stops reporting and removes the live notices", checks);
        model.StopNotices();
    }

    private static async Task CheckOfflineSchoolEdits(string output, SavedNoticeScreen login, List<string> checks)
    {
        string folder = Path.Combine(output, "offline-edit-" + Guid.NewGuid().ToString("N"));
        new SchoolNoticeProfile(folder).Save(login);
        using var feed = new EntryReceiptFeed { EditBaseline = EditFixtureBaseline.WithPreparation };
        using var http = new HttpClient(feed, disposeHandler: false);
        var clock = new ContinuityClock();
        BoardViewModel Start()
        {
            var view = new BoardViewModel(folder, new SchoolNoticeClient(http), null, clock,
                startup: new StartupSchoolContext(StartupLoginPolicy.Auto, () => null));
            view.StartNotices();
            return view;
        }

        var model = Start();
        await WaitForNotice(() => model.AllCards is [var row] && model.CanEditBoardCard(row));
        feed.Offline = true;
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => model.HasNoticeStatus);
        model.OpenCardCommand.Execute(model.AllCards.Single());
        Require(model.CanEditLiveDraft && !model.SchoolEditLoading && model.EditorText == "写出第 6 题的过程。" &&
            model.OptionalText == "第 9 题" && model.BringText == "直尺" && model.BringDateText == feed.LastFeedDate &&
            !model.ShowDeleteHomework && !model.CanPublishLive, "An offline first edit starts from the board without network rights", checks);
        model.BringText = "圆规";
        model.BringDateText = "2030-12-01";
        model.DisplayLocalCommand.Execute(null);
        Require(model.AllCards.Single().Bring == "圆规" && model.Preparations?.Original == "圆规" &&
            model.PreparationDetail?.PreparationRows is [{ CarryingDay: "12月1日", Items: "圆规", Source: "仅本机修改" }],
            "Changing materials and day replaces the original reminder on the same board", checks);
        feed.Offline = false;
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => !model.HasNoticeStatus);
        Require(model.PreparationCount == 1 && model.Preparations?.Original == "圆规" && feed.EditPatches == 0,
            "An equal school revision cannot restore the stale reminder", checks);
        feed.BoardResponse = date => new
        {
            boardDate = date, generatedAt = clock.Now, workspaceIds = new[] { "room", "group" },
            nextAfterId = (string?)null, includesPreparations = true,
            items = new[] { feed.EditPublication(EditFixtureBaseline.WithPreparation, "2030-11-30"),
                new
                {
                    id = "another", revision = 1, status = "PUBLISHED", type = "ASSIGNMENT", boardDate = "2030-11-30",
                    content = "同科走班", subject = new { id = "math", name = "数学" }, publishAt = clock.Now,
                    contentJson = new { preparation = new { text = "三角尺", date = "2030-11-30" } },
                    targets = new[] { new { workspaceId = "group", workspace = new { type = "COURSE_GROUP", name = "走班" } } }
                } }
        };
        model.PreviousBoardDateCommand.Execute(null);
        await WaitForNotice(() => model.PreparationCount == 2);
        Require(model.AllCards.Count == 0 && model.PreparationDetail?.PreparationRows is
            [{ Items: "三角尺", Groups: "走班" }, { Items: "圆规", CarryingDay: "12月1日" }],
            "Cross-day reminders follow the exact displayed revision without replacing another class or adding cards", checks);
        feed.BoardResponse = null;
        model.TodayBoardDateCommand.Execute(null);
        await WaitForNotice(() => !model.HasNoticeStatus && model.Preparations?.Original == "圆规");
        feed.Offline = true;
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => model.HasNoticeStatus);
        model.OpenCardCommand.Execute(model.AllCards.Single());
        model.BringText = "";
        model.DisplayLocalCommand.Execute(null);
        Require(model.AllCards.Single().Bring == "" && model.PreparationCount == 0,
            "Explicitly clearing materials removes the earlier reminder", checks);
        model.OpenCardCommand.Execute(model.AllCards.Single());
        model.BringText = "直尺";
        model.BringDateText = feed.LastFeedDate!;
        model.DisplayLocalCommand.Execute(null);
        Require(model.Preparations?.Original == "直尺" && model.PreparationDetail?.PreparationRows is [{ Source: "学校" }],
            "Returning to the original restores the school source", checks);
        model.StopNotices();
        model = Start();
        model.OpenBoardEditsCommand.Execute(null);
        model.EditExistingCommand.Execute(model.EditOptions.Single());
        Require(model.CanEditLiveDraft && !model.SchoolEditLoading && model.CanReloadSchoolEditVersion &&
            model.BringDateText == feed.LastFeedDate, "A cold offline start can edit a scoped cached assignment", checks);
        model.EditorText = "本机改成第七题";
        model.BringText = "量角器";
        Require(!model.CanPublishLive && model.PreferLocalDisplay && model.DisplayLocalCommand.CanExecute(null),
            "The offline editor offers a local change only", checks);
        model.DisplayLocalCommand.Execute(null);
        Require(model.AllCards is [{ Body: "本机改成第七题", Group: "仅本机修改" }] && feed.EditPatches == 0,
            "An explicit local edit replaces just the displayed copy without posting", checks);
        model.OpenCardCommand.Execute(model.AllCards.Single());
        model.EditorText = "尚未展示的修改";
        model.BringText = "尚未展示的物品";
        model.CloseEntryCommand.Execute(null);
        model.StopNotices();
        model = Start();
        Require(model.AllCards.Single().Body == "本机改成第七题" && model.HasSchoolEditEntries &&
            model.Preparations?.Original == "量角器" && model.PreparationCount == 1,
            "A later draft stays separate from the explicitly displayed edit after restart", checks);
        model.OpenSchoolEditEntryCommand.Execute(model.SchoolEditEntries.Single());
        Require(model.CanEditLiveDraft && model.EditorText == "尚未展示的修改" && !model.SchoolEditLoading,
            "An unsent school draft reopens immediately offline", checks);
        feed.Offline = false;
        model.ReloadSchoolEditVersionCommand.Execute(null);
        await WaitForNotice(() => !model.SchoolEditLoading);
        Require(model.CanPublishLive && model.EditorText == "尚未展示的修改" && feed.EditPatches == 0 &&
            feed.Attempts.Length == 0, "Verifying a matching original unlocks explicit save without automatic submission", checks);
        feed.Offline = true;
        model.PublishLiveCommand.Execute(null);
        await WaitForNotice(() => !model.SchoolEditLoading);
        Require(model.PreferLocalDisplay && !model.ShowSchoolEditRecovery && !model.CanPublishLive,
            "Losing the connection before a write allows local editing without a fictitious receipt", checks);
        feed.Offline = false;
        feed.RemoteEdit = true;
        model.ReloadSchoolEditVersionCommand.Execute(null);
        await WaitForNotice(() => !model.SchoolEditLoading);
        Require(model.ShowSchoolEditReview && !model.CanPublishLive && !model.CanReloadSchoolEditVersion &&
            model.SchoolEditReviewFields.Any(field => field.NeedsChoice && field.DraftText == "尚未展示的修改" &&
                field.SchoolText == "学校改为第八题") && feed.EditPatches == 0,
            "A concurrent school edit requires a field choice before either version may be submitted", checks);
        model.CloseEntryCommand.Execute(null);
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => model.AllCards.SingleOrDefault()?.SchoolRevision == 2);
        Require(model.AllCards.Single().Body == "学校改为第八题" && model.HasSchoolEditEntries && feed.EditPatches == 0 &&
            model.PreparationCount == 1 && model.Preparations?.Original == "直尺",
            "A newer school revision replaces the local display without losing or publishing the draft", checks);
        model.StopNotices();
    }

    private static async Task CheckGatewayQuarantine(string output, SavedNoticeScreen login, List<string> checks)
    {
        string folder = Path.Combine(output, "gateway-" + Guid.NewGuid().ToString("N"));
        new SchoolNoticeProfile(folder).Save(login);
        using var feed = new EntryReceiptFeed { EditBaseline = EditFixtureBaseline.WithPreparation };
        using var http = new HttpClient(feed, disposeHandler: false);
        var clock = new ContinuityClock();
        BoardViewModel Open() => new(folder, new SchoolNoticeClient(http), null, clock,
            startup: new StartupSchoolContext(StartupLoginPolicy.Auto, () => null));
        var model = Open();
        model.StartNotices();
        await WaitForNotice(() => model.AllCards.Count == 1 && model.LiveSubjects.Count == 2);
        model.PreviousBoardDateCommand.Execute(null);
        await WaitForNotice(() => model.AllCards.Count == 1 && !model.HasNoticeStatus);
        model.TodayBoardDateCommand.Execute(null);
        await WaitForNotice(() => model.AllCards.Count == 1 && !model.HasNoticeStatus);
        foreach (var status in new[] { System.Net.HttpStatusCode.Forbidden, System.Net.HttpStatusCode.Unauthorized,
            System.Net.HttpStatusCode.Conflict })
        {
            feed.GatewayError = true;
            feed.FeedStatus = status;
            model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => model.HasNoticeStatus && !model.HasBoardForSelectedDate);
            Require(!model.ShowPreparations && model.AllCards.Count == 0 && !model.ShowBoardEditAction,
                $"A gateway {(int)status} hides school cards, editing and reminders", checks);
            model.StopNotices();
            model = Open();
            Require(!model.HasBoardForSelectedDate && model.AllCards.Count == 0,
                "An unverified board stays hidden across a cold restart", checks);
            feed.FeedStatus = System.Net.HttpStatusCode.ServiceUnavailable;
            model.StartNotices();
            await WaitForNotice(() => model.HasNoticeStatus);
            model.OpenEntryCommand.Execute(null);
            model.SelectLiveSubjectCommand.Execute(model.LiveSubjects.Single(s => s.Name == "数学"));
            model.EditorText = "本机草稿";
            Require(model.CanEditLiveDraft && model.DisplayLocalCommand.CanExecute(null) && !model.CanPublishLive &&
                !model.ReviewLocalCommand.CanExecute(null) && feed.Attempts.Length == 0,
                "Session alone cannot release the archive or submit a draft, but local entry remains available", checks);
            model.CloseEntryCommand.Execute(null);
            feed.FeedStatus = System.Net.HttpStatusCode.OK;
            feed.Capability = EntryCapabilityReply.Offline;
            model.StopNotices();
            model = Open();
            model.StartNotices();
            await WaitForNotice(() => model.HasNoticeStatus);
            Require(model.AllCards.Count == 0, "A reachable feed cannot release the archive without session verification", checks);
            feed.Capability = EntryCapabilityReply.Enabled;
            feed.BoardResponse = date => new
            {
                boardDate = date, generatedAt = clock.Now, workspaceIds = new[] { "room", "unexpected" },
                nextAfterId = (string?)null, items = new[] { feed.EditPublication(EditFixtureBaseline.WithPreparation, date) }
            };
            int reads = feed.FeedReads;
            model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => feed.FeedReads > reads && model.RefreshNoticesCommand.CanExecute(null));
            Require(model.AllCards.Count == 0 && model.HasNoticeStatus,
                "A wider feed than the verified session cannot release a hidden board", checks);
            feed.BoardResponse = null;
            model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => !model.HasNoticeStatus && model.AllCards.Count == 1);
            feed.Offline = true;
            model.PreviousBoardDateCommand.Execute(null);
            await WaitForNotice(() => model.HasNoticeStatus);
            Require(model.AllCards.Count == 1 && model.HasBoardForSelectedDate && feed.Attempts.Length == 0,
                "Reverification restores the other cached date without sending or downloading it again", checks);
            feed.Offline = false;
            model.TodayBoardDateCommand.Execute(null);
            await WaitForNotice(() => !model.HasNoticeStatus && model.AllCards.Count == 1);
        }
        model.StopNotices();
    }

    private static async Task CheckHomeworkContinuity(string output, SavedNoticeScreen login, List<string> checks)
    {
        string profile = Path.Combine(output, "continuity-" + Guid.NewGuid().ToString("N"));
        var credentials = new SchoolNoticeProfile(profile);
        credentials.Save(login);
        var clock = new ContinuityClock();
        using var feed = new EntryReceiptFeed();
        using var http = new HttpClient(feed, disposeHandler: false);
        BoardViewModel OpenBoard() => new(profile, new SchoolNoticeClient(http), null, clock,
            startup: new StartupSchoolContext(StartupLoginPolicy.Auto, () => null));
        feed.BoardResponse = date => new
        {
            boardDate = date, generatedAt = clock.Now, workspaceIds = new[] { "room" },
            nextAfterId = (string?)null, items = new[] { new
            {
                id = "cached", status = "PUBLISHED", type = "ASSIGNMENT", boardDate = date, title = "学校",
                content = "已同步的数学", subject = new { id = "math", name = "数学" }, publishAt = clock.Now,
                targets = new[] { new { workspaceId = "room", workspace = new { type = "ADMIN_CLASS" } } }
            } }
        };

        var model = OpenBoard();
        model.StartNotices();
        await WaitForNotice(() => model.AllCards.Count == 1 && model.LiveSubjects.Count == 2 && !model.ShowBoardSyncStatus);
        var today = new DateOnly(2030, 11, 30);
        var context = SchoolEntryContextCache.Load(profile, login.Origin, login.Session!)!;
        SchoolHomeworkCache Cache() => new(profile, login, context, today);
        var original = Cache().Find(today)!;
        Cache().Remember(original with { WorkspaceIds = null });
        Require(Cache().Find(today) is { WorkspaceIds: null }, "Legacy board copy opens without workspace metadata", checks);
        Cache().Remember(original);
        Require(Cache().Find(today)?.WorkspaceIds is ["room"], "A same-minute scope upgrade survives reopening unchanged homework", checks);
        feed.FeedStatus = System.Net.HttpStatusCode.Gone;
        feed.FeedErrorCode = "BROWSER_SCREEN_RETIRED";
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => model.NoticeStatus.Contains("代理设置"));
        Require(model.AllCards.Count == 1 && !model.StartupLoginOpen && Cache().Find(today) is not null,
            "Browser header misclassification explains the proxy issue without deleting the school copy or binding", checks);
        feed.FeedStatus = System.Net.HttpStatusCode.OK;
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => !model.HasNoticeStatus);
        feed.Offline = true;
        clock.Seconds = 299;
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => model.BoardSyncTitle == "连接中断 · 正在显示缓存");
        Require(model.AllCards.Count == 1, "At 4:59 the last complete snapshot remains visible", checks);
        clock.Seconds = 300;
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => model.BoardSyncTitle == "上次同步的作业");
        Require(model.AllCards.Single().Body == "已同步的数学" && model.BoardSyncDetail.Contains("16:20") &&
            model.ShowNewEntryAction && !model.ShowBoardEditAction, "Five minutes removes live rights, not reading or local entry", checks);
        model.StopNotices();

        clock.Now = clock.Now.AddMinutes(30);
        model = OpenBoard();
        Require(model.AllCards.Single().Body == "已同步的数学" && model.OpenEntryCommand.CanExecute(null) &&
            !model.StartupLoginOpen, "A cold start restores the dated school copy before any network request", checks);
        model.StartNotices();
        model.OpenCardCommand.Execute(model.AllCards.Single());
        Require(model.HasDetail && !model.ShowDetailEdit && !model.ShowDetailHistory && model.DetailReadOnlyReason.Contains("上次同步"),
            "The saved copy opens for reading without edit or history targets", checks);
        model.CloseDetailCommand.Execute(null);
        model.OpenEntryCommand.Execute(null);
        model.SelectLiveSubjectCommand.Execute(model.LiveSubjects.Single(s => s.Name == "数学"));
        model.EditorText = "断网补充";
        model.DisplayLocalCommand.Execute(null);
        Require(model.AllCards.Count == 2 && model.AllCards.Any(c => c.Body == "断网补充") && feed.Attempts.Length == 0,
            "The same subject can be added locally alongside a school copy without posting", checks);
        clock.Now = clock.Now.AddHours(8);
        model.RefreshSchoolDate();
        Require(model.AllCards.Count == 0, "The school midnight does not carry yesterday's copies into today", checks);
        model.PreviousBoardDateCommand.Execute(null);
        Require(model.AllCards.Count == 2, "Selecting yesterday offline restores both sources", checks);
        clock.Now = clock.Now.AddDays(5);
        model.RefreshSchoolDate();
        Require(model.AllCards.Count == 2, "Six days ago is still in the seven-day window", checks);
        clock.Now = clock.Now.AddDays(1);
        model.RefreshSchoolDate();
        Require(model.AllCards.Single().Body == "断网补充", "Day eight evicts only the school copy", checks);
        model.StopNotices();

        feed.Offline = false;
        model = OpenBoard();
        model.StartNotices();
        await WaitForNotice(() => model.AllCards.Count == 1);
        model.StopNotices();
        credentials.Save(login with { Session = login.Session! with { Token = "token-other" } });
        model = OpenBoard();
        Require(model.AllCards.Count == 0, "Changing only the screen token cannot restore another session's copy", checks);
        model.StopNotices();
        credentials.Save(login);
        model = OpenBoard();
        Require(model.AllCards.Count == 1, "The original protected school copy still belongs to its session", checks);
        feed.FeedStatus = System.Net.HttpStatusCode.TooManyRequests;
        model.StartNotices();
        await WaitForNotice(() => model.BoardSyncTitle == "学校暂时限制刷新");
        Require(model.AllCards.Count == 1 && !model.ShowBoardSyncRetry && model.BoardSyncDetail.Contains("稍后自动重试"),
            "Rate limiting retains the copy and respects the cooldown", checks);
        model.StopNotices();
        model = OpenBoard();
        feed.FeedStatus = System.Net.HttpStatusCode.OK;
        feed.BoardResponse = null;
        model.StartNotices();
        await WaitForNotice(() => model.AllCards.Count == 0 && !model.ShowBoardSyncStatus);
        model.StopNotices();
        model = OpenBoard();
        Require(model.AllCards.Count == 0 && model.BoardSyncDetail.Contains("当时暂无作业"),
            "An authoritative empty board replaces the older copy across restarts", checks);
        feed.FeedStatus = System.Net.HttpStatusCode.Forbidden;
        model.StartNotices();
        await WaitForNotice(() => !model.HasBoardForSelectedDate);
        model.StopNotices();
        model = OpenBoard();
        Require(!model.HasBoardForSelectedDate && feed.Attempts.Length == 0, "A board denial clears even the cached empty result", checks);
        model.StopNotices();

        async Task Seed()
        {
            feed.FeedStatus = System.Net.HttpStatusCode.OK;
            model = OpenBoard();
            model.StartNotices();
            await WaitForNotice(() => model.HasBoardForSelectedDate && !model.ShowBoardSyncStatus);
            model.StopNotices();
            feed.FeedStatus = System.Net.HttpStatusCode.ServiceUnavailable;
            model = OpenBoard();
            Require(model.HasBoardForSelectedDate, "Successful reconnection repopulates the offline copy", checks);
        }
        await Seed();
        feed.TermId = "next-term";
        model.StartNotices();
        await WaitForNotice(() => !model.HasBoardForSelectedDate);
        model.StopNotices();
        await Seed();
        feed.CredentialVersion++;
        model.StartNotices();
        await WaitForNotice(() => !model.HasBoardForSelectedDate);
        model.StopNotices();
        await Seed();
        feed.Capability = EntryCapabilityReply.Disabled;
        model.StartNotices();
        await WaitForNotice(() => !model.HasBoardForSelectedDate && !model.ShowNewEntryAction);
        model.StopNotices();
        model = OpenBoard();
        Require(!model.HasBoardForSelectedDate && !model.OpenEntryCommand.CanExecute(null) && feed.Attempts.Length == 0,
            "Term rotation, credential changes and explicit denial never carry a school copy into another scope", checks);
        model.StopNotices();
    }
}
