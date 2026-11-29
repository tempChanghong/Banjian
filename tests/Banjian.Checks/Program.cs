using Banjian.Core;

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

    Require(BoardLayout.Calculate(1600, 900, false, 0, false).Columns == 3, "wide board uses three columns");
    Require(BoardLayout.Calculate(1150, 720, false, 0, false).Columns == 2, "narrow board uses two readable columns");
    Require(BoardLayout.Calculate(1520, 880, true, 0, false).Split, "wide editor retains a two-column board");
    Require(!BoardLayout.Calculate(1280, 720, true, 0, false).Split, "1080p at 150% uses full-width entry");
    Require(BoardLayout.Calculate(1800, 880, true, 240, true) is { Split: false, KeyboardInset: 240 },
        "the keyboard inset stays active when the editor switches to full width");

    Console.WriteLine("PASS: classroom drafts, original receipts, scope, interruption and layout.");
}
finally
{
    // The OS names the isolated directory. Delete only the paths created by this test.
    if (Directory.Exists(profile))
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(profile, "boards"))) File.Delete(file);
        Directory.Delete(Path.Combine(profile, "boards"));
        File.Delete(Path.Combine(profile, "trial-receipts.json"));
        Directory.Delete(profile);
    }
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
