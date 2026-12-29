using Banjian.Core;

namespace Banjian;

internal sealed record PreparationRow(string PublicationId, string CarryingDay, string Day, string Course,
    string Groups, string Items, string Source);

internal sealed record PreparationList(BoardCard Detail, string Label, string Context, string Original,
    string DateRange, string CountText)
{
    public static PreparationList Create(SchoolBoardSnapshot board, IReadOnlyDictionary<string, string>? localSources = null)
    {
        localSources ??= new Dictionary<string, string>();
        // The client filters the screen's scope and orders by carrying day, source day and publication.
        var list = board.Preparations;
        bool showYear = list.Count > 0 && list[^1].Date.Year != board.Date.Year;
        var scope = localSources.Count > 0 ? localSources.Count == list.Count ? "本机" : "学校与本机" :
            board.IncludesPreparations ? "" : "本板";
        var label = $"{scope}需带提醒 {list.Count} 条";
        var range = board.IncludesPreparations ? $"从{Day(board.Date)}起" : $"仅含{Day(board.Date)}的作业";
        if (list.Count == 0)
        {
            var empty = board.IncludesPreparations ? "暂无已发布的需带提醒。" : "本板暂无已注明携带日期的物品。";
            return new(new BoardCard("preparations", "需带清单", "", empty, "", Group: range), label, "", "", "", "");
        }

        var first = list[0];
        bool multipleDays = first.Date != list[^1].Date;
        string dateRange = Day(first.Date) + (multipleDays ? "起" : "");
        string countText = $"{scope}有 {list.Count} 条需带提醒";
        // Items is free text, including conditions and negations. Never infer a quantity or add a verb.
        bool common = !multipleDays && first.SingleWorkspaceId is not null && list.All(item =>
            item.CourseGroups.Length == 0 && item.SingleWorkspaceId == first.SingleWorkspaceId &&
            item.BoardDate == first.BoardDate && item.Items == first.Items);
        string context = "", original = "";
        if (list.Count == 1 || common)
        {
            context = list.Count == 1
                ? $"{(scope.Length > 0 ? scope + "  " : "")}{Day(first.Date)}  {Course(first)}"
                : $"{Day(first.Date)}  {scope}需带提醒";
            original = first.Items;
        }

        var rows = list.Select((item, i) => new PreparationRow(item.PublicationId, Day(item.Date),
            i == 0 || item.Date != list[i - 1].Date ? Day(item.Date) : "",
            item.Subject, item.CourseGroups, item.Items,
            localSources.TryGetValue(item.PublicationId, out string? source) ? source :
            item.BoardDate == board.Date ? "学校" : $"来自{Day(item.BoardDate)}的作业")).ToArray();
        var detail = new BoardCard("preparations", "需带清单", "", "", "", Group: $"{range}，共 {list.Count} 条")
            { PreparationRows = rows };
        return new(detail, label, context, original, dateRange, countText);

        string Day(DateOnly date) => !showYear && date.Year == board.Date.Year
            ? $"{date.Month}月{date.Day}日" : $"{date.Year}年{date.Month}月{date.Day}日";
        static string Course(SchoolPreparation item) => item.CourseGroups.Length == 0
            ? item.Subject : $"{item.Subject}（{item.CourseGroups}）";
    }
}

internal sealed partial class BoardViewModel
{
    private bool _readingPreparations;
    internal bool IsReadingPreparations => _readingPreparations;
    private SchoolBoardSnapshot? _preparationBoard;
    private Dictionary<string, string> _preparationSources = [];
    public PreparationList? Preparations { get; private set; }
    public BoardCard? PreparationDetail => Preparations?.Detail;
    public bool ShowPreparations => Preparations is not null;
    public int? PreparationCount => _preparationBoard?.Preparations.Count;
    public string PreparationLabel => Preparations?.Label ?? "";

    private static DateOnly? CarryingDate(SchoolEntryDraft draft) =>
        !string.IsNullOrWhiteSpace(draft.Bring) && DateOnly.TryParseExact(draft.BringDate.Trim(), "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day)
            ? day : null;

    private void RefreshPreparations(IReadOnlyList<BoardCard> cards)
    {
        // Cross-day items are reminders, never assignment/edit targets on this board.
        SchoolBoardSnapshot? snapshot = _schoolNotices && _noticeScreen is not null &&
            _noticeSnapshot?.Date == _boardDate ? _noticeSnapshot : null;
        var sources = new Dictionary<string, string>();
        var combined = snapshot?.Preparations.ToList() ?? [];
        // Use the exact version shown on the board, never the mutable editor draft.
        foreach (var card in cards)
        {
            if (card.DisplayedEditGroup is not { } group) continue;
            combined.RemoveAll(p => p.BoardDate == _boardDate && p.PublicationId == card.RecordId &&
                p.SingleWorkspaceId == card.SchoolTargetId && p.Revision == card.SchoolRevision && p.SubjectId == card.CourseId);
            if (card.SchoolBringDate is not { } day || day < _boardDate) continue;
            sources[card.RecordId] = "仅本机修改";
            combined.Add(new(card.RecordId, _boardDate, day, card.Subject, group, card.Bring)
                { SingleWorkspaceId = card.SchoolTargetId, Revision = card.SchoolRevision, SubjectId = card.CourseId });
        }
        for (int i = combined.Count - 1; i >= 0; i--)
        {
            var item = combined[i];
            if (item.BoardDate == _boardDate || DisplayedSchoolEdit(item.BoardDate, item.PublicationId,
                item.SingleWorkspaceId, item.Revision, item.SubjectId) is not { } draft) continue;
            if (CarryingDate(draft) is not { } day || day < _boardDate)
                combined.RemoveAt(i);
            else
            {
                sources[item.PublicationId] = $"仅本机修改 · 来自{item.BoardDate:M月d日}";
                combined[i] = item with { Date = day, Items = draft.Bring };
            }
        }
        foreach (var display in CurrentDisplays())
        {
            if (NeedsManualCheck(display) || CarryingDate(display.Draft) is not { } day || day < _boardDate) continue;
            string key = $"local:{display.Id:N}";
            sources[key] = display.Accepted ? "本机 · 学校已接收，正在核对" : "仅本机";
            combined.Add(new(key, _boardDate, day, display.Choice.Subject,
                display.Choice.IsCourseGroup ? display.Choice.Target : "", display.Draft.Bring));
        }
        if (snapshot is not null || combined.Count > 0)
        {
            snapshot ??= new(_boardDate, [], [], _schoolClock.GetUtcNow(), null);
            snapshot = snapshot with { Preparations = combined.OrderBy(p => p.Date).ThenBy(p => p.BoardDate).ToArray() };
        }
        var previous = _preparationBoard;
        if (snapshot is null && previous is null) return;
        _preparationBoard = snapshot;
        if (_preparationSources.SequenceEqual(sources) && snapshot is not null && previous?.Date == snapshot.Date &&
            previous.IncludesPreparations == snapshot.IncludesPreparations &&
            previous.Preparations.SequenceEqual(snapshot.Preparations)) return;
        _preparationSources = sources;
        Preparations = snapshot is null ? null : PreparationList.Create(snapshot, sources);
        if (_readingPreparations) RefreshReader(PreparationDetail);
        Changed(nameof(Preparations));
        Changed(nameof(PreparationCount));
        Changed(nameof(PreparationDetail));
        Changed(nameof(ShowPreparations));
        Changed(nameof(PreparationLabel));
        RaiseCommandStates();
    }
}
