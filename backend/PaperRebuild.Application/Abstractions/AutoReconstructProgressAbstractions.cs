using System.Threading.Channels;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed class ProgressSubscription(
    AutoReconstructProgressEvent? latest,
    ChannelReader<AutoReconstructProgressEvent> reader,
    Action onDispose) : IDisposable
{
    public AutoReconstructProgressEvent? Latest { get; } = latest;
    public ChannelReader<AutoReconstructProgressEvent> Reader { get; } = reader;

    public void Dispose() => onDispose();
}

public interface IAutoReconstructProgressHub
{
    void Publish(AutoReconstructProgressEvent progressEvent);
    AutoReconstructProgressEvent? GetLatest(Guid pageId);
    ProgressSubscription Subscribe(Guid pageId);
}
