using System.ComponentModel;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    internal sealed class SchoolEditReviewField(string key, string label,
        (string Text, string Date) original, (string Text, string Date) draft, (string Text, string Date) school,
        bool dueAt) : INotifyPropertyChanged
    {
        private bool? _keepDraft;

        public string Key { get; } = key;
        public string Label { get; } = label;
        public string KeepDraftId => $"SchoolEditKeepDraft-{Key}";
        public string UseSchoolId => $"SchoolEditUseSchool-{Key}";
        public string KeepDraftName => $"{Label}使用我的草稿";
        public string UseSchoolName => $"{Label}使用学校版";
        public string DraftText => Display(draft);
        public string SchoolText => Display(school);
        public bool HasSchoolChange => HasChange(original, school);
        public bool NeedsChoice => HasSchoolChange && HasChange(original, draft) && HasChange(draft, school);
        public bool KeepsDraft => _keepDraft == true;
        public bool UsesSchool => _keepDraft == false;
        public bool IsResolved => !NeedsChoice || _keepDraft is not null;

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Choose(bool keepDraft)
        {
            _keepDraft = keepDraft;
            PropertyChanged?.Invoke(this, new(nameof(KeepsDraft)));
            PropertyChanged?.Invoke(this, new(nameof(UsesSchool)));
        }

        internal (string Text, string Date) Value => !HasSchoolChange || KeepsDraft ? draft : school;

        private bool HasChange((string Text, string Date) left, (string Text, string Date) right) =>
            dueAt ? !HomeworkQuickDeadlines.AreEqual(left.Date, right.Date) : left != right;

        private string Display((string Text, string Date) value) => dueAt
            ? value.Text.Length > 0 ? value.Text : "（空）"
            : value.Date.Length > 0 ? $"{value.Text}\n携带日期 {value.Date}" : value.Text.Length > 0 ? value.Text : "（空）";
    }

    private sealed class SchoolEditReview
    {
        private readonly SchoolEntryDraft _draft;
        private readonly SchoolEditReviewField _body;
        private readonly SchoolEditReviewField _optional;
        private readonly SchoolEditReviewField _bring;
        private readonly SchoolEditReviewField _dueAt;

        public SchoolEditReview(SchoolPublicationVersion latest, SchoolEntryDraft original, SchoolEntryDraft draft,
            SchoolEntryDraft school)
        {
            Latest = latest;
            _draft = draft;
            _body = new("body", "作业正文", (original.Body, ""), (draft.Body, ""), (school.Body, ""), dueAt: false);
            _optional = new("optional", "选做", (original.Optional.Trim(), ""), (draft.Optional.Trim(), ""),
                (school.Optional.Trim(), ""), dueAt: false);
            _bring = new("bring", "需带与携带日期", Preparation(original), Preparation(draft), Preparation(school), dueAt: false);
            _dueAt = new("dueAt", "截止时间", DueAt(original), DueAt(draft), DueAt(school), dueAt: true);
            Fields = new[] { _body, _optional, _bring, _dueAt }.Where(field => field.HasSchoolChange).ToArray();
        }

        public SchoolPublicationVersion Latest { get; }
        public SchoolEditReviewField[] Fields { get; }
        public bool IsResolved => Fields.All(item => item.IsResolved);

        public SchoolEntryDraft ResolvedDraft() => _draft with
        {
            Body = _body.Value.Text,
            Optional = _optional.Value.Text,
            Bring = _bring.Value.Text,
            BringDate = _bring.Value.Date,
            DueAt = _dueAt.Value.Date
        };

        private static (string Text, string Date) Preparation(SchoolEntryDraft draft) =>
            string.IsNullOrWhiteSpace(draft.Bring) ? ("", "") : (draft.Bring.Trim(), draft.BringDate.Trim());

        private static (string Text, string Date) DueAt(SchoolEntryDraft draft) =>
            (HomeworkQuickDeadlines.FormatDisplay(draft.DueAt), draft.DueAt?.Trim() ?? "");
    }
}
