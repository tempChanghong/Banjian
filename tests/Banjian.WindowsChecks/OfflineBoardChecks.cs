using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Views;
using Banjian.Core;

internal static partial class DesktopChecks
{
    private static async Task CheckOfflineBoard(string output, List<string> checks)
    {
        string profile = Path.Combine(output, "offline-" + Guid.NewGuid().ToString("N"));
        var login = new SavedNoticeScreen(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
            new("token-original", "original", "school", "原试验屏"));
        new SchoolNoticeProfile(profile).Save(login);
        using var feed = new EntryReceiptFeed { Offline = true };
        using var http = new HttpClient(feed, disposeHandler: false);
        var clock = new DeadlineClock(new DateOnly(2028, 2, 29));
        BoardViewModel Start(string? folder = null)
        {
            var m = new BoardViewModel(folder ?? profile, new SchoolNoticeClient(http), null, clock,
                startup: new StartupSchoolContext(StartupLoginPolicy.Auto, () => null));
            m.StartNotices();
            return m;
        }

        await CheckWindow();
        await CheckNoticeDelivery(output, login, checks);
        await CheckHomeworkContinuity(output, login, checks);
        await CheckGatewayQuarantine(output, login, checks);
        await CheckOfflineSchoolEdits(output, login, checks);
        CheckCacheFailures();
        CheckTemporaryMidnight();
        await CheckDraftIntent();
        CheckInterruptedImport();
        var model = Start();
        Require(!model.StartupLoginOpen && model.OpenEntryCommand.CanExecute(null),
            "A saved login with no cached targets can enter without any server response", checks);
        void Math()
        {
            model.OpenEntryCommand.Execute(null);
            model.SelectLiveSubjectCommand.Execute(model.LiveSubjects.Single(s => s.Name == "数学"));
        }
        Math();
        model.EditorText = "第一题";
        model.OptionalText = "第二题";
        model.BringText = "实验记录本";
        model.BringDateText = "2028-03-01";
        Require(!model.CanPublishLive && model.DisplayLocalCommand.CanExecute(null),
            "Temporary targets are not school destinations", checks);
        model.DisplayLocalCommand.Execute(null);
        Require(model.AllCards.Single() is { Body: "第一题", Optional: "第二题", Group: "仅本机" },
            "Offline display includes the optional assignment", checks);
        Require(model.PreparationCount == 1 && model.PreparationDetail?.PreparationRows?.Single() is
            { Items: "实验记录本", Source: "仅本机" }, "The offline checklist identifies its local source", checks);
        model.StopNotices();
        model = Start();
        Require(model.AllCards.Single().Body == "第一题", "A cold restart restores the local display", checks);
        model.OpenBoardEditsCommand.Execute(null);
        model.EditExistingCommand.Execute(model.EditOptions.Single());
        Require(model.HasLocalDisplay && model.EditorText == "第一题" && !model.IsSchoolCardEditing,
            "The edit picker opens a local display without reading a school publication", checks);
        model.CloseEntryCommand.Execute(null);
        feed.Offline = false;
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => model.LiveSubjects.Count == 2);
        model.OpenCardCommand.Execute(model.AllCards.Single());
        Require(model.HasLocalDisplay && model.WithdrawLocalCommand.CanExecute(null) && !model.CanPublishLive,
            "A temporary display remains editable after the first real catalogue arrives", checks);
        model.CloseEntryCommand.Execute(null);
        Math();
        model.ImportLocalCommand.Execute(model.TemporaryItems.Single());
        Require(model.HasLocalDisplay && model.EditorText == "第一题" && model.TemporaryItems.Count == 0 &&
            feed.Attempts.Length == 0, "Explicitly map a temporary assignment into a verified target without publishing", checks);
        model.EditorText = "只改草稿";
        model.CloseEntryCommand.Execute(null);
        model.StopNotices();
        feed.Offline = true;
        model = Start();
        await WaitForNotice(() => model.HasNoticeStatus);
        Require(model.LiveSubjects.Count == 2 && model.AllCards.Single().Body == "第一题",
            "Cached targets remain available offline and autosave cannot replace the display", checks);
        Math();
        Require(model.EditorText == "只改草稿", "The separate draft survives restart", checks);
        model.DisplayLocalCommand.Execute(null);
        Math();
        model.PublishLiveCommand.Execute(null);
        await WaitForNotice(() => !model.HasLiveJob);
        Require(!model.ShowLocalReview && model.AllCards.Single().Body == "只改草稿" && feed.Attempts.Length == 0,
            "Unreachable school leaves the updated display intact and sends nothing", checks);
        feed.Offline = false;
        string remote = "学校第一版";
        var timestamp = DateTimeOffset.UtcNow.AddMinutes(-1);
        feed.BoardResponse = date => new
        {
            boardDate = date, generatedAt = DateTimeOffset.UtcNow, workspaceIds = new[] { "room" },
            nextAfterId = (string?)null, items = new[] { new
            {
                id = "existing", status = "PUBLISHED", type = "ASSIGNMENT", boardDate = date, title = "学校",
                content = remote, subject = new { id = "math", name = "数学" }, publishAt = timestamp,
                targets = new[] { new { workspaceId = "room", workspace = new { type = "ADMIN_CLASS" } } }
            } }
        };
        model.PublishLiveCommand.Execute(null);
        await WaitForNotice(() => !model.HasLiveJob);
        Require(model.ShowLocalReview && model.ComparisonSchool.Contains(remote) && model.ComparisonLocal.Contains("只改草稿")
            && feed.Attempts.Length == 0, "A review uses the current school assignment and local copy without a POST", checks);
        model.KeepLocalCommand.Execute(null);
        Math();
        model.PublishLiveCommand.Execute(null);
        await WaitForNotice(() => !model.HasLiveJob);
        remote = "老师已更改";
        model.AppendLocalCommand.Execute(null);
        await WaitForNotice(() => !model.HasLiveJob);
        Require(model.ShowLocalReview && model.ComparisonSchool.Contains(remote) && feed.Attempts.Length == 0,
            "A changed assignment invalidates append confirmation", checks);
        model.AppendLocalCommand.Execute(null);
        await WaitForNotice(() => !model.HasLiveJob);
        Require(feed.Attempts.Length == 1 && model.ShowLiveRecovery && model.AllCards.Any(c => c.Group.Contains("待核实")),
            "A lost reply preserves the visible assignment and original request ID", checks);
        feed.Receipt = EntryReceiptOutcome.Missing;
        model.VerifyLiveCommand.Execute(model.LiveRecovery);
        await WaitForNotice(() => !model.HasLiveJob);
        feed.FeedStatus = System.Net.HttpStatusCode.ServiceUnavailable;
        model.RetryLiveCommand.Execute(model.LiveRecovery);
        model.RetryLiveCommand.Execute(model.LiveRecovery);
        await WaitForNotice(() => !model.HasLiveJob);
        Require(model.LiveRecovery?.LiveOperation?.RequestId == feed.Attempts.Single().RequestId && !model.ShowLocalReview,
            "An unavailable board keeps the original request pending without a POST", checks);
        feed.FeedStatus = System.Net.HttpStatusCode.OK;
        remote = "再次修改";
        model.RetryLiveCommand.Execute(model.LiveRecovery);
        model.RetryLiveCommand.Execute(model.LiveRecovery);
        await WaitForNotice(() => !model.HasLiveJob);
        Require(model.RetryReview && model.ComparisonSchool.Contains(remote) && feed.Attempts.Length == 1,
            "Retry re-reads the original destination and requires review after an edit", checks);
        feed.BoardResponse = null;
        model.AppendLocalCommand.Execute(null);
        await WaitForNotice(() => !model.HasLiveJob);
        Require(model.RetryReview && !model.ComparisonSchool.Contains(remote) && feed.Attempts.Length == 1,
            "Withdrawal during review invalidates the retry confirmation", checks);
        feed.Receipt = EntryReceiptOutcome.Accepted;
        model.AppendLocalCommand.Execute(null);
        await WaitForNotice(() => !model.HasLiveJob && model.AllCards.Any(c => c.Group.Contains("学校已接收")));
        Require(feed.Attempts.Length == 1 && !model.ShowLiveRecovery && model.PreparationCount == 1,
            "A late receipt stops retry even when the school board is still empty", checks);
        model.StopNotices();
        model = Start();
        await WaitForNotice(() => model.LiveSubjects.Count == 2 && model.AllCards.Count == 1);
        Require(model.AllCards.Single() is { Body: "只改草稿", Group: "学校已接收，正在核对作业板" },
            "An empty successful read after restart does not retire the accepted display", checks);
        clock.Elapsed += TimeSpan.FromMinutes(3);
        model.RefreshSchoolDate();
        model.OpenCardCommand.Execute(model.AllCards.Single());
        Require(model.ShowWaitingActions && !model.AllCards.Single().Body.Contains("只改草稿") &&
            model.PreparationCount is null or 0, "Ambiguous stale content expires into a manual check", checks);
        model.CloseDetailCommand.Execute(null);
        feed.BoardResponse = date => new
        {
            boardDate = date, generatedAt = DateTimeOffset.UtcNow, workspaceIds = new[] { "room" },
            nextAfterId = (string?)null, items = new[] { new
            {
                id = feed.Attempts.Single().RequestId.ToString("N"), status = "PUBLISHED", type = "ASSIGNMENT",
                boardDate = date, title = "学校", content = "只改草稿", subject = new { id = "math", name = "数学" },
                contentJson = new { preparation = new { text = "实验记录本", date = "2028-03-01" } },
                publishAt = timestamp,
                targets = new[] { new { workspaceId = "room", workspace = new { type = "ADMIN_CLASS" } } }
            } }
        };
        model.RefreshNoticesCommand.Execute(null);
        await WaitForNotice(() => !model.HasLiveJob && model.AllCards.Count == 1 && model.AllCards[0].Group == "");
        Require(feed.Attempts.Length == 1 && model.AllCards.Single().Body == "只改草稿" &&
            model.PreparationDetail?.PreparationRows is [{ Source: "学校", Items: "实验记录本" }],
            "A matching feed replaces both display and reminder once without resending", checks);
        model.StopNotices();
        feed.Offline = true;
        model = Start();
        Math();
        model.EditorText = "本机第二条";
        model.DisplayLocalCommand.Execute(null);
        clock.Elapsed = TimeSpan.FromHours(1);
        model.RefreshSchoolDate();
        Require(model.AllCards.Count == 2 && model.AllCards.Any(c => c.Body == "本机第二条") &&
            model.AllCards.Any(c => c.Body == "只改草稿"), "A long outage keeps the school copy and local work", checks);
        Math();
        model.WithdrawLocalCommand.Execute(null);
        Require(model.AllCards.Single().Body == "只改草稿" && feed.Attempts.Length == 1, "Withdrawal is local only", checks);
        Math();
        model.DisplayLocalCommand.Execute(null);
        clock.Elapsed = TimeSpan.FromDays(1);
        model.RefreshSchoolDate();
        Require(model.AllCards.Count == 0 && model.RecoveryItems.Count > 0,
            "Overnight rollover isolates the new day without losing yesterday's local draft", checks);
        model.StopNotices();

        async Task CheckDraftIntent()
        {
            var folder = Path.Combine(output, "draft-intent-" + Guid.NewGuid().ToString("N"));
            new SchoolNoticeProfile(folder).Save(login);
            using var connection = new EntryReceiptFeed();
            using var client = new HttpClient(connection, disposeHandler: false);
            var time = new DeadlineClock(new DateOnly(2028, 2, 29));
            BoardViewModel Launch()
            {
                var result = new BoardViewModel(folder, new SchoolNoticeClient(client), null, time,
                    startup: new StartupSchoolContext(StartupLoginPolicy.Auto, () => null));
                result.StartNotices();
                return result;
            }
            void OpenMath(BoardViewModel view)
            {
                view.OpenEntryCommand.Execute(null);
                view.SelectLiveSubjectCommand.Execute(view.LiveSubjects.Single(s => s.Name == "数学"));
            }
            var view = Launch();
            await WaitForNotice(() => view.LiveSubjects.Count == 2);
            view.StopNotices();
            var oldScope = new SchoolEntryScope(EntryReceiptFeed.Origin, "school", "term", "original", "room", new(2028, 2, 29));
            var legacy = new SchoolEntryWorkspace(folder, oldScope);
            legacy.Stage(new("chinese", "room", "旧版未展示的草稿", "", "", ""));
            legacy.Flush();
            connection.Offline = true;
            view = Launch();
            await WaitForNotice(() => view.HasNoticeStatus);
            view.OpenEntryCommand.Execute(null);
            view.SelectLiveSubjectCommand.Execute(view.LiveSubjects.Single(s => s.Name == "语文"));
            Require(view.LiveDestinationNeedsConfirmation && !view.CanPublishLive,
                "Unversioned drafts require explicit selection of the original class", checks);
            view.SelectLiveChoiceCommand.Execute(view.LiveTargets.Single());
            Require(view.EditorText == "旧版未展示的草稿" && view.CanEditLiveDraft && view.PreferLocalDisplay &&
                view.ShowDraftReviewAction, "A legacy draft can be edited offline after choosing its cached class", checks);
            view.CloseEntryCommand.Execute(null);
            OpenMath(view);
            view.EditorText = "尚未上屏";
            connection.Offline = false;
            time.Elapsed = TimeSpan.FromSeconds(70);
            view.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => !view.HasNoticeStatus);
            Require(view.PreferLocalDisplay && !view.CanPublishLive && view.ShowDraftReviewAction,
                "An undisplayed offline draft stays local when the connection returns", checks);
            view.CloseEntryCommand.Execute(null);
            view.StopNotices();
            view = Launch();
            OpenMath(view);
            view.EditorText += "。";
            view.PublishLiveCommand.Execute(null);
            Require(view.PreferLocalDisplay && view.EditorText == "尚未上屏。" && !view.HasLiveJob &&
                connection.Attempts.Length == 0, "Reopening or editing online cannot silently publish a local draft", checks);
            view.ReviewLocalCommand.Execute(null);
            await WaitForNotice(() => !view.HasLiveJob);
            Require(view.ShowLocalReview && view.ComparisonLocalLabel == "本机草稿" && view.AllCards.Count == 0 &&
                connection.Attempts.Length == 0, "Explicit review does not put an unfinished draft on the board", checks);
            view.KeepLocalCommand.Execute(null);
            OpenMath(view);
            view.DisplayLocalCommand.Execute(null);
            Require(view.AllCards.Single().Body == "尚未上屏。", "Only explicit display reveals the draft", checks);
            OpenMath(view);
            connection.CredentialVersion++;
            time.Elapsed += TimeSpan.FromSeconds(80);
            view.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => view.LiveDestinationNeedsConfirmation);
            Require(view.AllCards.Count == 0 && !view.CanPublishLive && !view.DisplayLocalCommand.CanExecute(null) &&
                view.ShowLiveTargetPicker && !view.ShowLocalReview, "Rotating credentials hides the display and requires an explicit class", checks);
            view.StopNotices();
            view = Launch();
            OpenMath(view);
            Require(view.LiveDestinationNeedsConfirmation && !view.CanEditLiveDraft, "Restart cannot bypass class confirmation", checks);
            view.SelectLiveChoiceCommand.Execute(view.LiveTargets.Single());
            Require(view.CanEditLiveDraft && view.EditorText == "尚未上屏。" && view.PreferLocalDisplay &&
                !view.HasLocalDisplay && connection.Attempts.Length == 0, "Reconfirming the class restores only the draft", checks);
            view.DueAtText = HomeworkQuickDeadlines.FormatUtcIso(time.GetUtcNow().AddMinutes(2));
            view.ReviewLocalCommand.Execute(null);
            await WaitForNotice(() => view.ShowLocalReview && !view.HasLiveJob);
            time.Elapsed += TimeSpan.FromMinutes(5);
            view.RefreshSchoolDate();
            Require(view.ShowComparisonDeadlineWarning && !view.AppendLocalCommand.CanExecute(null),
                "Review explains an expired deadline and disables append", checks);
            view.CloseEntryCommand.Execute(null);
            Require(view.EditorText == "尚未上屏。" && connection.Attempts.Length == 0,
                "Returning to correct the time retains the full draft", checks);
            view.DueAtText = "";
            view.DisplayLocalCommand.Execute(null);
            OpenMath(view);
            view.PublishLiveCommand.Execute(null);
            await WaitForNotice(() => view.ShowLocalReview && !view.HasLiveJob);
            view.AppendLocalCommand.Execute(null);
            await WaitForNotice(() => !view.HasLiveJob);
            Require(connection.Attempts.Length == 1, "Only explicit append sends one request", checks);
            view.StopNotices();
            view = Launch();
            await WaitForNotice(() => view.LiveSubjects.Count == 2);
            OpenMath(view);
            view.VerifyLiveCommand.Execute(view.LiveRecovery);
            await WaitForNotice(() => !view.HasLiveJob);
            connection.LosePostResponse = false;
            view.RetryLiveCommand.Execute(view.LiveRecovery);
            view.RetryLiveCommand.Execute(view.LiveRecovery);
            view.RetryLiveCommand.Execute(view.LiveRecovery);
            await WaitForNotice(() => !view.HasLiveJob);
            Require(connection.Attempts.Length == 2 && connection.Attempts[0] == connection.Attempts[1] &&
                !view.ShowLiveRecovery && !view.ShowLocalReview,
                "An unchanged review survives restart and repeat taps only resend the original ID and body once", checks);
            var stored = new SchoolEntryWorkspace(folder, oldScope);
            var originalId = connection.Attempts[0].RequestId;
            Require(stored.Displays.Single() is { Accepted: true } accepted && accepted.RequestId == originalId &&
                accepted.PublicationId == originalId.ToString("N") && stored.Results.Single().PublicationId == accepted.PublicationId,
                "Direct success persists both IDs for reconciliation", checks);
            time.Elapsed += TimeSpan.FromMinutes(3);
            view.RefreshSchoolDate();
            view.OpenCardCommand.Execute(view.AllCards.Single());
            view.DismissWaitingCommand.Execute(view.Detail);
            Require(view.AllCards.Count == 0 && !view.HasDetail && connection.Attempts.Length == 2 &&
                new SchoolEntryWorkspace(folder, oldScope).Results.Single().State == SchoolEntryState.Saved,
                "Dismissing the local reminder never withdraws or resends an accepted assignment", checks);
            view.StopNotices();
        }

        void CheckCacheFailures()
        {
            var folder = Path.Combine(output, "offline-cache");
            new SchoolNoticeProfile(folder).Save(login);
            var session = login.Session!;
            var catalogue = new SchoolEntryContext(session.SchoolId, "term", session.BindingId, "room", 1,
                [new("math", "数学", "room", "一班", false)]);
            var view = Start(folder);
            Require(view.TemporaryEntry && view.TemporaryHelp.Contains("还没有学校科目") && view.SingleLiveTargetSuffix == "",
                "A first offline login without a catalogue has no empty separator or corruption warning", checks);
            view.StopNotices();
            SchoolEntryContextCache.Save(folder, login.Origin, session, catalogue);
            var path = Directory.GetFiles(Path.Combine(folder, "school-homework"), "targets-*.json").Single();
            void Unverified()
            {
                view = Start(folder);
                view.OpenEntryCommand.Execute(null);
                view.SelectLiveSubjectCommand.Execute(view.LiveSubjects.Single(s => s.Name == "数学"));
                view.EditorText = "仅本机";
                Require(view.TemporaryEntry && view.TemporaryHelp.Contains("无法核实") &&
                        !view.CanPublishLive && view.DisplayLocalCommand.CanExecute(null),
                    "An unreadable catalogue permits local work only and reports the uncertainty", checks);
                view.CloseEntryCommand.Execute(null);
                view.StopNotices();
            }
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) Unverified();
            File.WriteAllText(path, "{");
            Unverified();
            Require(File.ReadAllText(path) == "{", "A damaged cache is preserved for recovery", checks);
            SchoolEntryContextCache.Save(folder, login.Origin, session, catalogue with { BindingId = "foreign" });
            Unverified();
            SchoolEntryContextCache.Save(folder, login.Origin, session, catalogue with { SupportsPublication = false, Choices = [] });
            view = Start(folder);
            Require(!view.TemporaryEntry && !view.ShowNewEntryAction && !view.ShowBoardRecovery && !view.CanPublishLive,
                "An explicit withdrawal still takes priority over local recovery and a broken catalogue", checks);
            view.StopNotices();
        }

        void CheckTemporaryMidnight()
        {
            var folder = Path.Combine(output, "offline-midnight");
            new SchoolNoticeProfile(folder).Save(login);
            var session = login.Session!;
            var date = new DateOnly(2028, 2, 29);
            void Seed(SchoolScreenSession owner, string text)
            {
                var local = SchoolEntryContextCache.LocalCatalogue(login.Origin, owner);
                var choice = local.Choices.Single(c => c.Subject == "数学");
                var source = new SchoolEntryWorkspace(folder, local.Scope(new Uri(login.Origin), date));
                var draft = new SchoolEntryDraft(choice.SubjectId, choice.TargetId, text, "", "", "");
                source.Stage(draft, choice);
                source.Display(choice, 1);
                source.Stage(draft with { Body = text + "草稿" }, choice);
                source.Flush();
            }
            Seed(session, "昨天");
            Seed(session with { Token = "other" }, "其他会话");
            var view = Start(folder);
            clock.Elapsed = TimeSpan.FromDays(3);
            view.RefreshSchoolDate();
            Require(view.AllCards.Count == 0 && view.RecoveryItems is [{ Temporary: true }],
                "Midnight keeps yesterday's local item discoverable without showing it on today's board", checks);
            view.StopNotices();
            SchoolEntryChoice a = new("math", "数学", "a", "A 组", true), b = new("math", "数学", "b", "B 组", true);
            var local = SchoolEntryContextCache.LocalCatalogue(login.Origin, session);
            var today = new SchoolEntryWorkspace(folder, local.Scope(new Uri(login.Origin), date.AddDays(3)));
            var other = local.Choices.First();
            var before = Directory.GetFiles(Path.Combine(folder, "school-homework"));
            today.Stage(new(other.SubjectId, other.TargetId, "今天", "", "", ""), other);
            today.Flush();
            string damaged = Directory.GetFiles(Path.Combine(folder, "school-homework")).Except(before).Single();
            File.WriteAllText(damaged, "{");
            var catalogue = new SchoolEntryContext(session.SchoolId, "term", session.BindingId, "room", 1, [a, b]);
            SchoolEntryContextCache.Save(folder, login.Origin, session, catalogue);
            var book = new SchoolEntryWorkspace(folder, catalogue.Scope(new Uri(login.Origin), date));
            var pending = new SchoolEntryDraft(b.SubjectId, b.TargetId, "学校已收到的内容", "", "", "");
            book.Stage(pending, b);
            book.Display(b, 1);
            book.Accept(book.Queue(b, pending).RequestId, acceptedAt: clock.GetUtcNow());
            view = Start(folder);
            var item = view.RecoveryItems.Single();
            Require(item.Scope.Date == date && File.ReadAllText(damaged) == "{",
                "A broken current-day temporary file cannot hide intact work from another date", checks);
            view.OpenRecovery(item);
            Require(item.Scope.Date == date && view.EntryOpen && view.HasMultipleLiveTargets && !view.CanImportTemporary &&
                    view.AllCards.Count(card => card.Body == "昨天") == 1, "Recovery returns to the source day and never guesses a course group", checks);
            view.SelectLiveChoiceCommand.Execute(view.LiveTargets.Last());
            Require(!view.CanImportTemporary && view.TemporaryDestinationText.Contains(pending.Body),
                "A received display waiting for its feed is compared without enabling overwrite", checks);
            view.SelectLiveChoiceCommand.Execute(view.LiveTargets.First());
            var offer = view.TemporaryItems.Single();
            Require(view.CanImportTemporary && offer.HasSeparateDisplay && offer.Draft.Body == "昨天草稿" &&
                    offer.Display?.Body == "昨天" && offer.Label.Contains("2月29日"), "The offer distinguishes the latest draft and the displayed copy", checks);
            view.EditorText = "另一份";
            view.ImportLocalCommand.Execute(offer);
            Require(!view.CanImportTemporary && view.ShowTemporaryItems && view.EditorText == "另一份" &&
                    view.TemporaryItems.Single() == offer, "An existing draft stays available for comparison and cannot be overwritten", checks);
            view.CloseEntryCommand.Execute(null);
            view.StopNotices();
            view = Start(folder);
            Require(view.RecoveryItems.Count == 2 && view.RecoveryItems.Count(i => i.Temporary) == 1 &&
                    feed.Attempts.Length == 0, "Both drafts survive restart without exposing a different session or publishing", checks);
            view.StopNotices();
            var prior = new SchoolEntryWorkspace(folder, local.Scope(new Uri(login.Origin), date));
            prior.Stage(new(other.SubjectId, other.TargetId, "语文临时草稿", "", "", ""), other);
            prior.Flush();
            view = Start(folder);
            view.OpenRecovery(view.RecoveryItems.Single(i => i.Temporary && i.SubjectLabel == other.Subject));
            view.SelectLiveSubjectCommand.Execute(view.LiveSubjects.Single());
            view.SelectLiveChoiceCommand.Execute(view.LiveTargets.First());
            Require(view.HasMoreTemporaryItems && view.VisibleTemporaryItems.Single().Subject == other.Subject,
                "The requested source stays first even when a different subject name matches the destination", checks);
            view.ToggleTemporaryListCommand.Execute(null);
            Require(view.VisibleTemporaryItems.Count() == 2 && view.EditorText == "另一份",
                "More temporary subjects expand in place without replacing the editor", checks);
            view.CloseEntryCommand.Execute(null);
            view.StopNotices();
            clock.Elapsed = TimeSpan.Zero;
        }

        async Task CheckWindow()
        {
            var folder = Path.Combine(output, "offline-window-" + Guid.NewGuid().ToString("N"));
            new SchoolNoticeProfile(folder).Save(login);
            var (board, view) = await Open(folder, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http), schoolClock: clock);
            try
            {
                await Invoke(Named<Button>(board, "OpenEntry"));
                await Invoke(SubjectButton(board, "数学"));
                Named<TextBox>(board, "LiveAssignmentEditor").Text = "临时作业";
                view.DueAtText = HomeworkQuickDeadlines.FormatUtcIso(clock.GetUtcNow().AddMinutes(2));
                await WaitForLayout();
                await Invoke(Named<Button>(board, "DisplayLocalPrimary"));
                Require(view.AllCards.Single().Body == "临时作业" && !view.EntryOpen,
                    "On a compact offline screen the docked action puts homework on the board", checks);
                var local = CardButtons(board).Single();
                Require(local.Command == view.OpenCardCommand && local.Command == Named<Button>(board, "HomeworkEditAction").Command,
                    "Local homework body and pencil share their edit target", checks);
                await Invoke(local);
                Require(view.EditorText == "临时作业" && view.HasLocalDisplay,
                    "Tapping a local card opens the displayed assignment", checks);
                view.CloseEntryCommand.Execute(null);
                await WaitForLayout();
                feed.Offline = false;
                view.RefreshNoticesCommand.Execute(null);
                await WaitForNotice(() => view.LiveSubjects.Count == 2);
                await Invoke(Named<Button>(board, "OpenEntry"));
                await Invoke(SubjectButton(board, "数学"));
                await WaitForLayout();
                var offers = Named<ItemsControl>(board, "TemporaryOffers");
                var editor = Named<TextBox>(board, "LiveAssignmentEditor");
                Require(offers.IsEffectivelyVisible && offers.TranslatePoint(default, board) is { Y: >= 0 and < 500 } top &&
                        top.Y < editor.TranslatePoint(default, board)!.Value.Y, "The local offer precedes the body on a compact screen", checks);
                await Snapshot(board, output, "offline-import.png");
                editor.Text = "现有内容";
                await WaitForLayout();
                var compare = offers.GetVisualDescendants().OfType<Expander>().Single();
                Require(compare.IsEffectivelyVisible && !view.CanImportTemporary, "The comparison replaces import when the target is occupied", checks);
                compare.IsExpanded = true;
                await WaitForLayout();
                editor.Text = "现有内容二";
                await WaitForLayout();
                var texts = compare.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToArray();
                Require(texts.Any(t => t?.Contains("临时作业") == true) && texts.Contains("现有内容二"),
                    "Both versions remain readable including further edits", checks);
                await Snapshot(board, output, "offline-comparison.png");
                editor.Text = "";
                await WaitForLayout();
                await Invoke(board.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && b.CommandParameter is BoardViewModel.TemporaryItem));
                await Invoke(Named<Button>(board, "LivePublish"));
                await WaitForNotice(() => view.ShowLocalReview && !view.HasLiveJob);
                await WaitForLayout();
                Require(Named<Button>(board, "AppendLocal").IsEffectivelyEnabled && feed.Attempts.Length == 0,
                    "The native same-window review opens before even an uncontested append", checks);
                await Snapshot(board, output, "offline-review.png");
                clock.Elapsed += TimeSpan.FromMinutes(5);
                view.RefreshSchoolDate();
                await WaitForLayout();
                await Invoke(Named<Button>(board, "EditComparisonDeadline"));
                await WaitForLayout();
                Require(Named<Button>(board, "LiveCustomDeadline").IsFocused && view.EditorText == "临时作业" &&
                    feed.Attempts.Length == 0, "Correct time returns focus directly to the deadline without publishing", checks);
            }
            finally
            {
                board.Close();
                clock.Elapsed = TimeSpan.Zero;
                feed.Offline = true;
            }
        }

        void CheckInterruptedImport()
        {
            string scratch = Path.Combine(output, "transfer-" + Guid.NewGuid().ToString("N"));
            var catalogue = SchoolEntryContextCache.LocalCatalogue(login.Origin, login.Session!);
            var date = new DateOnly(2028, 2, 29);
            var scope = catalogue.Scope(new Uri(login.Origin), date);
            var target = scope with { TermId = "term", ClassId = "room" };
            var from = new SchoolEntryWorkspace(scratch, scope);
            var to = new SchoolEntryWorkspace(scratch, target);
            var selected = catalogue.Choices.First();
            var verified = new SchoolEntryChoice("chinese", "语文", "room", "一班", false);
            var pinned = new SchoolEntryDraft(selected.SubjectId, selected.TargetId, "正在展示", "", "", "");
            var draft = pinned with { Body = "尚在编辑" };
            from.Stage(pinned, selected);
            from.Display(selected, 1);
            from.Stage(draft, selected);
            from.Flush();
            var file = Directory.GetFiles(Path.Combine(scratch, "school-homework"), "*.json").Single();
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var start = JsonSerializer.Deserialize<SchoolEntryStateFile>(File.ReadAllText(file), json)!;
            void SimulateInterruption(Guid id) => File.WriteAllText(file,
                JsonSerializer.Serialize(start with { Transfer = new(id, target, draft.SubjectId) }, json));
            SimulateInterruption(Guid.NewGuid());
            from = new SchoolEntryWorkspace(scratch, scope);
            Require(from.Drafts.Single() == draft && from.Displays.Single().Draft == pinned,
                "Losing power before the destination write retains both original versions", checks);
            from.TransferTo(to, draft, verified, 1);
            var committed = Directory.GetFiles(Path.Combine(scratch, "school-homework"), "*.json").Single(path => path != file);
            var receipt = JsonSerializer.Deserialize<SchoolEntryStateFile>(File.ReadAllText(committed), json)!;
            SimulateInterruption(receipt.CompletedTransfers.Single());
            from = new SchoolEntryWorkspace(scratch, scope);
            Require(from.Drafts.Count == 0 && from.Displays.Count == 0 && to.Drafts.Single().Body == draft.Body &&
                    to.Displays.Single().Draft.Body == pinned.Body && !to.HasUnresolved,
                "Losing power after the destination write retires the source once without publishing", checks);
        }
    }
}
