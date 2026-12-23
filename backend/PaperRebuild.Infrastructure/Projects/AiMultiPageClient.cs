using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Exceptions;

namespace PaperRebuild.Infrastructure.Projects;

public sealed class AiMultiPageClient(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : IAiMultiPageClient
{
    private static readonly JsonSerializerOptions SnakeJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    public async Task<AiMultiPageResultPayload> AnalyzeAsync(
        AiMultiPageCommand command,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/multipage/analyze")
        {
            Content = JsonContent.Create(command, options: SnakeJson)
        };
        if (!string.IsNullOrWhiteSpace(correlationIdAccessor.CorrelationId))
        {
            req.Headers.TryAddWithoutValidation("X-Correlation-ID", correlationIdAccessor.CorrelationId);
        }

        using var resp = await client.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            var msg = await resp.Content.ReadAsStringAsync(cancellationToken);
            throw new DependencyUnavailableException(
                $"AI multi-page analysis failed ({(int)resp.StatusCode}): {msg}");
        }

        var raw = await resp.Content.ReadFromJsonAsync<AiMultiPageRawResponse>(SnakeJson, cancellationToken)
            ?? throw new DependencyUnavailableException("AI multi-page service returned an empty payload.");

        return new AiMultiPageResultPayload(
            raw.AlgorithmVersion,
            raw.Clusters.Select(c => new SuggestedPageClusterDto(
                c.ClusterId,
                c.SuggestedOrder,
                null,
                c.PageNumberHint,
                c.ExtractedHeader,
                c.ExtractedFooter,
                c.TemplateSignature,
                c.FragmentIds,
                c.MeanConfidence,
                c.OrderingConfidence,
                c.OrderingClues)).ToList(),
            raw.Assignments.Select(MapAssignment).ToList(),
            raw.UnassignedFragments.Select(MapAssignment).ToList(),
            raw.DetectedPatterns.Select(p => new DetectedHeaderFooterPatternDto(
                p.Role, p.NormalizedText, p.OccurrenceCount, p.ClusterIds, p.FragmentIds, p.LayoutSignature)).ToList(),
            raw.FrontBackLinks.Select(f => new FrontBackLinkSuggestionDto(
                f.ClusterAId, f.ClusterBId, f.SuggestedFrontClusterId, f.SuggestedBackClusterId, f.Confidence, f.Evidence)).ToList(),
            new MultiPageDiagnosticsDto(
                raw.Diagnostics.TotalFragments,
                raw.Diagnostics.AssignedCount,
                raw.Diagnostics.UnassignedCount,
                raw.Diagnostics.ClusterCount,
                raw.Diagnostics.FrontBackPairsFound,
                raw.Diagnostics.RepeatedPatternsFound,
                raw.Diagnostics.SinglePagePreserved,
                raw.Diagnostics.Notes),
            raw.ProcessingMs);
    }

    private static FragmentPageAssignmentDto MapAssignment(AiAssignmentRaw a) =>
        new(
            a.FragmentId,
            a.FragmentCode,
            a.SuggestedClusterId,
            a.SuggestedPageIndex,
            null,
            a.Status,
            a.Confidence,
            a.RunnerUpClusterId,
            a.RunnerUpConfidence,
            a.Clues.Select(c => new MultiPageAssignmentClueDto(c.Kind, c.Weight, c.Summary)).ToList(),
            a.UncertaintyReason);

    private sealed record AiClueRaw(string Kind, double Weight, string Summary);

    private sealed record AiAssignmentRaw(
        string FragmentId,
        string FragmentCode,
        string? SuggestedClusterId,
        int? SuggestedPageIndex,
        string Status,
        double Confidence,
        string? RunnerUpClusterId,
        double? RunnerUpConfidence,
        List<AiClueRaw> Clues,
        string? UncertaintyReason);

    private sealed record AiClusterRaw(
        string ClusterId,
        int SuggestedOrder,
        int? PageNumberHint,
        string? ExtractedHeader,
        string? ExtractedFooter,
        string TemplateSignature,
        List<string> FragmentIds,
        double MeanConfidence,
        double OrderingConfidence,
        List<string> OrderingClues);

    private sealed record AiPatternRaw(
        string Role,
        string NormalizedText,
        int OccurrenceCount,
        List<string> ClusterIds,
        List<string> FragmentIds,
        string LayoutSignature);

    private sealed record AiFrontBackRaw(
        string ClusterAId,
        string ClusterBId,
        string SuggestedFrontClusterId,
        string SuggestedBackClusterId,
        double Confidence,
        List<string> Evidence);

    private sealed record AiDiagnosticsRaw(
        int TotalFragments,
        int AssignedCount,
        int UnassignedCount,
        int ClusterCount,
        int FrontBackPairsFound,
        int RepeatedPatternsFound,
        bool SinglePagePreserved,
        List<string> Notes);

    private sealed record AiMultiPageRawResponse(
        string AlgorithmVersion,
        List<AiClusterRaw> Clusters,
        List<AiAssignmentRaw> Assignments,
        List<AiAssignmentRaw> UnassignedFragments,
        List<AiPatternRaw> DetectedPatterns,
        List<AiFrontBackRaw> FrontBackLinks,
        AiDiagnosticsRaw Diagnostics,
        double ProcessingMs);
}
