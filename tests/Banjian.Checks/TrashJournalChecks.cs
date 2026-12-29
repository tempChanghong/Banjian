using Banjian.Core;

internal static class TrashJournalChecks
{
    internal static void Run(string profile)
    {
        var origin = new Uri("https://school.invalid/");
        DateOnly date = new(2026, 12, 29);
        SchoolEntryScope scope = new(origin.AbsoluteUri, "school", "term", "screen", "class", date);
        var journal = new TrashJournal(profile, scope);
        TrashOperation operation = new(Guid.NewGuid(), scope, "class", "math", "first", 4, null);
        journal.Begin(operation);
        var reopened = new TrashJournal(profile, scope with { Date = date.AddDays(1) });
        Check(reopened.Pending == operation && new TrashJournal(profile, scope with { BindingId = "other" }).Pending is null);
        bool blocked = false;
        try { reopened.Begin(operation with { RequestId = Guid.NewGuid() }); }
        catch (InvalidOperationException) { blocked = true; }
        Check(blocked);
        var now = new DateTimeOffset(2026, 12, 29, 23, 59, 0, TimeSpan.FromHours(8));
        reopened.Finish(operation, new("trash", "first", 5, 5, now.AddMinutes(1)), date);

        SchoolAssignment Row(string id, int revision) => new(id, "math", "数学", "练习", "正文", "", null,
            "", "直尺", date, "", now)
        {
            Publication = new(id, "math", date, "school", "screen", ["class"], revision) { Origin = origin }
        };
        var board = new SchoolBoardSnapshot(date, [Row("first", 4), Row("second", 1)], [], now, null)
        {
            Preparations = [new("first", date, date.AddDays(1), "数学", "", "直尺")],
            AssignmentTargets = new Dictionary<string, string[]> { ["first"] = ["class"], ["second"] = ["class"] }
        };
        var after = new TrashJournal(profile, scope);
        var filtered = after.Filter(board);
        Check(filtered.Assignments is [{ Id: "second" }] && !filtered.AssignmentTargets.ContainsKey("first") &&
            filtered.Preparations.Count == 0);
        Check(after.Filter(board with { Date = date.AddDays(1), Assignments = [] }).Preparations.Count == 0);
        Check(after.Filter(board with { Assignments = [Row("first", 6)], Preparations = [] }).Assignments.Length == 1);
        Check(new TrashJournal(profile, scope with { TermId = "other" }).Filter(board).Assignments.Length == 2);
        var collision = operation with { RequestId = Guid.NewGuid(), PublicationId = "second", Revision = 1 };
        after.Begin(collision);
        after.MarkRequestConflict(collision);
        var pending = new TrashJournal(profile, scope);
        Check(pending.RequestConflict && pending.Pending == collision);
        blocked = false;
        try { pending.Finish(collision, new("trash-2", "second", 2, 2, now.AddMinutes(1)), date); }
        catch (InvalidDataException) { blocked = true; }
        Check(blocked && !pending.IsRemoved("second", date, 1));
        pending.Finish(collision, null, date);
        var next = new TrashJournal(profile, scope);
        Check(!next.RequestConflict && next.Pending is null && next.IsRemoved("first", date, 4));
        Console.WriteLine("PASS Trash number conflicts survive restart and end only with manual resolution");
        Console.WriteLine("PASS Trash receipt isolation, stale-board filtering, same-subject peers and restored revisions");
    }

    private static void Check(bool valid)
    {
        if (!valid) throw new InvalidOperationException("Unexpected trash journal state.");
    }
}
