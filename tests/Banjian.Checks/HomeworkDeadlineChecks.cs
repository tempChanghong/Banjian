using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Banjian.Core;

internal static class HomeworkDeadlineChecks
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static void Run()
    {
        string profile = Path.Combine(Path.GetTempPath(), "Banjian.Checks", "deadline-" + Guid.NewGuid().ToString("N"));
        try
        {
            CheckSanitize();
            CheckResolve();
            CheckHelpers();
            CheckDraftChanges();
            CheckLegacySchoolEntryWorkspace(profile);
            CheckLegacySchoolEntryContextCache(profile);
            CheckLegacyLocalBoardEdits(profile);
            CheckLegacySchoolPublicationEditWorkspace(profile);
        }
        finally
        {
            try
            {
                if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void CheckSanitize()
    {
        var defaults = HomeworkQuickDeadlines.Sanitize(null);
        Require(defaults.Length == 5 && !ReferenceEquals(defaults, HomeworkQuickDeadlines.Defaults) &&
            defaults[0] == new HomeworkQuickDeadline("明早 7:30", "07:30", DayOffset: 1) &&
            defaults[4] == new HomeworkQuickDeadline("下周一 7:30", "07:30", DateRule: "next-weekday", Weekday: 1),
            "sanitize returns a fresh copy of the five shared defaults");

        var custom = HomeworkQuickDeadlines.Sanitize(Json("""
            [
              {"label":" 明早 ","time":" 07:30 ","dateRule":"relative","dayOffset":1},
              {"label":"下周三 7:30","time":"07:30","dateRule":"next-weekday","weekday":3}
            ]
            """));
        Require(custom.Length == 2 &&
            custom[0] == new HomeworkQuickDeadline("明早", "07:30", DayOffset: 1) &&
            custom[1] == new HomeworkQuickDeadline("下周三 7:30", "07:30", DateRule: "next-weekday", Weekday: 3),
            "sanitize trims labels and times and keeps both date rules");

        var eight = HomeworkQuickDeadlines.Sanitize(JsonSerializer.SerializeToElement(
            Enumerable.Range(0, 8).Select(index => new { label = "快捷" + index, time = "07:30", dayOffset = 0 }).ToArray()));
        Require(eight.Length == 8 && eight[7].Label == "快捷7" && eight[7].DayOffset == 0,
            "eight custom quick deadlines are the accepted upper boundary");

        foreach (string invalid in new[]
        {
            "[]",
            """[{"label":"x","time":"7:30","dayOffset":1}]""",
            """[{"label":"x","time":"24:00","dayOffset":1}]""",
            """[{"label":"x","time":"07:60","dayOffset":1}]""",
            """[{"label":"x","time":"07:30","dayOffset":15}]""",
            """[{"label":"x","time":"07:30","dayOffset":1.5}]""",
            """[{"label":"x","time":"07:30"}]""",
            """[{"label":"","time":"07:30","dayOffset":1}]""",
            """[{"label":"12345678901234567","time":"07:30","dayOffset":1}]""",
            """[{"label":"x","time":"07:30","dateRule":"next-weekday","weekday":7}]""",
            """[{"label":"x","time":"07:30","dateRule":"next-weekday"}]""",
            """[{"label":"x","time":"07:30","dateRule":"next-weekday","weekday":1.5}]""",
        })
        {
            Require(HomeworkQuickDeadlines.Sanitize(Json(invalid)).SequenceEqual(HomeworkQuickDeadlines.Defaults),
                "an invalid quick-deadline list falls back to the shared defaults: " + invalid);
        }

        var nine = HomeworkQuickDeadlines.Sanitize(JsonSerializer.SerializeToElement(
            Enumerable.Range(0, 9).Select(index => new { label = "快捷" + index, time = "07:30", dayOffset = 0 }).ToArray()));
        Require(nine.SequenceEqual(HomeworkQuickDeadlines.Defaults), "nine quick deadlines exceed the upper boundary");
        Require(HomeworkQuickDeadlines.Sanitize(Json("""{"label":"x"}""")).SequenceEqual(HomeworkQuickDeadlines.Defaults),
            "a non-array quick-deadline value falls back to the shared defaults");
    }

    private static void CheckResolve()
    {
        TimeSpan school = TimeSpan.FromHours(8);
        var now = new DateTimeOffset(2030, 11, 30, 23, 30, 0, TimeSpan.Zero);
        var morning = HomeworkQuickDeadlines.Resolve(new("明早 7:30", "07:30", DayOffset: 1), now);
        Require(morning == new DateTimeOffset(2030, 12, 2, 7, 30, 0, school) && morning.Offset == school,
            "a UTC evening resolves against the next local +08:00 date");

        var afterTomorrow = HomeworkQuickDeadlines.Resolve(new("后早 7:30", "07:30", DayOffset: 2), now);
        Require(afterTomorrow == new DateTimeOffset(2030, 12, 3, 7, 30, 0, school),
            "dayOffset two counts from the local school date");

        var today = HomeworkQuickDeadlines.Resolve(new("今天 18:00", "18:00", DayOffset: 0), now);
        Require(today == new DateTimeOffset(2030, 12, 1, 18, 0, 0, school),
            "dayOffset zero remains on the local school date even after the preset time has passed");

        var monday = new DateTimeOffset(2024, 1, 1, 10, 0, 0, school);
        var nextMonday = HomeworkQuickDeadlines.Resolve(
            new("下周一 7:30", "07:30", DateRule: "next-weekday", Weekday: 1), monday);
        Require(nextMonday == new DateTimeOffset(2024, 1, 8, 7, 30, 0, school),
            "a next-weekday preset on the same weekday moves a full seven days ahead");

        var wednesday = HomeworkQuickDeadlines.Resolve(
            new("下周三 7:30", "07:30", DateRule: "next-weekday", Weekday: 3), monday);
        Require(wednesday == new DateTimeOffset(2024, 1, 3, 7, 30, 0, school),
            "a next-weekday preset finds the following matching weekday");

        var utcMonday = new DateTimeOffset(2024, 1, 1, 0, 30, 0, TimeSpan.Zero);
        Require(HomeworkQuickDeadlines.Resolve(
                new("下周一 7:30", "07:30", DateRule: "next-weekday", Weekday: 1), utcMonday) ==
            new DateTimeOffset(2024, 1, 8, 7, 30, 0, school),
            "next-weekday evaluates the weekday in the +08:00 school clock");
    }

    private static void CheckHelpers()
    {
        TimeSpan school = TimeSpan.FromHours(8);
        var expected = new DateTimeOffset(2030, 12, 1, 7, 30, 0, school);
        Require(HomeworkQuickDeadlines.TryParseDueAt("2030-12-01T07:30:00+08:00", out var parsed) && parsed == expected,
            "an explicit +08:00 timestamp parses exactly");
        Require(HomeworkQuickDeadlines.TryParseDueAt("2030-11-30T23:30:00Z", out var utc) && utc == expected,
            "a UTC timestamp parses to the same instant");
        Require(HomeworkQuickDeadlines.TryParseDueAt("2030-12-01T07:30:00", out var wallClock) && wallClock == expected,
            "a timestamp without an offset uses the school clock instead of the machine time zone");
        Require(!HomeworkQuickDeadlines.TryParseDueAt("07:30", out _) &&
                !HomeworkQuickDeadlines.TryParseDueAt("2030-12-01", out _) &&
                !HomeworkQuickDeadlines.TryParseDueAt("0001-01-01T00:00:00", out _) &&
                !HomeworkQuickDeadlines.TryParseDueAt("9999-12-31T23:30:00Z", out _),
            "Partial dates and times outside the school clock range cannot silently become deadlines");
        Require(!HomeworkQuickDeadlines.TryParseDueAt("1999-12-31T23:00:00Z", out _) &&
            !HomeworkQuickDeadlines.TryParseDueAt("not a timestamp", out _) &&
            !HomeworkQuickDeadlines.TryParseDueAt(" ", out _),
            "invalid or pre-2000 timestamps are rejected");

        Require(HomeworkQuickDeadlines.FormatUtcIso(expected) == "2030-11-30T23:30:00.0000000+00:00",
            "UTC ISO formatting is stable and offset-free at the end of the school day");
        Require(HomeworkQuickDeadlines.NormalizeDueAt(" 2030-12-01T07:30:00+08:00 ") ==
                HomeworkQuickDeadlines.FormatUtcIso(expected) &&
            HomeworkQuickDeadlines.NormalizeDueAt("  ") == "" &&
            HomeworkQuickDeadlines.NormalizeDueAt("bad") == "bad",
            "due-at normalization freezes valid values and preserves invalid text for validation");
        Require(HomeworkQuickDeadlines.AreEqual("2030-12-01T07:30:00+08:00", "2030-11-30T23:30:00Z") &&
            HomeworkQuickDeadlines.AreEqual("", null) &&
            HomeworkQuickDeadlines.AreEqual("bad", "bad") &&
            !HomeworkQuickDeadlines.AreEqual("bad", "other"),
            "string due-at comparison is semantic for timestamps and ordinal for unknown text");
        Require(HomeworkQuickDeadlines.AreEqual((DateTimeOffset?)expected, "2030-11-30T23:30:00Z") &&
            HomeworkQuickDeadlines.AreEqual((DateTimeOffset?)null, "") &&
            !HomeworkQuickDeadlines.AreEqual((DateTimeOffset?)null, "2030-12-01T07:30:00+08:00"),
            "baseline due-at comparison handles same instants, empty values and cleared values");
        Require(HomeworkQuickDeadlines.FormatDisplay(expected) == "12 月 1 日 07:30" &&
            HomeworkQuickDeadlines.FormatDisplay("2030-11-30T23:30:00Z") == "12 月 1 日 07:30" &&
            HomeworkQuickDeadlines.FormatDisplay("bad") == "",
            "display formatting uses the +08:00 school clock and ignores invalid values");
    }

    private static void CheckDraftChanges()
    {
        var changedAt = new DateTimeOffset(2030, 11, 30, 8, 0, 0, TimeSpan.FromHours(8));
        var baseline = new SchoolPublicationVersion(3, "标题", "正文", "", "", null, "", null,
            changedAt, "老师", "CURRENT", false);
        var draft = new SchoolEntryDraft("math", "class", "正文", "", "", "");
        Require(!SchoolPublicationEditWorkspace.HasDraftChanges(baseline, draft),
            "an unchanged publication with no deadline reports no draft changes");

        var set = draft with { DueAt = "2030-12-01T07:30:00+08:00" };
        Require(SchoolPublicationEditWorkspace.HasDraftChanges(baseline, set),
            "setting only a deadline is a meaningful draft change");

        var withDue = baseline with { DueAt = new DateTimeOffset(2030, 12, 1, 7, 30, 0, TimeSpan.FromHours(8)) };
        Require(SchoolPublicationEditWorkspace.HasDraftChanges(withDue,
                draft with { DueAt = "2030-12-02T07:30:00+08:00" }),
            "modifying only a deadline is a meaningful draft change");
        Require(SchoolPublicationEditWorkspace.HasDraftChanges(withDue, draft),
            "clearing only a deadline is a meaningful draft change");
        Require(!SchoolPublicationEditWorkspace.HasDraftChanges(withDue,
                draft with { DueAt = "2030-11-30T23:30:00Z" }),
            "the same deadline instant in another offset is not a draft change");
    }

    private static void CheckLegacySchoolEntryWorkspace(string profile)
    {
        var missingScope = new SchoolEntryScope("https://localhost/", "school", "term", "front", "class",
            new DateOnly(2030, 12, 1));
        WriteLegacyEntryWorkspace(profile, missingScope, explicitNull: false);
        var missing = new SchoolEntryWorkspace(profile, missingScope);
        Require(missing.Drafts.Count == 1 && missing.Results.Count == 1 &&
            string.IsNullOrEmpty(missing.Drafts[0].DueAt) && string.IsNullOrEmpty(missing.Results[0].Draft.DueAt),
            "a legacy entry journal without DueAt loads without treating the draft as invalid");

        var nullScope = new SchoolEntryScope("https://localhost/", "school", "term", "front", "class",
            new DateOnly(2030, 12, 2));
        WriteLegacyEntryWorkspace(profile, nullScope, explicitNull: true);
        var explicitNull = new SchoolEntryWorkspace(profile, nullScope);
        Require(explicitNull.Drafts.Single().DueAt is null && explicitNull.Results.Single().Draft.DueAt is null,
            "an entry journal with an explicit null DueAt loads without error");
    }

    private static void CheckLegacySchoolEntryContextCache(string profile)
    {
        var session = new SchoolScreenSession("token", "front", "school", "高二 4 班");
        var context = new SchoolEntryContext("school", "term", "front", "class", 7, [])
        {
            QuickDeadlines = [new("自定义", "21:00", DayOffset: 0)]
        };
        SchoolEntryContextCache.Save(profile, "https://localhost/", session, context);
        string path = Directory.GetFiles(profile, "targets-*.json", SearchOption.AllDirectories).Single();

        RewriteQuickDeadlines(path, explicitNull: false);
        var missing = SchoolEntryContextCache.Load(profile, "https://localhost/", session);
        Require(missing is not null && missing.QuickDeadlines is { Length: 5 } &&
            missing.QuickDeadlines.SequenceEqual(HomeworkQuickDeadlines.Defaults),
            "a cached target list without QuickDeadlines falls back to the shared defaults");

        RewriteQuickDeadlines(path, explicitNull: true);
        var explicitNull = SchoolEntryContextCache.Load(profile, "https://localhost/", session);
        Require(explicitNull is not null && explicitNull.QuickDeadlines is { Length: 5 } &&
            explicitNull.QuickDeadlines.SequenceEqual(HomeworkQuickDeadlines.Defaults),
            "a cached target list with an explicit null QuickDeadlines is repaired on load");
    }

    private static void CheckLegacyLocalBoardEdits(string profile)
    {
        var choice = new SchoolEntryChoice("math", "数学", "class", "高二 4 班", false);
        var missingDate = new DateOnly(2030, 12, 1);
        WriteLocalBoardEdits(profile, missingDate, includeDueAt: false, dueAt: null);
        var missing = new LocalBoardEdits(profile, missingDate, preview: false);
        Require(missing.DraftFor(choice) is { } missingDraft && string.IsNullOrEmpty(missingDraft.DueAt),
            "a legacy local card edit without DueAt loads without error");

        var nullDate = new DateOnly(2030, 12, 2);
        WriteLocalBoardEdits(profile, nullDate, includeDueAt: true, dueAt: null);
        var explicitNull = new LocalBoardEdits(profile, nullDate, preview: false);
        Require(explicitNull.DraftFor(choice)?.DueAt is null,
            "a local card edit with an explicit null DueAt loads without error");

        var stagedDate = new DateOnly(2030, 12, 3);
        var staged = new LocalBoardEdits(profile, stagedDate, preview: false);
        var localDraft = new SchoolEntryDraft("math", "class", "正文", "", "", "",
            " 2030-12-01T07:30:00+08:00 ");
        staged.Stage(localDraft);
        Require(staged.DraftFor(choice)?.DueAt == HomeworkQuickDeadlines.FormatUtcIso(
                new DateTimeOffset(2030, 12, 1, 7, 30, 0, TimeSpan.FromHours(8))),
            "staging a local card edit freezes its deadline to UTC ISO");

        var appliedDate = new DateOnly(2030, 12, 4);
        var applied = new LocalBoardEdits(profile, appliedDate, preview: false);
        applied.Apply(localDraft);
        Require(applied.DraftFor(choice) is null &&
            applied.AppliedFor(choice)?.DueAt == HomeworkQuickDeadlines.FormatUtcIso(
                new DateTimeOffset(2030, 12, 1, 7, 30, 0, TimeSpan.FromHours(8))),
            "applying a local card edit freezes its deadline to UTC ISO");
    }

    private static void CheckLegacySchoolPublicationEditWorkspace(string profile)
    {
        var missingScope = new SchoolEntryScope("https://localhost/", "school", "term", "front", "class",
            new DateOnly(2030, 12, 1));
        WriteLegacySchoolEditWorkspace(profile, missingScope, explicitNull: false);
        var missing = new SchoolPublicationEditWorkspace(profile, missingScope);
        var missingDraft = missing.Drafts.Single();
        Require(string.IsNullOrEmpty(missingDraft.Draft.DueAt) && missing.UnsentDrafts.Count == 1,
            "a legacy school edit draft without DueAt loads and remains recoverable");

        var missingIdentity = missingDraft.Baseline.EditIdentity!;
        var legacyOperation = new SchoolPublicationEditOperation(Guid.NewGuid(), missingScope, missingIdentity,
            missingDraft.Draft.TargetId, missingDraft.Draft.Body, JsonSerializer.SerializeToElement(new { }))
        {
            IncludeDueAt = false,
            DueAt = "not-a-timestamp"
        };
        Require(missing.Queue(legacyOperation).State == SchoolPublicationEditState.Pending,
            "a legacy frozen edit ignores the new deadline field instead of changing its payload hash");

        var nullScope = new SchoolEntryScope("https://localhost/", "school", "term", "front", "class",
            new DateOnly(2030, 12, 2));
        WriteLegacySchoolEditWorkspace(profile, nullScope, explicitNull: true);
        var explicitNull = new SchoolPublicationEditWorkspace(profile, nullScope);
        var nullDraft = explicitNull.Drafts.Single();
        Require(nullDraft.Draft.DueAt is null, "a school edit draft with an explicit null DueAt loads without error");

        var nullIdentity = nullDraft.Baseline.EditIdentity!;
        var mismatched = new SchoolPublicationEditOperation(Guid.NewGuid(), nullScope, nullIdentity,
            nullDraft.Draft.TargetId, nullDraft.Draft.Body, JsonSerializer.SerializeToElement(new { }))
        {
            IncludeDueAt = true,
            DueAt = "2030-12-05T07:30:00+08:00"
        };
        Expect<InvalidDataException>(() => explicitNull.Queue(mismatched),
            "a frozen deadline that differs from the draft cannot be queued");

        var cleared = mismatched with { RequestId = Guid.NewGuid(), DueAt = null };
        Require(explicitNull.Queue(cleared).State == SchoolPublicationEditState.Pending,
            "an explicit old draft with no deadline matches a frozen null deadline");
    }

    private static void WriteLegacyEntryWorkspace(string profile, SchoolEntryScope scope, bool explicitNull)
    {
        var draft = new SchoolEntryDraft("math", "class", "旧正文", "", "", "");
        var choice = new SchoolEntryChoice("math", "数学", "class", "高二 4 班", false);
        var operation = new SchoolEntryOperation(Guid.NewGuid(), draft, choice, SchoolEntryState.Pending);
        var state = new SchoolEntryStateFile(scope, [draft], [operation]);
        var root = JsonNode.Parse(JsonSerializer.Serialize(state, Web))!.AsObject();
        foreach (var item in root["drafts"]!.AsArray()) ApplyDueAt(item!.AsObject(), explicitNull);
        foreach (var item in root["results"]!.AsArray()) ApplyDueAt(item!["draft"]!.AsObject(), explicitNull);

        string path = Path.Combine(profile, "school-homework", EntryKey(scope) + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(Web));
    }

    private static void WriteLegacySchoolEditWorkspace(string profile, SchoolEntryScope scope, bool explicitNull)
    {
        var draft = new Dictionary<string, object?>
        {
            ["subjectId"] = "math",
            ["targetId"] = "class",
            ["body"] = "正文",
            ["optional"] = "",
            ["bring"] = "",
            ["bringDate"] = "",
        };
        if (explicitNull) draft["dueAt"] = null;

        var original = new
        {
            publicationId = "publication-1",
            subjectId = "math",
            boardDate = scope.Date,
            schoolId = "school",
            bindingId = "front",
            workspaceIds = new[] { "class" },
            revision = 3,
            origin = "https://localhost/",
        };
        var version = new
        {
            revision = 3,
            title = "标题",
            content = "原始正文",
            optional = "",
            bring = "",
            bringDate = (string?)null,
            submission = "",
            dueAt = (string?)null,
            changedAt = "2030-12-01T08:00:00+08:00",
            actor = "老师",
            action = "CURRENT",
            isCertified = false,
            isPurged = false,
        };
        var state = new
        {
            scope = new
            {
                origin = scope.Origin,
                schoolId = scope.SchoolId,
                termId = scope.TermId,
                bindingId = scope.BindingId,
                classId = scope.ClassId,
                date = scope.Date,
            },
            drafts = new[]
            {
                new
                {
                    original,
                    version,
                    metadata = (object?)null,
                    draft,
                    subjectLabel = "数学",
                    targetLabel = "高二 4 班",
                },
            },
            results = Array.Empty<object>(),
        };
        string directory = Path.Combine(profile, "school-homework-edits", EditKey(scope));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, scope.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json"),
            JsonSerializer.Serialize(state, Web));
    }

    private static void WriteLocalBoardEdits(string profile, DateOnly date, bool includeDueAt, string? dueAt)
    {
        var draft = new Dictionary<string, object?>
        {
            ["subjectId"] = "math",
            ["targetId"] = "class",
            ["body"] = "旧正文",
            ["optional"] = "",
            ["bring"] = "",
            ["bringDate"] = "",
        };
        if (includeDueAt) draft["dueAt"] = dueAt;
        var state = new Dictionary<string, object?>
        {
            ["drafts"] = new[] { draft },
            ["applied"] = Array.Empty<object>(),
        };
        string directory = Path.Combine(profile, "local-card-edits");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".json"),
            JsonSerializer.Serialize(state, Web));
    }

    private static void RewriteQuickDeadlines(string path, bool explicitNull)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if (explicitNull) root["quickDeadlines"] = null;
        else root.Remove("quickDeadlines");
        File.WriteAllText(path, root.ToJsonString(Web));
    }

    private static void ApplyDueAt(JsonObject draft, bool explicitNull)
    {
        if (explicitNull) draft["dueAt"] = null;
        else draft.Remove("dueAt");
    }

    private static string EntryKey(SchoolEntryScope scope) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope)));

    private static string EditKey(SchoolEntryScope scope) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope with { Date = default })));

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static void Expect<T>(Action action, string check) where T : Exception
    {
        try { action(); }
        catch (T) { Console.WriteLine("PASS " + check); return; }
        throw new InvalidOperationException(check);
    }

    private static void Require(bool condition, string check)
    {
        if (!condition) throw new InvalidOperationException(check);
        Console.WriteLine("PASS " + check);
    }
}
