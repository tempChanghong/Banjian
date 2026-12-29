using Banjian.Core;
using System.Security.Cryptography;
using System.Text.Json;

string profile = Path.Combine(Path.GetTempPath(), "Banjian.Checks", Guid.NewGuid().ToString("N"));
try
{
    var scope = new BoardScope("front", "school", "term", new(2026, 11, 30));
    Subject[] subjects =
    [
        new("chinese", "语文", "class", "高二 4 班"),
        new("math", "数学", "class", "高二 4 班"),
        new("english", "英语", "class", "高二 4 班"),
        new("physics", "物理", "course", "物理 A 组")
    ];
    var transport = new ProbeTransport(new TrialTransport(profile));
    HomeworkWorkspace Open(BoardScope owner) => new(profile, owner, subjects, transport);
    var board = Open(scope);

    foreach (Subject subject in subjects) board.StageText(subject.Id, subject.Name + "原草稿");
    board.FlushDrafts();
    board = Open(scope);
    Require(board.Drafts.Count == 4 && board.Drafts.Single(item => item.SubjectId == "physics").TargetId == "course",
        "all original drafts reopen with the exact course group");
    Require(Open(scope with { BindingId = "rear" }).Drafts.Count == 0 &&
            Open(scope with { Date = scope.Date.AddDays(1) }).Drafts.Count == 0, "screen and date isolate drafts");

    board.Submit();
    Require(transport.Writes == 4 && board.CurrentResults.Count(item => item.Confirmed) == 3 && board.HasPending,
        "one four-subject operation records its partial result");
    Publication pending = board.CurrentResults.Single(item => !item.Confirmed);
    Require(!board.Drafts.Any() && pending.Entry.Text == "物理原草稿", "uncertain payload is preserved independently of drafts");

    board = Open(scope);
    Require(board.ShowResults && board.CurrentResults.Single(item => !item.Confirmed).RequestId == pending.RequestId,
        "reopening preserves the original pending ID");
    RequireThrows<InvalidOperationException>(() => board.Submit(), "another submit is blocked while the result is unresolved");
    RequireThrows<InvalidOperationException>(() => board.Finish(), "the pending result stays recoverable");
    Require(!Open(scope with {BindingId = "rear"}).Verify(pending.RequestId) && transport.Reads == 0,
        "another screen cannot query the pending operation");

    transport.ReplaceLookup = receipt => receipt is null ? null : receipt with {Scope = receipt.Scope with {BindingId = "rear"}};
    Require(!board.Verify(pending.RequestId) && board.HasPending && transport.Writes == 4,
        "stale or wrong-scope evidence cannot close the pending operation");
    transport.ReplaceLookup = _ => null;
    Require(!board.Verify(pending.RequestId) && board.HasPending && transport.Writes == 4,
        "an unanswered lookup does not submit or mark the operation complete");
    transport.ReplaceLookup = null;
    Require(board.Verify(pending.RequestId) && transport.Requested.Last() == (scope, pending.RequestId) &&
            transport.Writes == 4 && !board.HasPending, "only an exact read confirms the operation without replay");
    board.Finish();
    board = Open(scope);
    Require(!board.ShowResults && board.Publications.Count(item => item.Confirmed) == 4, "completed receipts survive restart");
    board.StageText("math", "下一批");
    board.Submit();
    Require(board.CurrentResults.Count() == 1 && board.Publications.Count == 5, "a new submission keeps older published assignments");

    var crashScope = scope with {BindingId = "crash-isolated"};
    var interrupted = Open(crashScope);
    interrupted.StageText("chinese", "写入前已经保存编号");
    transport.FailWrite = true;
    RequireThrows<IOException>(() => interrupted.Submit(), "a simulated interruption interrupts submission");
    interrupted = Open(crashScope);
    Require(interrupted.ShowResults && interrupted.HasPending && !interrupted.Verify(interrupted.CurrentResults.Single().RequestId),
        "interruption before delivery is still unknown on reopen");
    transport.FailWrite = false;
    Require(transport.Writes == 6, "read-only recovery does not submit a second attempt");

    var liveScope = new SchoolEntryScope("https://localhost/", "school", "term", "front", "class", scope.Date);
    var math = new SchoolEntryChoice("math", "数学", "class", "高二 4 班", false);
    var physics = new SchoolEntryChoice("physics", "物理", "course", "物理 A 组", true);
    var mathDraft = new SchoolEntryDraft("math", "class", " 数学原稿 ", "", "", "");
    var physicsDraft = new SchoolEntryDraft("physics", "course", "物理原稿", "", "", "");
    var localProfile = Path.Combine(profile, "local-draft-intent");
    var localBook = new SchoolEntryWorkspace(localProfile, liveScope);
    localBook.Stage(mathDraft, math, credential: 1, localOnly: true);
    localBook.Stage(physicsDraft, physics, credential: 1);
    localBook.Flush();
    localBook = new(localProfile, liveScope);
    RequireThrows<InvalidDataException>(() => localBook.Queue(math), "an undisplayed local draft cannot enter the ordinary queue");
    RequireThrows<InvalidDataException>(() => localBook.Display(math, 2), "a different credential cannot expose the old draft");
    localBook.ConfirmDestination(math, 2);
    localBook.Display(math, 2);
    localBook.Withdraw(localBook.Displays.Single());
    var revised = mathDraft with { Body = "核对后又修改" };
    localBook.Stage(revised, math, credential: 2);
    RequireThrows<InvalidDataException>(() => localBook.Queue(math, mathDraft), "withdrawal and revision invalidate the reviewed text");
    Require(localBook.Results.Count == 0 && localBook.Queue(physics).Draft == physicsDraft,
        "local protection creates no request and leaves other destinations independent");
    var approved = localBook.Queue(math, revised);
    localBook.Begin(approved.RequestId);
    localBook.Accept(approved.RequestId);
    Require(new SchoolEntryWorkspace(localProfile, liveScope).Destination(math) is null,
        "acceptance retires the matching draft intent");
    var live = new SchoolEntryWorkspace(profile, liveScope);
    live.Stage(mathDraft);
    live.Stage(physicsDraft with { Body = "", Optional = "还没填完正文" });
    var queued = live.Queue(math);
    live = new(profile, liveScope);
    Require(live.Results.Single().RequestId == queued.RequestId && live.Drafts.Count == 2,
        "live queue persists one request while retaining all local drafts");
    RequireThrows<InvalidDataException>(() => live.Queue(math), "live queue cannot allocate another ID while one is unresolved");
    live.Begin(queued.RequestId);
    live.Accept(queued.RequestId);
    Require(live.Drafts.Single().SubjectId == physics.SubjectId, "accepting a publication only clears the exact submitted draft");

    var previousScope = liveScope with { Date = liveScope.Date.AddDays(-1) };
    var oldPending = new SchoolEntryOperation(Guid.NewGuid(), mathDraft with { Body = "数学旧提交" }, math, SchoolEntryState.Pending);
    var oldUnsent = new SchoolEntryOperation(Guid.NewGuid(), physicsDraft, physics, SchoolEntryState.Unsent);
    var state = new SchoolEntryStateFile(previousScope, [mathDraft, physicsDraft], [oldPending, oldUnsent]);
    string key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(previousScope)));
    string oldPath = Path.Combine(profile, "school-homework", key + ".json");
    File.WriteAllBytes(oldPath, JsonSerializer.SerializeToUtf8Bytes(state, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    live = new(profile, previousScope);
    live.Accept(oldPending.RequestId, recovered: true);
    Require(live.HasUnresolved && live.Results.Any(item => item.RequestId == oldUnsent.RequestId && item.State == SchoolEntryState.Unsent) &&
        live.Drafts.Any(item => item == mathDraft), "legacy unsent operations keep their original IDs and lookup preserves a newer draft");

    var recoveryProfile = Path.Combine(profile, "discovery");
    foreach (var other in new[] { previousScope, previousScope with { SchoolId = "other" }, previousScope with { ClassId = "other" },
        previousScope with { TermId = "other" }, previousScope with { BindingId = "other" },
        previousScope with { Origin = "https://other/" }, liveScope })
    {
        var file = new SchoolEntryWorkspace(recoveryProfile, other);
        file.Stage(physicsDraft, physics);
        file.Flush();
    }
    var directory = Path.Combine(recoveryProfile, "school-homework");
    File.WriteAllText(Path.Combine(directory, new string('A', 64) + ".json"), "{");
    File.Copy(Path.Combine(directory, key + ".json"), Path.Combine(directory, new string('B', 64) + ".json"));
    var discovered = SchoolEntryWorkspace.DiscoverOtherDates(recoveryProfile, liveScope).Single();
    Require(discovered.Scope == previousScope && discovered.DraftLabels.Single() == physics,
        "discovery relaxes only the date, ignores corrupt or misnamed files and retains original group labels");
    var prior = new SchoolEntryWorkspace(recoveryProfile, previousScope);
    prior.Stage(physicsDraft with { Body = "" }, physics);
    prior.Flush();
    Require(!SchoolEntryWorkspace.DiscoverOtherDates(recoveryProfile, liveScope).Any() &&
        new SchoolEntryWorkspace(recoveryProfile, previousScope).DraftLabels.Count == 0,
        "clearing the draft removes the recovery and its label");

    // Per-destination isolation: an unresolved operation for one destination must not block queueing or saving another destination.
    var isoScope = liveScope with { Date = liveScope.Date.AddDays(-2) };
    var chinese = new SchoolEntryChoice("chinese", "语文", "class", "高二 4 班", false);
    var iso = new SchoolEntryWorkspace(profile, isoScope);
    iso.Stage(mathDraft);
    iso.Stage(new SchoolEntryDraft("chinese", "class", "语文正常作业", "", "", ""));
    var mathOp = iso.Queue(math);
    iso.Begin(mathOp.RequestId);
    Require(iso.HasUnresolvedFor(math) && !iso.HasUnresolvedFor(chinese),
        "unresolved live operation is isolated to its affected destination");
    RequireThrows<InvalidDataException>(() => iso.Queue(math),
        "same pending destination still refuses duplicate queue");
    var chineseOp = iso.Queue(chinese);
    iso.Begin(chineseOp.RequestId);
    iso.Accept(chineseOp.RequestId);
    var reloadedIso = new SchoolEntryWorkspace(profile, isoScope);
    Require(reloadedIso.Results.Any(item => item.RequestId == mathOp.RequestId && item.State == SchoolEntryState.Pending) &&
        reloadedIso.Results.Any(item => item.RequestId == chineseOp.RequestId && item.State == SchoolEntryState.Saved) &&
        reloadedIso.Drafts.Single() == mathDraft,
        "independent subject saves cleanly while preserving unresolved destination draft and original ID across reload");

    Require(BoardLayout.Calculate(1600, 900, false, 0, false).Columns == 3, "wide board uses three columns");
    Require(BoardLayout.Calculate(1150, 720, false, 0, false).Columns == 2, "narrow board uses two readable columns");
    Require(BoardLayout.Calculate(1520, 880, true, 0, false).Split, "wide editor retains a two-column board");
    Require(!BoardLayout.Calculate(1280, 720, true, 0, false).Split, "1080p at 150% uses full-width entry");
    Require(BoardLayout.Calculate(1800, 880, true, 240, true) is { Split: false, KeyboardInset: 240 },
        "the keyboard inset stays active when the editor switches to full width");

    TrashJournalChecks.Run(profile);
    WindowBoundsFitChecks.Run();
    StudyEditSessionChecks.Run();
    TouchKeyboardChecks.Run();
    StartupPresetChecks.Run();
    HomeworkDeadlineChecks.Run();
    await SchoolReadChecks.RunAsync();
    NoticeRefreshScheduleChecks.Run();
    TextEditingChecks.Run(profile);

    Console.WriteLine("PASS: classroom drafts, original receipts, scope, interruption, layout, fault-tolerant recovery timing and school board reads.");
}
finally
{
    // The OS names the isolated directory. Delete only the profile this test created.
    try
    {
        if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
    }
    catch (IOException) { }
    catch (UnauthorizedAccessException) { }
}

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}

static void RequireThrows<T>(Action action, string description) where T : Exception
{
    try { action(); }
    catch (T) { Console.WriteLine("PASS " + description); return; }
    throw new InvalidOperationException(description);
}

sealed class ProbeTransport(IHomeworkTransport inner) : IHomeworkTransport
{
    public int Writes { get; private set; }
    public int Reads => Requested.Count;
    public bool FailWrite { get; set; }
    public Func<Publication?, Publication?>? ReplaceLookup { get; set; }
    public List<(BoardScope, Guid)> Requested { get; } = [];

    public Publication? Submit(Publication request)
    {
        Writes++;
        if (FailWrite) throw new IOException("Simulated interruption.");
        return inner.Submit(request);
    }

    public Publication? Find(BoardScope scope, Guid request)
    {
        Requested.Add((scope, request));
        Publication? receipt = inner.Find(scope, request);
        return ReplaceLookup is null ? receipt : ReplaceLookup(receipt);
    }
}
