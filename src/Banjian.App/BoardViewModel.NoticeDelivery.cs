using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    internal Func<IEnumerable<SchoolNotice>>? VisibleNoticeReader { get; set; }
    private readonly Dictionary<(string Id, int Revision), bool> _reportedNotices = [];
    private readonly HashSet<(string Id, int Revision)> _displayedNotices = [];
    private CancellationTokenSource? _deliveryRequest;
    private SchoolBoardSnapshot? _failedDeliveryFeed;
    private long _deliveryRetryAt;

    private void ResetNoticeDeliveries()
    {
        _deliveryRequest?.Cancel();
        _deliveryRequest = null;
        _reportedNotices.Clear();
        _displayedNotices.Clear();
        _failedDeliveryFeed = null;
        _deliveryRetryAt = 0;
    }

    // Sample only the live board. Neither archive reads nor reconnecting a different
    // screen can replay a display. Only explicit binding revocation affects the session.
    internal async Task SendNoticeDeliveriesAsync()
    {
        if (_noticeScreen is not { Session: { } session } saved || !_schoolNotices || _entryPreview ||
            PreviewReadOnly || SchoolBoardQuarantined || _noticeReadFailed ||
            _noticeSnapshot is not { SupportsNoticeDelivery: true } feed || feed.Date != _boardDate) return;
        var current = Notices.Select(n => (n.Id, n.Revision)).ToHashSet();
        _displayedNotices.RemoveWhere(key => !current.Contains(key));
        foreach (var key in _reportedNotices.Keys.Where(key => !current.Contains(key)).ToArray())
            _reportedNotices.Remove(key);
        if (current.Count == 0) return;
        if (VisibleNoticeReader is { } read && _displayedNotices.Count < current.Count)
            foreach (var notice in read())
                if (current.Contains((notice.Id, notice.Revision))) _displayedNotices.Add((notice.Id, notice.Revision));

        if (_deliveryRequest is not null || ReferenceEquals(feed, _failedDeliveryFeed) ||
            _schoolClock.GetTimestamp() < _deliveryRetryAt) return;
        var batch = current.Where(key => !_reportedNotices.TryGetValue(key, out bool displayed) ||
                !displayed && _displayedNotices.Contains(key))
            .Take(100).Select(key => new NoticeDelivery(key.Id, key.Revision, _displayedNotices.Contains(key))).ToArray();
        if (batch.Length == 0) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _deliveryRequest = request;
        try
        {
            var accepted = await _noticeClient.ReportNoticeDeliveryAsync(new Uri(saved.Origin), session, batch, request.Token);
            if (_deliveryRequest != request || saved != _noticeScreen) return;
            foreach (var item in accepted) _reportedNotices[(item.PublicationId, item.Revision)] = item.Displayed;
            _failedDeliveryFeed = accepted.Length == batch.Length ? null : feed;
        }
        catch (Exception error) when (IsNoticeReadError(error))
        {
            if (_deliveryRequest != request || saved != _noticeScreen) return;
            if (error is SchoolNoticeException { IsBindingRevoked: true })
            {
                InvalidateNoticeScreen(saved);
                return;
            }
            _failedDeliveryFeed = feed;
            if (error is SchoolNoticeException { RetryAfter: { } delay } && delay > TimeSpan.Zero)
                _deliveryRetryAt = _schoolClock.GetTimestamp() + (long)(Math.Min(delay.TotalSeconds, 86400) * _schoolClock.TimestampFrequency);
        }
        finally
        {
            if (_deliveryRequest == request) _deliveryRequest = null;
        }
    }
}
