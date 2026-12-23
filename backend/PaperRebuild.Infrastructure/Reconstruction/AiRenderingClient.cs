using System.Net.Http.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Common;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class AiRenderingClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiRenderingClient
{
    public async Task<AiRenderOriginalResult> RenderOriginalAsync(
        AiRenderOriginalCommand command,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/rendering/original")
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
                "AI rendering service is temporarily unavailable. Stored layouts and fragment cutouts remain preserved.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if ((int)response.StatusCode is 400 or 422 or 404)
                {
                    throw new DomainValidationException($"Original renderer rejected request: {body}");
                }

                throw new DependencyUnavailableException($"AI original renderer failed with HTTP {(int)response.StatusCode}.");
            }

            return await response.Content.ReadFromJsonAsync<AiRenderOriginalResult>(PythonJsonOptions.SnakeCase, cancellationToken)
                ?? throw new DependencyUnavailableException("AI rendering service returned an empty payload.");
        }
    }
}
