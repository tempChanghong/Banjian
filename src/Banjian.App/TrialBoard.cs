using Banjian.Core;

namespace Banjian;

internal sealed record BoardCard(string SubjectId, string Subject, string Title, string Body, string Deadline,
    string Group = "", string Optional = "", string Bring = "", string Submission = "", string BringDate = "",
    string Correction = "")
{
    // SubjectId is the legacy row key (publication ID on a school board). Never group by name.
    public string RecordId => SubjectId;
    public int? SchoolRevision { get; init; }
    public string? SchoolTargetId { get; init; }
    public DateOnly? SchoolBringDate { get; init; }
    // The unadorned group label is retained only on a projected local edit.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DisplayedEditGroup { get; init; }
    public string? CourseId { get; init; }
    public bool NoHomework { get; init; }
    public bool ConflictingHomework { get; init; }
    public bool HasCorrection => Correction.Length > 0;
    public DateTimeOffset? DueAt { get; init; }
    public bool HasDeadline => Deadline.Length > 0;
    public PreparationRow[]? PreparationRows { get; init; }
    public bool IsFeatured => CourseId is null && SubjectId == "math";
    // Compact only the formatted board date. Keep the original in the reader and accessible name.
    private static string ShortDate(string date) => date.Contains(" 月 ", StringComparison.Ordinal)
        ? date.Replace(" 月 ", "/").Replace(" 日", "") : date;
    public string BoardDeadline => ShortDate(Deadline);
    public string BoardBring => BringDate.Length == 0 ? Bring : $"{ShortDate(BringDate)}  {Bring}";
    public string BringLabel => BringDate.Length == 0 ? "需带" : $"需带 · {BringDate}";
}

internal static class TrialBoard
{
    public static readonly BoardScope Scope = new("trial-front-display", "trial-school", "trial-term", new DateOnly(2026, 11, 30));
    public const string Correction = "第 7 题改做第 8 题";
    private const string ClassName = "高二 4 班";

    public static readonly Subject[] Subjects =
    [
        new("chinese", "语文", "class-4", ClassName),
        new("math", "数学", "class-4", ClassName),
        new("english", "英语", "class-4", ClassName),
        new("physics", "物理", "physics-a", "物理 A 组")
    ];

    public static readonly BoardCard[] Cards =
    [
        new("math", "数学", "",
            "完成练习册第 82–83 页第 3、5、8 题。错题本补写第 5 题的两种解法，标出参数范围。\n\n第二种解法写清每一步的条件。在图上标出取值范围，给易错步骤补一句解释。最后对照课堂笔记，将检查过程和两种解法一起写在错题本上。",
            "明早 08:00 前", Optional: "第 9 题，画出图形并标明取值范围。"),
        new("chinese", "语文", "",
            "背诵《登高》，整理颔联和颈联的意象。默写一遍，圈出易错字。", "明天第一节前"),
        new("english", "英语", "",
            "完成 Reading B，找出每段的主题句。复习本单元词汇 1–18。", ""),
        new("physics", "物理", "",
            "完成第 41 页第 2、4、6 题。画出电路图，标明开关断开前后的电压。\n\n电路图和原始读数放在同一页。补上两组读数的单位，说明原因。",
            "下次走班前", Group: "（走班 A 组）", Bring: "直尺、实验记录本", BringDate: "12 月 1 日"),
        new("chemistry", "化学", "",
            "阅读第 56 页实验。写出控制的变量，以及根据图表得到的结论。", "", Submission: "实验记录写在同一页，交任课老师。"),
        new("history", "历史", "",
            "补齐课堂笔记的四个时间点。任选一个事件，写两句因果说明。", "")
    ];

}
