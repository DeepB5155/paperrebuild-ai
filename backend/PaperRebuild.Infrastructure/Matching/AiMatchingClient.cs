using System.Net.Http.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Common;

namespace PaperRebuild.Infrastructure.Matching;

public sealed class AiMatchingClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiMatchingClient
{
    public async Task<AiRunMatchingResult> RunMatchingAsync(
        AiRunMatchingCommand command,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/matching/run")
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
                "AI matching service is temporarily unavailable. Fragment features remain preserved.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if ((int)response.StatusCode is 400 or 422)
                {
                    throw new DomainValidationException($"Matching engine rejected request: {body}");
                }

                throw new DependencyUnavailableException($"AI matching failed with HTTP {(int)response.StatusCode}.");
            }

            return await response.Content.ReadFromJsonAsync<AiRunMatchingResult>(PythonJsonOptions.SnakeCase, cancellationToken)
                ?? throw new DependencyUnavailableException("AI matching service returned an empty payload.");
        }
    }
}
