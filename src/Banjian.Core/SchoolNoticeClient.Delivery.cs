using System.Net.Http.Json;
using System.Text.Json;

namespace Banjian.Core;

public sealed record NoticeDelivery(string PublicationId, int Revision, bool Displayed);

public sealed partial class SchoolNoticeClient
{
    public async Task<NoticeDelivery[]> ReportNoticeDeliveryAsync(Uri origin, SchoolScreenSession session,
        NoticeDelivery[] items, CancellationToken cancellation)
    {
        if (items.Length is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(items));
        var requested = items.ToDictionary(item => (item.PublicationId, item.Revision));
        using var document = await Send(origin, HttpMethod.Post, "notification-deliveries/banjian", session.Token,
            JsonContent.Create(new { items }), cancellation).ConfigureAwait(false);
        var rows = ReadPublicationArray(document.RootElement.GetProperty("data"), "items");
        var accepted = new List<NoticeDelivery>();
        foreach (var row in rows.EnumerateArray())
        {
            var id = RequiredString(row, "publicationId");
            int revision = ReadPositiveInteger(row, "revision");
            bool displayed = row.GetProperty("displayed").GetBoolean();
            if (!requested.Remove((id, revision), out var sent) || sent.Displayed && !displayed)
                throw new InvalidDataException("通知回执与本次请求不符。");
            accepted.Add(new(id, revision, displayed));
        }
        return accepted.ToArray();
    }
}
