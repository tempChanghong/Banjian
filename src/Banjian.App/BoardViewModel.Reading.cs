namespace Banjian;

internal sealed partial class BoardViewModel
{
    public bool ShowDetailHistory => !_readingPreparations && Detail is { } card && CanOpenHomeworkHistory(card);
    public string HistoryReturnLabel => HasDetail ? "返回全文" : "返回板面";

    private int ReadingIndex { get; set; } = -1;
    private int ReadingCount { get; set; }
    public bool ShowReadingSteps => ReadingIndex >= 0 && ReadingCount > 1;
    public bool CanReadPrevious => ReadingIndex > 0;
    public bool CanReadNext => ReadingIndex >= 0 && ReadingIndex + 1 < ReadingCount;
    private int? _readingRevision;
    public string ReadingPosition => _readingRevision is { } revision ? $"第 {revision} 版" : $"{ReadingIndex + 1} / {ReadingCount}";
    public string ReadPreviousLabel => _readingRevision.HasValue ? "较新版" : "上一条";
    public string ReadNextLabel => _readingRevision.HasValue ? "较早版" : "下一条";

    private void UpdateReadingSteps()
    {
        (int index, int count) = HistoryOpen ? Locate(HistoryRows, SelectedHistoryRow) :
            NoticeCenterOpen ? Locate(Notices, SelectedNotice) :
            HasDetail && !_readingPreparations ? Locate(AllCards, Detail) : (-1, 0);
        int? revision = HistoryOpen ? SelectedHistoryRow?.Revision : null;
        if (ReadingIndex == index && ReadingCount == count && _readingRevision == revision) return;
        _readingRevision = revision;
        Changed(nameof(ReadPreviousLabel));
        Changed(nameof(ReadNextLabel));
        ReadingIndex = index;
        ReadingCount = count;
        Changed(nameof(ReadingPosition));
        Changed(nameof(ShowReadingSteps));
        Changed(nameof(CanReadPrevious));
        Changed(nameof(CanReadNext));

        static (int, int) Locate<T>(IReadOnlyList<T> rows, T? selected) where T : class
        {
            for (int i = 0; i < rows.Count; ++i)
                if (Equals(rows[i], selected)) return (i, rows.Count);
            return (-1, 0);
        }
    }

    internal void MoveReader(int step)
    {
        UpdateReadingSteps();
        if (!(step == -1 && CanReadPrevious || step == 1 && CanReadNext)) return;
        int index = ReadingIndex + step;
        if (HistoryOpen) SelectedHistoryRow = HistoryRows[index];
        else if (NoticeCenterOpen) SelectNotice(Notices[index]);
        else OpenDetail(AllCards[index]);
    }
}
