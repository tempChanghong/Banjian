using System.Text.Json;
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
        BoardViewModel Start()
        {
            var m = new BoardViewModel(profile, new SchoolNoticeClient(http), null, clock,
                startup: new StartupSchoolContext(StartupLoginPolicy.Auto, () => null));
            m.StartNotices();
            return m;
        }

        await CheckWindow();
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
        Require(!model.CanPublishLive && model.DisplayLocalCommand.CanExecute(null),
            "Temporary targets are not school destinations", checks);
        model.DisplayLocalCommand.Execute(null);
        Require(model.AllCards.Single() is { Body: "第一题", Optional: "第二题", Group: "仅本机" },
            "Offline display includes the optional assignment", checks);
        model.StopNotices();
        model = Start();
        Require(model.AllCards.Single().Body == "第一题", "A cold restart restores the local display", checks);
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
        feed.BoardResponse = null;
        feed.ShowPublishedAssignments = true;
        feed.Receipt = EntryReceiptOutcome.Accepted;
        model.VerifyLiveCommand.Execute(model.LiveRecovery);
        await WaitForNotice(() => !model.HasLiveJob && model.AllCards.Count == 1 && model.AllCards[0].Group == "");
        Require(feed.Attempts.Length == 1 && model.AllCards.Single().Body == "只改草稿",
            "A matching receipt and fresh school feed retire the display without resending", checks);
        model.StopNotices();
        feed.Offline = true;
        model = Start();
        Math();
        model.EditorText = "本机第二条";
        model.DisplayLocalCommand.Execute(null);
        clock.Elapsed = TimeSpan.FromHours(1);
        model.RefreshSchoolDate();
        Require(model.AllCards.Single().Body == "本机第二条", "A long outage does not expire local work", checks);
        Math();
        model.WithdrawLocalCommand.Execute(null);
        Require(model.AllCards.Count == 0 && feed.Attempts.Length == 1, "Withdrawal is local only", checks);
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
            view.ReviewLocalCommand.Execute(null);
            await WaitForNotice(() => view.ShowLocalReview && !view.HasLiveJob);
            view.AppendLocalCommand.Execute(null);
            await WaitForNotice(() => !view.HasLiveJob);
            Require(connection.Attempts.Length == 1, "Only explicit append sends one request", checks);
            view.StopNotices();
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
                await Invoke(board.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && b.CommandParameter is BoardViewModel.TemporaryItem));
                await Invoke(Named<Button>(board, "LivePublish"));
                await WaitForNotice(() => view.ShowLocalReview && !view.HasLiveJob);
                await WaitForLayout();
                Require(Named<Button>(board, "AppendLocal").IsEffectivelyEnabled && feed.Attempts.Length == 0,
                    "The native same-window review opens before even an uncontested append", checks);
            }
            finally
            {
                board.Close();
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
