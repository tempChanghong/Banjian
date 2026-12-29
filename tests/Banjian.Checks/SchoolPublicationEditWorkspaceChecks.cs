using System.Globalization;
using System.Text.Json;
using Banjian;
using Banjian.Core;

internal static class SchoolPublicationEditWorkspaceChecks
{
    internal static void Run(SchoolEntryContext context, SchoolPublicationVersion current, SchoolPublicationVersion next,
        SchoolEntryDraft draft, SchoolPublicationEditOperation original)
    {
        string profile = Path.Combine(Path.GetTempPath(), "Banjian.Checks", "school-edit-" + Guid.NewGuid().ToString("N"));
        try
        {
            var scope = original.Scope;
            string publicationId = original.Original.PublicationId;
            string workspaceId = original.TargetWorkspaceId;
            SchoolPublicationEditWorkspace Open() => new(profile, scope);
            var workspace = Open();
            workspace.Stage(current, draft, "物理", "走班 A 组");
            workspace.Flush();
            workspace = Open();
            var restored = workspace.FindDraft(publicationId, workspaceId);
            Require(restored is not null && restored.Baseline.EditIdentity == original.Original && restored.Draft == draft &&
                restored.SubjectLabel == "物理" && restored.TargetLabel == "走班 A 组" &&
                JsonElement.DeepEquals(SchoolNoticeClient.PreparePublicationEdit(context, restored.Baseline, restored.Draft,
                    original.RequestId).ContentJson, original.ContentJson),
                "a school edit draft reopens with exact scope, revision, labels and original metadata");

            Expect<InvalidDataException>(() => workspace.Queue(original with { Content = "不同的作业" }),
                "the draft journal rejects a different body before the first PATCH");
            Expect<InvalidDataException>(() => workspace.Queue(original with
            {
                ContentJson = JsonSerializer.SerializeToElement(new { optionalContent = "其他选做" })
            }), "the draft journal rejects diverging auxiliary text before the first PATCH");
            string journal = Directory.GetFiles(profile, "*.json", SearchOption.AllDirectories).Single();
            if (OperatingSystem.IsWindows())
            {
                using (File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    ExpectStorageFailure(() => workspace.Stage(current, draft with { Optional = "合入学校新版的选做" },
                        persistImmediately: true), "a blocked merge write leaves the unmerged draft unchanged");
                    Require(workspace.FindDraft(publicationId, workspaceId)?.Draft == draft &&
                        Open().FindDraft(publicationId, workspaceId)?.Draft == draft,
                        "a merge is applied to neither memory nor disk until it can be written atomically");
                    ExpectStorageFailure(() => workspace.DiscardUnsentDraft(publicationId, workspaceId),
                        "a locked journal prevents discarding an unsent draft");
                    Require(workspace.FindDraft(publicationId, workspaceId)?.Draft == draft &&
                        Open().FindDraft(publicationId, workspaceId)?.Draft == draft,
                        "a failed discard leaves the exact original draft in memory and on disk");
                    ExpectStorageFailure(() => workspace.Queue(original),
                        "a blocked first journal write prevents a pending operation from being issued");
                    Require(!workspace.HasUnresolved && workspace.FindDraft(publicationId, workspaceId)?.Draft == draft,
                        "failure to record the original number preserves the old draft before any transport");
                }
            }

            string[] callerWorkspaces = original.Original.WorkspaceIds.ToArray();
            var pending = workspace.Queue(original with { Original = original.Original with { WorkspaceIds = callerWorkspaces } });
            callerWorkspaces[0] = "changed-by-caller";
            Require(SameFrozenRequest(pending.Operation, original), "the frozen request cannot share a mutable caller workspace list");
            workspace = Open();
            Require(workspace.FindResult(publicationId, workspaceId) is { State: SchoolPublicationEditState.Pending } saved &&
                SameFrozenRequest(saved.Operation, pending.Operation) && saved.TargetLabel == "走班 A 组",
                "the original request and payload are already durable before the first PATCH");

            var tomorrow = scope with { Date = scope.Date.AddDays(1) };
            Require(SchoolPublicationEditWorkspace.FindPendingWorkspace(profile, tomorrow) is { } yesterday &&
                yesterday.Scope == scope && yesterday.Results.Single().Operation.RequestId == original.RequestId &&
                SchoolPublicationEditWorkspace.FindPendingWorkspace(profile, tomorrow with { BindingId = "rear" }) is null &&
                SchoolPublicationEditWorkspace.FindPendingWorkspace(profile, tomorrow with { ClassId = "elsewhere" }) is null &&
                SchoolPublicationEditWorkspace.FindPendingWorkspace(profile, tomorrow with { TermId = "new-term" }) is null &&
                SchoolPublicationEditWorkspace.FindPendingWorkspace(profile, tomorrow with { SchoolId = "other-school" }) is null &&
                SchoolPublicationEditWorkspace.FindPendingWorkspace(profile, tomorrow with { Origin = "https://other.test/" }) is null,
                "opening on another date finds the original pending edit without crossing origins, schools, terms, classes or bindings");

            Expect<InvalidDataException>(() => workspace.Stage(current, draft with { Body = "把待核对稿换掉" }),
                "an unresolved original write protects its draft from replacement");
            Expect<InvalidDataException>(() => workspace.BeginRetry(original.RequestId),
                "an original request cannot be resent before checking its receipt");
            Expect<InvalidDataException>(() => workspace.Accept(original.RequestId, ReceiptOf(original) with { TargetWorkspaceId = "wrong-group" }),
                "a mismatched receipt cannot settle the original request");
            workspace.MarkNotFound(original.RequestId);
            workspace = Open();
            Expect<InvalidDataException>(() => workspace.BeginRetry(original.RequestId),
                "reopening cannot reuse an earlier process's permission to resend a request");
            workspace.MarkNotFound(original.RequestId);
            workspace.BeginReceiptCheck(original.RequestId);
            Expect<InvalidDataException>(() => workspace.BeginRetry(original.RequestId),
                "a new receipt check withdraws any earlier permission to resend");
            Require(workspace.FindResult(publicationId, workspaceId) is { State: SchoolPublicationEditState.Pending } rechecking &&
                SameFrozenRequest(rechecking.Operation, original) && workspace.FindDraft(publicationId, workspaceId)?.Draft == draft,
                "rechecking preserves the original number, payload and draft");
            workspace.MarkNotFound(original.RequestId);
            var retry = workspace.BeginRetry(original.RequestId);
            Require(retry.State == SchoolPublicationEditState.Pending && SameFrozenRequest(retry.Operation, original),
                "an explicit retry after confirmed absence saves Pending and reuses the original number and frozen payload");
            workspace.Reject(original.RequestId, "服务器版本发生冲突");
            workspace = Open();
            Require(!workspace.HasUnresolved && workspace.FindDraft(publicationId, workspaceId)?.Draft == draft &&
                workspace.FindResult(publicationId, workspaceId) is { State: SchoolPublicationEditState.Rejected, Error: "服务器版本发生冲突" },
                "a definite version conflict preserves the draft and error for an explicit fresh edit");

            var collision = original with { RequestId = Guid.NewGuid() };
            workspace.Queue(collision);
            workspace.MarkRequestConflict(collision.RequestId);
            workspace = Open();
            Expect<InvalidDataException>(() => workspace.MarkNotFound(collision.RequestId),
                "a conflicting edit number cannot gain retry permission after restart");
            Expect<InvalidDataException>(() => workspace.Accept(collision.RequestId, ReceiptOf(collision), recovered: true),
                "a same-scope receipt cannot settle a known body conflict after restart");
            workspace.Reject(collision.RequestId, "编号已占用，请核对");
            var replacement = original with { RequestId = Guid.NewGuid() };
            workspace.Queue(replacement);
            if (OperatingSystem.IsWindows())
            {
                using (File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    ExpectStorageFailure(() => workspace.Accept(replacement.RequestId, ReceiptOf(replacement), recovered: true),
                        "a blocked journal write leaves a verified receipt pending for another lookup");
                    Require(workspace.HasUnresolved && workspace.FindDraft(publicationId, workspaceId)?.Draft == draft,
                        "a blocked persistence operation cannot clear the pending request or draft in memory");
                }
            }
            var accepted = workspace.Accept(replacement.RequestId, ReceiptOf(replacement), recovered: true);
            workspace = Open();
            Require(accepted.Receipt?.PublicationId == "local-fork" && !workspace.HasUnresolved && workspace.Drafts.Count == 0 &&
                workspace.Results.Single() is { Recovered: true, State: SchoolPublicationEditState.Saved } settled &&
                settled.Receipt == accepted.Receipt && SameFrozenRequest(settled.Operation, replacement) &&
                SchoolPublicationEditWorkspace.FindPendingWorkspace(profile, tomorrow) is null,
                "the reopened journal contains the verified fork ID and receipt after atomically removing the old draft");

            CheckMultiplePending(profile, workspace, tomorrow, current, next, draft, original);
            CheckUnsentDrafts(profile, current, next, draft, original);
            CheckFaultTolerantDiscovery(current, next, draft, original);

            const string damaged = "{ invalid private edit journal";
            File.WriteAllText(journal, damaged);
            var damagedDiscovery = SchoolPublicationEditWorkspace.DiscoverRecoverableWorkspaces(profile, tomorrow);
            Require(damagedDiscovery.Unreadable.Single() is { IsTransient: false } damagedEntry &&
                damagedEntry.Date == scope.Date && damagedEntry.Path == journal &&
                damagedDiscovery.Workspaces.All(item => item.Scope.Date == tomorrow.Date),
                "a damaged journal is reported per date without aborting discovery of healthy dates");
            Require(File.ReadAllText(journal) == damaged, "the damaged journal remains on disk");
            var rearDiscovery = SchoolPublicationEditWorkspace.DiscoverRecoverableWorkspaces(profile, tomorrow with { BindingId = "rear" });
            Require(rearDiscovery.Workspaces.Count == 0 && rearDiscovery.Unreadable.Count == 0,
                "unreadable evidence cannot affect another binding");
        }
        finally
        {
            if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
        }
    }

    private static void CheckMultiplePending(string profile, SchoolPublicationEditWorkspace first, SchoolEntryScope tomorrow,
        SchoolPublicationVersion current, SchoolPublicationVersion next, SchoolEntryDraft draft, SchoolPublicationEditOperation original)
    {
        Require(SchoolPublicationEditWorkspace.FindPendingWorkspaces(profile, tomorrow).Count == 0,
            "multiple-date discovery returns no records when all operations have settled");

        string otherTarget = original.Original.WorkspaceIds.Single(id => id != original.TargetWorkspaceId);
        var firstRequest = original with { RequestId = Guid.NewGuid() };
        var secondRequest = original with { RequestId = Guid.NewGuid(), TargetWorkspaceId = otherTarget };
        first.Stage(current, draft, "物理", "走班 A 组");
        first.Queue(firstRequest);
        first.Stage(current, draft with { TargetId = otherTarget }, "物理", "走班 B 组");
        first.Queue(secondRequest);

        var thirdRequest = original with { RequestId = Guid.NewGuid(), Scope = tomorrow, Original = next.EditIdentity! };
        var second = new SchoolPublicationEditWorkspace(profile, tomorrow);
        second.Stage(next, draft, "物理", "走班 A 组");
        second.Queue(thirdRequest);

        var workspaces = SchoolPublicationEditWorkspace.FindPendingWorkspaces(profile, first.Scope);
        Require(workspaces.Select(workspace => workspace.Scope).SequenceEqual([tomorrow, first.Scope]) &&
            workspaces[0].Results.Single().Operation.RequestId == thirdRequest.RequestId &&
            workspaces[1].Results.Select(result => result.Operation.RequestId).SequenceEqual([firstRequest.RequestId, secondRequest.RequestId]) &&
            SchoolPublicationEditWorkspace.FindPendingWorkspaces(profile, tomorrow with { BindingId = "rear" }).Count == 0,
            "all pending dates and distinct targets reopen together without crossing classroom bindings");

        workspaces[1].Accept(firstRequest.RequestId, ReceiptOf(firstRequest), recovered: true);
        var remaining = SchoolPublicationEditWorkspace.FindPendingWorkspaces(profile, tomorrow);
        Require(remaining.SelectMany(workspace => workspace.Results)
                .Where(result => result.State == SchoolPublicationEditState.Pending)
                .Select(result => result.Operation.RequestId).SequenceEqual([thirdRequest.RequestId, secondRequest.RequestId]) &&
            remaining[1].FindDraft(original.Original.PublicationId, otherTarget)?.Draft.TargetId == otherTarget,
            "settling one original number leaves the other date, target and original draft pending");

        remaining[0].Accept(thirdRequest.RequestId, ReceiptOf(thirdRequest));
        remaining[1].Accept(secondRequest.RequestId, ReceiptOf(secondRequest));
    }

    private static void CheckUnsentDrafts(string profile, SchoolPublicationVersion current, SchoolPublicationVersion next,
        SchoolEntryDraft draft, SchoolPublicationEditOperation original)
    {
        var first = new SchoolPublicationEditWorkspace(profile, original.Scope);
        var nextDate = original.Scope with { Date = original.Scope.Date.AddDays(1) };
        var second = new SchoolPublicationEditWorkspace(profile, nextDate);
        var unchanged = draft with
        {
            Body = current.Content,
            Optional = $" {current.Optional}\n",
            Bring = $" {current.Bring} ",
            BringDate = $" {current.BringDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} ",
            DueAt = current.DueAt?.ToString("O", CultureInfo.InvariantCulture) ?? ""
        };
        first.Stage(current, unchanged, persistImmediately: true);
        Require(SchoolPublicationEditWorkspace.FindRecoverableWorkspaces(profile, nextDate).Count == 0,
            "staging the original homework with only ignored field spacing does not add a recovery row");
        Require(!first.DiscardUnsentDraft(original.Original.PublicationId, original.TargetWorkspaceId) &&
            first.FindDraft(original.Original.PublicationId, original.TargetWorkspaceId)?.Draft == unchanged,
            "discard skips journal drafts with no meaningful change from the original");

        var cleared = unchanged with { Body = "", Optional = "", Bring = "", BringDate = "" };
        first.Stage(current, cleared, "物理", "走班 A 组", persistImmediately: true);
        var dateOnlyChange = unchanged with { BringDate = "2030-12-02" };
        second.Stage(next, dateOnlyChange, "物理", "走班 A 组", persistImmediately: true);
        var entries = SchoolPublicationEditWorkspace.FindRecoverableWorkspaces(profile, nextDate);
        Require(entries.Select(entry => entry.Scope).SequenceEqual([nextDate, first.Scope]) &&
            entries[0].UnsentDrafts.Single().Draft == dateOnlyChange &&
            entries[1].UnsentDrafts.Single() is { SubjectLabel: "物理", TargetLabel: "走班 A 组" } restored && restored.Draft == cleared &&
            restored.Baseline.EditIdentity == original.Original &&
            SchoolPublicationEditWorkspace.FindRecoverableWorkspaces(profile, nextDate with { BindingId = "rebound" }).Count == 0,
            "original binding restores unsent dates and labels, even if homework is cleared or only the materials date changed");

        string otherTarget = original.Original.WorkspaceIds.Single(id => id != original.TargetWorkspaceId);
        first.Stage(current, cleared with { TargetId = otherTarget }, "物理", "走班 B 组");
        first.Stage(current, draft, "物理", "走班 A 组");
        var pending = first.Queue(original with { RequestId = Guid.NewGuid() });
        var reopened = SchoolPublicationEditWorkspace.FindRecoverableWorkspaces(profile, nextDate)[1];
        Require(reopened.HasUnresolved && reopened.FindDraft(original.Original.PublicationId, original.TargetWorkspaceId)?.Draft == draft &&
            reopened.UnsentDrafts.Single().Draft.TargetId == otherTarget,
            "a pending result owns its exact target row without hiding another target's unsent draft");
        Require(!reopened.DiscardUnsentDraft(original.Original.PublicationId, original.TargetWorkspaceId) &&
            reopened.FindResult(original.Original.PublicationId, original.TargetWorkspaceId) is { State: SchoolPublicationEditState.Pending } stored &&
            SameFrozenRequest(stored.Operation, pending.Operation) &&
            reopened.FindDraft(original.Original.PublicationId, original.TargetWorkspaceId)?.Draft == draft,
            "discard refuses the frozen draft and keeps its original pending number and payload");

        reopened.Reject(pending.Operation.RequestId, "服务器版本发生冲突");
        var afterReject = SchoolPublicationEditWorkspace.FindRecoverableWorkspaces(profile, nextDate)[1];
        Require(!afterReject.HasUnresolved && afterReject.UnsentDrafts.Any(item => item.Draft == draft),
            "a rejected write leaves the changed draft discoverable for further editing");

        string publicationId = original.Original.PublicationId;
        Require(!afterReject.DiscardUnsentDraft(publicationId, "wrong-target") &&
            !afterReject.DiscardUnsentDraft("another-publication", original.TargetWorkspaceId),
            "discard matches both the original publication and destination exactly");
        Require(afterReject.DiscardUnsentDraft(publicationId, original.TargetWorkspaceId) &&
            !afterReject.DiscardUnsentDraft(publicationId, original.TargetWorkspaceId),
            "discard removes one unsent draft and can be repeated safely");

        var afterDiscard = SchoolPublicationEditWorkspace.FindRecoverableWorkspaces(profile, nextDate);
        var oldDate = afterDiscard[1];
        Require(oldDate.FindDraft(publicationId, original.TargetWorkspaceId) is null &&
            oldDate.UnsentDrafts.Single().Draft == (cleared with { TargetId = otherTarget }) &&
            afterDiscard[0].UnsentDrafts.Single().Draft == dateOnlyChange,
            "reopening after discard preserves the other destination and date drafts");
        Require(oldDate.FindResult(publicationId, original.TargetWorkspaceId) is { State: SchoolPublicationEditState.Rejected } rejected &&
            SameFrozenRequest(rejected.Operation, pending.Operation) &&
            oldDate.FindResult(publicationId, otherTarget) is { State: SchoolPublicationEditState.Saved, Receipt: not null } saved &&
            saved.Receipt.Matches(saved.Operation),
            "discard preserves the prior rejection and the other destination's verified receipt");
    }

    private static void CheckFaultTolerantDiscovery(SchoolPublicationVersion current, SchoolPublicationVersion next,
        SchoolEntryDraft draft, SchoolPublicationEditOperation original)
    {
        string profile = Path.Combine(Path.GetTempPath(), "Banjian.Checks", "school-edit-discovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var scope = original.Scope;
            var draftDate = scope.Date;
            var pendingDate = draftDate.AddDays(1);
            var corruptDate = draftDate.AddDays(2);
            var lockedDate = draftDate.AddDays(3);
            var corruptScope = scope with { Date = corruptDate };
            var lockedScope = scope with { Date = lockedDate };
            var pendingScope = scope with { Date = pendingDate };

            var draftWorkspace = new SchoolPublicationEditWorkspace(profile, scope);
            draftWorkspace.Stage(current, draft, "物理", "走班 A 组", persistImmediately: true);

            var pendingWorkspace = new SchoolPublicationEditWorkspace(profile, pendingScope);
            pendingWorkspace.Stage(next, draft, "物理", "走班 A 组", persistImmediately: true);
            var pendingRequest = original with { RequestId = Guid.NewGuid(), Scope = pendingScope, Original = next.EditIdentity! };
            pendingWorkspace.Queue(pendingRequest);

            string directory = Path.GetDirectoryName(Directory.GetFiles(profile,
                draftDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json", SearchOption.AllDirectories).Single())!;
            string corruptPath = Path.Combine(directory, corruptDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json");
            const string damaged = "{ not a private school edit journal";
            File.WriteAllText(corruptPath, damaged);

            string draftPath = Path.Combine(directory, draftDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json");
            string lockedPath = Path.Combine(directory, lockedDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json");
            string draftJson = File.ReadAllText(draftPath);
            File.WriteAllText(lockedPath, draftJson.Replace(
                draftDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                lockedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal));

            SchoolPublicationEditDiscovery discovery;
            using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                discovery = SchoolPublicationEditWorkspace.DiscoverRecoverableWorkspaces(profile, scope);
                Require(discovery.Workspaces.Select(item => item.Scope.Date).SequenceEqual([pendingDate, draftDate]),
                    "one corrupt and one locked date do not hide the healthy unsent draft and pending receipt");
                Require(discovery.Unreadable.Count == 2 &&
                    discovery.Unreadable.Single(item => item.Date == corruptDate) is { IsTransient: false } &&
                    discovery.Unreadable.Single(item => item.Date == lockedDate) is { IsTransient: true },
                    "corrupt JSON and a temporarily locked journal are reported per date with the right classification");
                Require(discovery.Workspaces.Single(item => item.Scope.Date == draftDate).UnsentDrafts.Single().Draft == draft &&
                    discovery.Workspaces.Single(item => item.Scope.Date == pendingDate).Results.Single().Operation.RequestId ==
                    pendingRequest.RequestId,
                    "the healthy draft and pending receipt remain discoverable and intact beside unreadable dates");
                Require(SchoolPublicationEditWorkspace.FindPendingWorkspace(profile, scope)?.Scope.Date == pendingDate &&
                    SchoolPublicationEditWorkspace.FindPendingWorkspaces(profile, scope).Single().Scope.Date == pendingDate &&
                    SchoolPublicationEditWorkspace.FindRecoverableWorkspaces(profile, scope).Count == 2,
                    "fault-tolerant pending and recovery lookup never hides a healthy date behind a corrupt or locked one");
                Require(File.ReadAllText(corruptPath) == damaged,
                    "discovery never deletes or rewrites a corrupt edit journal");

                var corruptCurrentEntries = BoardViewModel.ComposeSchoolEditEntries(corruptScope, null, discovery.Workspaces).ToArray();
                var lockedCurrentEntries = BoardViewModel.ComposeSchoolEditEntries(lockedScope, null, discovery.Workspaces).ToArray();
                Require(corruptCurrentEntries.Any(item => item.IsPending && item.Scope.Date == pendingDate) &&
                    corruptCurrentEntries.Any(item => !item.IsPending && item.Scope.Date == draftDate) &&
                    lockedCurrentEntries.Any(item => item.IsPending && item.Scope.Date == pendingDate) &&
                    lockedCurrentEntries.Any(item => !item.IsPending && item.Scope.Date == draftDate),
                    "healthy draft and pending receipt stay listed when the current board date is the corrupt or locked date");
                Require(BoardViewModel.ResolveSchoolEditWorkspace(pendingScope, null, discovery.Workspaces)?.Scope.Date == pendingDate &&
                    BoardViewModel.ResolveSchoolEditWorkspace(scope, null, discovery.Workspaces)?.Scope.Date == draftDate,
                    "a healthy recovery stays selectable and openable even when the current-date workspace is unavailable");
            }

            var recovered = SchoolPublicationEditWorkspace.DiscoverRecoverableWorkspaces(profile, corruptScope);
            Require(recovered.Unreadable.Single().Date == corruptDate && recovered.Unreadable.Single().IsTransient == false,
                "after the transient lock is released only the corrupt date remains unreadable");
            Require(recovered.Workspaces.Any(item => item.Scope.Date == lockedDate && item.UnsentDrafts.Count == 1),
                "releasing the FileShare.None lock recovers the previously locked date in place");
            var reopenedLocked = new SchoolPublicationEditWorkspace(profile, lockedScope);
            Require(reopenedLocked.UnsentDrafts.Single().Draft == draft,
                "the recovered locked date reopens with its original unsent draft");
            Require(File.ReadAllText(corruptPath) == damaged,
                "the corrupt journal bytes remain untouched across rescans");
        }
        finally
        {
            if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
        }
    }

    private static bool SameFrozenRequest(SchoolPublicationEditOperation actual, SchoolPublicationEditOperation expected) =>
        actual.RequestId == expected.RequestId && actual.Scope == expected.Scope && actual.Original == expected.Original &&
        actual.TargetWorkspaceId == expected.TargetWorkspaceId && actual.Content == expected.Content &&
        actual.ClearNoHomeworkTitle == expected.ClearNoHomeworkTitle && actual.DueAt == expected.DueAt &&
        actual.IncludeDueAt == expected.IncludeDueAt && JsonElement.DeepEquals(actual.ContentJson, expected.ContentJson);

    private static SchoolPublicationEditReceipt ReceiptOf(SchoolPublicationEditOperation operation) =>
        new(operation.RequestId.ToString("N"), operation.Original.PublicationId, "local-fork", operation.Original.Revision,
            2, operation.Scope.BindingId, operation.Scope.SchoolId, operation.Scope.TermId, operation.Scope.ClassId,
            operation.Scope.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), operation.Original.SubjectId, operation.TargetWorkspaceId);

    private static void Expect<T>(Action action, string check) where T : Exception
    {
        try { action(); }
        catch (T) { Console.WriteLine("PASS " + check); return; }
        throw new InvalidOperationException(check);
    }

    private static void ExpectStorageFailure(Action action, string check)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("PASS " + check);
            return;
        }
        throw new InvalidOperationException(check);
    }

    private static void Require(bool condition, string check)
    {
        if (!condition) throw new InvalidOperationException(check);
        Console.WriteLine("PASS " + check);
    }
}
