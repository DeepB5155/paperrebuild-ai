using System.Net.Http.Json;
using System.Text.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Exceptions;

namespace PaperRebuild.Infrastructure.Uploads;

public sealed class AiPreprocessingClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiPreprocessingClient
{
    private static readonly JsonSerializerOptions SnakeCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    private sealed record PythonQualityReport(
        string AlgorithmVersion,
        string ConfigHash,
        string SourceSha256,
        QualityMetricsDto Metrics,
        IReadOnlyList<QualityWarningDto> Warnings,
        IReadOnlyList<string> RetakeSuggestions,
        CoordinateTransformDto CoordinateTransform,
        double ProcessingMs);

    private sealed record PythonAnalyzeResponse(
        string UploadId,
        string ProjectId,
        string SourceStorageKey,
        string WorkingStorageKey,
        string PreviewStorageKey,
        string ThumbnailStorageKey,
        string WorkingSha256,
        PythonQualityReport Report);

    public async Task<AiAnalyzeUploadResult> AnalyzeAsync(
        AiAnalyzeUploadCommand command,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/preprocessing/analyze")
        {
            Content = JsonContent.Create(command, options: SnakeCaseJson)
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
                "AI preprocessing service is temporarily unavailable. Original uploads remain safely preserved.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if ((int)response.StatusCode == 409)
                {
                    throw new ConflictException("Uploaded file checksum mismatch detected during preprocessing.");
                }

                if ((int)response.StatusCode == 422 || (int)response.StatusCode == 400)
                {
                    throw new DomainValidationException($"AI preprocessing rejected the image: {body}");
                }

                throw new DependencyUnavailableException(
                    $"AI preprocessing failed with HTTP {(int)response.StatusCode}.");
            }

            var parsed = await response.Content.ReadFromJsonAsync<PythonAnalyzeResponse>(SnakeCaseJson, cancellationToken)
                ?? throw new DependencyUnavailableException("AI preprocessing service returned an empty payload.");

            return new AiAnalyzeUploadResult(
                parsed.SourceStorageKey,
                parsed.WorkingStorageKey,
                parsed.PreviewStorageKey,
                parsed.ThumbnailStorageKey,
                parsed.WorkingSha256,
                parsed.Report.AlgorithmVersion,
                parsed.Report.ConfigHash,
                parsed.Report.SourceSha256,
                parsed.Report.Metrics,
                parsed.Report.Warnings,
                parsed.Report.RetakeSuggestions,
                parsed.Report.CoordinateTransform,
                parsed.Report.ProcessingMs);
        }
    }
}
