using Banjian.Core;

namespace Banjian;

internal static class SchoolEntryPreview
{
    public static SavedNoticeScreen Screen { get; } = new("https://entry-preview.invalid/", "PREVIEW", "preview",
        new SchoolScreenSession("preview", "preview-screen", "preview-school", "高二 4 班"));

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

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("录入预览不发送网络请求。"));
    }
}
