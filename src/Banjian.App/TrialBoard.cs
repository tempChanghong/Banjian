using Avalonia.Media;
using Banjian.Core;

namespace Banjian;

internal sealed record BoardCard(string SubjectId, string Subject, string Title, string Body, string Deadline, IBrush Accent)
{
    public bool HasDeadline => Deadline.Length > 0;
}

internal static class TrialBoard
{
    public static readonly BoardScope Scope = new("trial-front-display", "trial-school", "trial-term", new DateOnly(2026, 11, 30));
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
        new("math", "数学", "圆锥曲线 · 周练订正",
            "完成练习册第 82–83 页第 3、5、7 题。\n在错题本上补写第 5 题的两种解法。\n选做第 9 题，标出参数的取值范围。", "明早 08:00 前", Brush("#F2B56B")),
        new("chinese", "语文", "《登高》与课内积累",
            "背诵全诗，整理颔联和颈联的意象。\n默写一遍，圈出容易写错的字。", "明天第一节前", Brush("#D79B77")),
        new("english", "英语", "Unit 5 · 阅读与词汇",
            "完成 Reading B，找出每段的主题句。\n复习本单元词汇第 1–18 个。", "明早 08:00 前", Brush("#88B4CA")),
        new("physics", "物理", "电容器 · 走班 A 组",
            "第 41 页第 2、4、6 题。画出电路，标明开关断开前后的电压。", "下次走班前", Brush("#91B8A1")),
        new("chemistry", "化学", "反应速率 · 课后练习",
            "阅读第 56 页实验。写出控制的变量，以及从图表得到的结论。", "周三上课前", Brush("#B4A4CB")),
        new("history", "历史", "整理近代史时间轴",
            "补齐课堂笔记中的四个时间点。任选一个事件，写两句因果说明。", "", Brush("#C1B887"))
    ];

    private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));
}
