using System.Net.Http.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Common;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class AiScaleClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiScaleClient
{
    public async Task<AiScaleSolveResult> MatchAndSolveAsync(
        AiScaleSolveCommand command,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiLargeScale");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scale/match-and-solve")
        {
            Content = JsonContent.Create(command, options: PythonJsonOptions.SnakeCase)
        };
        AttachCorrelationId(req);

        using var resp = await client.SendAsync(req, cancellationToken);
        if (!responseSuccess(resp))
        {
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            if ((int)resp.StatusCode == 400)
            {
                throw new DomainValidationException(body);
            }
            throw new DependencyUnavailableException(
                $"AI large-scale solve failed ({(int)resp.StatusCode}): {body}");
        }

        return await resp.Content.ReadFromJsonAsync<AiScaleSolveResult>(PythonJsonOptions.SnakeCase, cancellationToken)
            ?? throw new DependencyUnavailableException("AI large-scale solver returned an empty payload.");
    }

    private static bool responseSuccess(HttpResponseMessage resp) => resp.IsSuccessStatusCode;

    public async Task<Phase18StressReportDto> GetStressReportAsync(
        string scalesCsv,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiLargeScale");
        var encoded = Uri.EscapeDataString(string.IsNullOrWhiteSpace(scalesCsv) ? "200,500,1000" : scalesCsv);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/scale/stress-report?scales={encoded}");
        AttachCorrelationId(req);

        using var resp = await client.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            throw new DependencyUnavailableException(
                $"AI stress report failed ({(int)resp.StatusCode}): {body}");
        }

        return await resp.Content.ReadFromJsonAsync<Phase18StressReportDto>(PythonJsonOptions.SnakeCase, cancellationToken)
            ?? throw new DependencyUnavailableException("AI stress report returned an empty payload.");
    }

    private void AttachCorrelationId(HttpRequestMessage req)
    {
        if (!string.IsNullOrWhiteSpace(correlationIdAccessor.CorrelationId))
        {
            req.Headers.TryAddWithoutValidation("X-Correlation-ID", correlationIdAccessor.CorrelationId);
        }
    }
}
