using System.Net.Http.Json;
using System.Text.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Exceptions;

namespace PaperRebuild.Infrastructure.Fragments;

public sealed class AiSegmentationClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiSegmentationClient
{
    private static readonly JsonSerializerOptions SnakeCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    private sealed record PythonSplitResponse(IReadOnlyList<AiStoredFragmentArtifact> Fragments);

    public Task<AiDetectFragmentsResult> DetectAsync(AiDetectFragmentsCommand command, CancellationToken cancellationToken) =>
        SendAsync<AiDetectFragmentsCommand, AiDetectFragmentsResult>("/api/v1/segmentation/detect", command, cancellationToken);

    public Task<AiStoredFragmentArtifact> ExtractPolygonAsync(AiExtractPolygonCommand command, CancellationToken cancellationToken) =>
        SendAsync<AiExtractPolygonCommand, AiStoredFragmentArtifact>("/api/v1/segmentation/extract-polygon", command, cancellationToken);

    public async Task<IReadOnlyList<AiStoredFragmentArtifact>> SplitAsync(AiSplitFragmentCommand command, CancellationToken cancellationToken)
    {
        var resp = await SendAsync<AiSplitFragmentCommand, PythonSplitResponse>("/api/v1/segmentation/split", command, cancellationToken);
        return resp.Fragments;
    }

    public Task<AiStoredFragmentArtifact> MergeAsync(AiMergeFragmentsCommand command, CancellationToken cancellationToken) =>
        SendAsync<AiMergeFragmentsCommand, AiStoredFragmentArtifact>("/api/v1/segmentation/merge", command, cancellationToken);

    private async Task<TResponse> SendAsync<TRequest, TResponse>(
        string path,
        TRequest payload,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(payload, options: SnakeCaseJson)
        };
        request.Headers.Add("X-Correlation-ID", correlationIdAccessor.CorrelationId);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new DependencyUnavailableException(
                "AI segmentation service is temporarily unavailable. Uploaded originals remain safely preserved.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if ((int)response.StatusCode is 400 or 422)
                {
                    throw new DomainValidationException($"Segmentation request rejected: {body}");
                }

                throw new DependencyUnavailableException($"AI segmentation failed with HTTP {(int)response.StatusCode}.");
            }

            return await response.Content.ReadFromJsonAsync<TResponse>(SnakeCaseJson, cancellationToken)
                ?? throw new DependencyUnavailableException("AI segmentation service returned an empty payload.");
        }
    }
}
