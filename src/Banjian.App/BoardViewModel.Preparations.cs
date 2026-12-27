using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private bool _readingPreparations;
    public BoardCard? PreparationDetail { get; private set; }
    public bool ShowPreparations => PreparationDetail is not null;
    public int PreparationCount { get; private set; }
    public string PreparationLabel { get; private set; } = "";
    public string PreparationSummary { get; private set; } = "";

    private void RefreshPreparations()
    {
        // Cross-day items are reminders, never assignment/edit targets on this board.
        SchoolBoardSnapshot? snapshot = _schoolNotices && _noticeScreen is not null &&
            _noticeSnapshot?.Date == _boardDate ? _noticeSnapshot : null;
        BoardCard? next = null;
        string label = "", summary = "";
        if (snapshot is { } board)
        {
            var list = board.Preparations;
            string scope = board.IncludesPreparations ? "需带" : "本板需带";
            label = $"{scope} · {list.Count}";
            if (list.Count > 0) summary = Describe(list[0]);
            string body = list.Count == 0
                ? board.IncludesPreparations ? "从所选日期起，暂无已发布的需带事项。" : "本板暂无已注明携带日期的物品。"
                : string.Join("\n\n", list.Select(item => Describe(item) +
                    (item.BoardDate == _boardDate ? "" : $"\n来自 {item.BoardDate:yyyy-MM-dd} 的作业")));
            string title = board.IncludesPreparations ? $"{BoardDateText} 起" : $"{BoardDateText} · 仅含本板作业";
            next = new BoardCard("preparations", "需带清单", title, body, "");
        }
        if (PreparationDetail == next) return;
        PreparationDetail = next;
        PreparationLabel = label;
        PreparationCount = snapshot?.Preparations.Count ?? 0;
        Changed(nameof(PreparationCount));
        PreparationSummary = summary;
        if (_readingPreparations) RefreshReader(next);
        Changed(nameof(PreparationDetail));
        Changed(nameof(ShowPreparations));
        Changed(nameof(PreparationLabel));
        Changed(nameof(PreparationSummary));
        RaiseCommandStates();

        static string Describe(SchoolPreparation item) =>
            $"{item.Date:M 月 d 日}  ·  {item.Subject}" +
            (item.CourseGroups.Length == 0 ? "" : $" · {item.CourseGroups}") + $"  ·  需带 {item.Items}";
    }
}
