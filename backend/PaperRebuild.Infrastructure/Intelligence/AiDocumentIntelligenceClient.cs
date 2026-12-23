using System.Net.Http.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Common;

namespace PaperRebuild.Infrastructure.Intelligence;

public sealed class AiDocumentIntelligenceClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiDocumentIntelligenceClient
{
    public Task<AiPageDocumentIntelligenceResult> ExtractPageAsync(
        AiExtractPageIntelligenceCommand command,
        CancellationToken cancellationToken)
        => PostAsync<AiExtractPageIntelligenceCommand, AiPageDocumentIntelligenceResult>(
            "/api/v1/intelligence/extract-page",
            command,
            "AI document intelligence service is temporarily unavailable.",
            cancellationToken);

    public Task<AiProjectSearchResult> SearchRegionsAsync(
        AiSearchRegionsCommand command,
        CancellationToken cancellationToken)
        => PostAsync<AiSearchRegionsCommand, AiProjectSearchResult>(
            "/api/v1/intelligence/search",
            command,
            "AI search service is temporarily unavailable.",
            cancellationToken);

    public Task<AiDocumentQaResult> AnswerQuestionAsync(
        AiDocumentQaCommand command,
        CancellationToken cancellationToken)
        => PostAsync<AiDocumentQaCommand, AiDocumentQaResult>(
            "/api/v1/intelligence/qa",
            command,
            "AI Q&A service is temporarily unavailable.",
            cancellationToken);

    public Task<AiSearchablePdfResult> GenerateSearchablePdfAsync(
        AiGenerateSearchablePdfCommand command,
        CancellationToken cancellationToken)
        => PostAsync<AiGenerateSearchablePdfCommand, AiSearchablePdfResult>(
            "/api/v1/intelligence/searchable-pdf",
            command,
            "AI searchable PDF service is temporarily unavailable.",
            cancellationToken);

    // Ollama (Option 2) client methods disabled for now — uncomment to re-enable:
    /*
    public async Task<LocalLlmStatusResponse> GetLocalLlmStatusAsync(
        string? modelOverride,
        CancellationToken cancellationToken)
    {
        var route = string.IsNullOrWhiteSpace(modelOverride)
            ? "/api/v1/intelligence/local-llm/status"
            : $"/api/v1/intelligence/local-llm/status?model={Uri.EscapeDataString(modelOverride.Trim())}";

        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Add("X-Correlation-ID", correlationIdAccessor.CorrelationId);
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new LocalLlmStatusResponse(
                    false,
                    false,
                    "http://host.docker.internal:11434",
                    modelOverride ?? "qwen2.5vl:3b",
                    [],
                    "Local AI service status endpoint returned an error.");
            }
            return await response.Content.ReadFromJsonAsync<LocalLlmStatusResponse>(PythonJsonOptions.SnakeCase, cancellationToken)
                ?? new LocalLlmStatusResponse(false, false, "http://host.docker.internal:11434", modelOverride ?? "qwen2.5vl:3b", [], "Empty status payload.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new LocalLlmStatusResponse(
                false,
                false,
                "http://host.docker.internal:11434",
                modelOverride ?? "qwen2.5vl:3b",
                [],
                "AI service is temporarily unavailable.");
        }
    }

    public Task<LocalTextRecoveryResponse> RecoverTextAsync(
        AiRecoverTextCommand command,
        CancellationToken cancellationToken)
        => PostAsync<AiRecoverTextCommand, LocalTextRecoveryResponse>(
            "/api/v1/intelligence/recover-text",
            command,
            "Local AI text recovery service is temporarily unavailable.",
            cancellationToken);
    */

    private async Task<TResponse> PostAsync<TRequest, TResponse>(
        string route,
        TRequest payload,
        string unavailableMessage,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = JsonContent.Create(payload, options: PythonJsonOptions.SnakeCase)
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
                if ((int)response.StatusCode is 400 or 404 or 422)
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
