using System.Collections.Concurrent;
using System.Threading.Channels;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class AutoReconstructProgressHub : IAutoReconstructProgressHub
{
    private readonly ConcurrentDictionary<Guid, AutoReconstructProgressEvent> _latest = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, Channel<AutoReconstructProgressEvent>>> _subscribers = new();

    public void Publish(AutoReconstructProgressEvent progressEvent)
    {
        _latest[progressEvent.PageId] = progressEvent;

        if (!_subscribers.TryGetValue(progressEvent.PageId, out var channels))
        {
            return;
        }

        foreach (var channel in channels.Values)
        {
            channel.Writer.TryWrite(progressEvent);
        }
    }

    public AutoReconstructProgressEvent? GetLatest(Guid pageId) =>
        _latest.TryGetValue(pageId, out var evt) ? evt : null;

    public ProgressSubscription Subscribe(Guid pageId)
    {
        var subscriberId = Guid.NewGuid();
        var channel = Channel.CreateBounded<AutoReconstructProgressEvent>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        var pageSubscribers = _subscribers.GetOrAdd(pageId, _ => new ConcurrentDictionary<Guid, Channel<AutoReconstructProgressEvent>>());
        pageSubscribers[subscriberId] = channel;
        var latest = GetLatest(pageId);

        return new ProgressSubscription(
            latest,
            channel.Reader,
            () =>
            {
                if (_subscribers.TryGetValue(pageId, out var dict))
                {
                    dict.TryRemove(subscriberId, out _);
                }

                channel.Writer.TryComplete();
            });
    }
}
