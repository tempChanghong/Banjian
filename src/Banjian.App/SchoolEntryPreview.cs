using System.Text.Json;
using Banjian.Core;

namespace Banjian;

internal static class SchoolEntryPreview
{
    public static SavedNoticeScreen Screen { get; } = new("https://entry-preview.invalid/", "PREVIEW", "preview",
        new SchoolScreenSession("preview", "preview-screen", "preview-school", "高二 4 班"));

    public static SavedNoticeScreen LocalScreen { get; } = Screen with { Origin = "https://local-board.invalid/" };

    public static SchoolEntryContext Context { get; } = new("preview-school", "preview-term", "preview-screen", "class-4", 1,
    [
        new("chinese", "语文", "class-4", "高二 4 班", false),
        new("math", "数学", "class-4", "高二 4 班", false),
        new("english", "英语", "class-4", "高二 4 班", false),
        new("physics", "物理", "physics-a", "物理 A 组", true),
        new("physics", "物理", "physics-b", "物理 B 组", true)
    ]);

    private static readonly SchoolNoticeClient OfflineClient = new(new HttpClient(new OfflineHandler()));

    public static BoardViewModel CreateBoard(string profile) =>
        new(profile, OfflineClient, trialCards: null, TimeProvider.System, entryPreview: true);

    public static BoardViewModel CreateDesignBoard(string profile) =>
        new(profile, OfflineClient, DesignBoardSample.Cards, TimeProvider.System, entryPreview: true);

    internal sealed record LegacyDemo(SchoolEntryDraft[] Drafts, Publication[] Publications);

    public static LegacyDemo ReadLegacyDemo(string profile)
    {
        var transport = new TrialTransport(profile);
        var workspace = new HomeworkWorkspace(profile, TrialBoard.Scope, TrialBoard.Subjects, transport);
        var publications = new List<Publication>();
        var drafts = workspace.Drafts.ToDictionary(entry => (entry.SubjectId, entry.TargetId));
        foreach (var publication in workspace.Publications)
        {
            if (publication.Confirmed) publications.Add(publication);
            else if (FindLegacyReceipt(transport, publication) is { } receipt) publications.Add(receipt);
            else drafts.TryAdd((publication.Entry.SubjectId, publication.Entry.TargetId), publication.Entry);
        }
        return new(drafts.Values.Select(entry => new SchoolEntryDraft(entry.SubjectId, entry.TargetId,
            entry.Text, "", "", "")).Where(draft => draft.HasInput).ToArray(), publications.ToArray());
    }

    private static Publication? FindLegacyReceipt(TrialTransport transport, Publication publication)
    {
        try
        {
            var receipt = transport.Find(publication.Scope, publication.RequestId);
            return receipt == (publication with { Confirmed = true }) ? receipt : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("录入预览不发送网络请求。"));
    }
}
