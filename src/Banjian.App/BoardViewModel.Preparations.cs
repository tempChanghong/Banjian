using Banjian.Core;

namespace Banjian;

internal sealed record PreparationRow(string PublicationId, string CarryingDay, string Day, string Course,
    string Groups, string Items, string Source);

internal sealed record PreparationList(BoardCard Detail, string Label, string Context, string Original,
    string DateRange, string CountText)
{
    public static PreparationList Create(SchoolBoardSnapshot board)
    {
        // The client filters the screen's scope and orders by carrying day, source day and publication.
        var list = board.Preparations;
        bool showYear = list.Count > 0 && list[^1].Date.Year != board.Date.Year;
        var scope = board.IncludesPreparations ? "" : "本板";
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
                ? $"{(board.IncludesPreparations ? "" : "本板  ")}{Day(first.Date)}  {Course(first)}"
                : $"{Day(first.Date)}  {scope}需带提醒";
            original = first.Items;
        }

        var rows = list.Select((item, i) => new PreparationRow(item.PublicationId, Day(item.Date),
            i == 0 || item.Date != list[i - 1].Date ? Day(item.Date) : "",
            item.Subject, item.CourseGroups, item.Items,
            item.BoardDate == board.Date ? "" : $"来自{Day(item.BoardDate)}的作业")).ToArray();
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
    public PreparationList? Preparations { get; private set; }
    public BoardCard? PreparationDetail => Preparations?.Detail;
    public bool ShowPreparations => Preparations is not null;
    public int? PreparationCount => _preparationBoard?.Preparations.Count;
    public string PreparationLabel => Preparations?.Label ?? "";

    private void RefreshPreparations()
    {
        // Cross-day items are reminders, never assignment/edit targets on this board.
        SchoolBoardSnapshot? snapshot = _schoolNotices && _noticeScreen is not null &&
            _noticeSnapshot?.Date == _boardDate ? _noticeSnapshot : null;
        if (ReferenceEquals(snapshot, _preparationBoard)) return;
        var previous = _preparationBoard;
        _preparationBoard = snapshot;
        if (snapshot is not null && previous?.Date == snapshot.Date &&
            previous.IncludesPreparations == snapshot.IncludesPreparations &&
            previous.Preparations.SequenceEqual(snapshot.Preparations)) return;

        Preparations = snapshot is null ? null : PreparationList.Create(snapshot);
        if (_readingPreparations) RefreshReader(PreparationDetail);
        Changed(nameof(Preparations));
        Changed(nameof(PreparationCount));
        Changed(nameof(PreparationDetail));
        Changed(nameof(ShowPreparations));
        Changed(nameof(PreparationLabel));
        RaiseCommandStates();
    }
}
