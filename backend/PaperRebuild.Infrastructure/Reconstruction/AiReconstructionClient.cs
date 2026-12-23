using System.Net.Http.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Common;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class AiReconstructionClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiReconstructionClient
{
    public async Task<AiGlobalSolveResult> SolveLayoutAsync(
        AiSolveLayoutCommand command,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/reconstruction/solve")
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
            throw new DependencyUnavailableException(
                "AI reconstruction solver service is temporarily unavailable. Pairwise matches and fragments remain preserved.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if ((int)response.StatusCode is 400 or 422)
                {
                    throw new DomainValidationException($"Reconstruction solver rejected request: {body}");
                }

                throw new DependencyUnavailableException($"AI solver failed with HTTP {(int)response.StatusCode}.");
            }

            return await response.Content.ReadFromJsonAsync<AiGlobalSolveResult>(PythonJsonOptions.SnakeCase, cancellationToken)
                ?? throw new DependencyUnavailableException("AI solver returned an empty payload.");
        }
    }
}
