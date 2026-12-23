using System.Net.Http.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Common;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class AiRestorationContentClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiRestorationContentClient
{
    public async Task<AiAnalyzeContentResult> AnalyzeContentAsync(
        AiAnalyzeContentCommand command,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/restoration/analyze-content")
        {
            Content = JsonContent.Create(command, options: PythonJsonOptions.SnakeCase)
        };
        AttachCorrelationId(req);

        using var resp = await client.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            throw new DependencyUnavailableException(
                $"AI content intelligence failed ({(int)resp.StatusCode}): {body}");
        }

        return await resp.Content.ReadFromJsonAsync<AiAnalyzeContentResult>(PythonJsonOptions.SnakeCase, cancellationToken)
            ?? throw new DependencyUnavailableException("AI content intelligence returned an empty payload.");
    }

    public async Task<AiApplyRestorationResult> ApplyRestorationAsync(
        AiApplyRestorationCommand command,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/restoration/apply")
        {
            Content = JsonContent.Create(command, options: PythonJsonOptions.SnakeCase)
        };
        AttachCorrelationId(req);

        using var resp = await client.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            if ((int)resp.StatusCode == 400)
            {
                throw new DomainValidationException(body);
            }
            throw new DependencyUnavailableException(
                $"AI opt-in restoration failed ({(int)resp.StatusCode}): {body}");
        }

        return await resp.Content.ReadFromJsonAsync<AiApplyRestorationResult>(PythonJsonOptions.SnakeCase, cancellationToken)
            ?? throw new DependencyUnavailableException("AI opt-in restoration returned an empty payload.");
    }

    public async Task<OcrLanguageEvaluationReportDto> GetOcrLanguageEvaluationAsync(
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/restoration/ocr-evaluation");
        AttachCorrelationId(req);

        using var resp = await client.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            throw new DependencyUnavailableException(
                $"AI OCR evaluation failed ({(int)resp.StatusCode}): {body}");
        }

        return await resp.Content.ReadFromJsonAsync<OcrLanguageEvaluationReportDto>(PythonJsonOptions.SnakeCase, cancellationToken)
            ?? throw new DependencyUnavailableException("AI OCR evaluation returned an empty payload.");
    }

    private void AttachCorrelationId(HttpRequestMessage req)
    {
        if (!string.IsNullOrWhiteSpace(correlationIdAccessor.CorrelationId))
        {
            req.Headers.TryAddWithoutValidation("X-Correlation-ID", correlationIdAccessor.CorrelationId);
        }
    }
}
