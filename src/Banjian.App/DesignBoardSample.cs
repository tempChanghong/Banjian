using Banjian.Core;

namespace Banjian;

// Isolated fixture for the first native design pass. IDs identify independent local
// edits, even when two records share a subject or a target.
internal static class DesignBoardSample
{
    internal static readonly IReadOnlyList<BoardCard> Cards = Array.AsReadOnly<BoardCard>(
    [
        new("math-first", "数学", "", "完成练习册第 82–83 页，第 8 题写出解题过程。", "12 月 1 日 07:30",
            Optional: "试用图像解释第 9 题。", Correction: "第 7 题改为第 8 题。"),
        new("math-second", "数学", "", "整理本周错题。", "", Submission: "周一交给组长"),
        new("lab-a", "物理", "", "画出小车的速度与时间关系图。", "12 月 3 日 09:40",
            Group: "实验 A 班", Bring: "直尺、记录本", BringDate: "12 月 3 日"),
        new("lab-b", "物理", "", "订正实验报告，补充误差分析。", "", Group: "实验 B 班"),
        new("chem", "化学", "", "今日无作业", "", Bring: "实验手册", BringDate: "12 月 3 日"),
        new("literature", "语文", "", "背诵《赤壁赋》第三段", "12 月 3 日 08:00")
    ]);

    internal static readonly BoardCard Notice = new("notice", "学校通知", "教务处",
        "周一早读前，请将实验记录本交给各组组长。", "");

    internal static SchoolEntryChoice? EditTarget(BoardCard card)
    {
        if (card.SubjectId == "chem" || !Cards.Any(c => c.SubjectId == card.SubjectId)) return null;
        return card.Group.Length > 0
            ? new(card.SubjectId, card.Subject, card.SubjectId, card.Group, true)
            : new(card.SubjectId, card.Subject, "class-4", "高二 4 班", false);
    }
}

internal sealed partial class BoardViewModel
{
    internal bool IsDesignBoard => _entryPreview && ReferenceEquals(_trialCards, DesignBoardSample.Cards);
    public bool PreviewReadOnly { get; private set; }

    internal void SetPreviewReadOnly(bool readOnly)
    {
        if (!IsDesignBoard || readOnly == PreviewReadOnly || EntryOpen || HasDetail) return;
        PreviewReadOnly = readOnly;
        Changed(nameof(PreviewReadOnly));
        RaiseCommandStates();
    }
}
