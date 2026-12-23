using System.Net.Http.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Common;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class AiEnhancementExportClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiEnhancementExportClient
{
    public async Task<AiEnhanceVersionResult> EnhanceAsync(
        AiEnhanceVersionCommand command,
        CancellationToken cancellationToken)
    {
        return await PostAsync<AiEnhanceVersionCommand, AiEnhanceVersionResult>(
            "/api/v1/enhancement/enhance",
            command,
            "AI enhancement service is temporarily unavailable.",
            cancellationToken);
    }

    public async Task<AiGenerateExportResult> GenerateExportAsync(
        AiGenerateExportCommand command,
        CancellationToken cancellationToken)
    {
        return await PostAsync<AiGenerateExportCommand, AiGenerateExportResult>(
            "/api/v1/exports/generate",
            command,
            "AI export service is temporarily unavailable.",
            cancellationToken);
    }

    private async Task<TResponse> PostAsync<TRequest, TResponse>(
        string route,
        TRequest command,
        string unavailableMessage,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = JsonContent.Create(command, options: PythonJsonOptions.SnakeCase)
        };
        request.Headers.Add("X-Correlation-ID", correlationIdAccessor.CorrelationId);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new DependencyUnavailableException(unavailableMessage);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if ((int)response.StatusCode is 400 or 422 or 404)
                {
                    throw new DomainValidationException($"AI service rejected request: {body}");
                }

                throw new DependencyUnavailableException($"AI service failed with HTTP {(int)response.StatusCode}.");
            }

            return await response.Content.ReadFromJsonAsync<TResponse>(PythonJsonOptions.SnakeCase, cancellationToken)
                ?? throw new DependencyUnavailableException("AI service returned an empty payload.");
        }
    }
}
