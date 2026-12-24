using System.Net.Http.Json;
using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/v2")]
public sealed class V2Controller(
    IHttpClientFactory httpClientFactory,
    ICorrelationIdAccessor correlationIdAccessor) : ControllerBase
{
    private static readonly JsonSerializerOptions SnakeJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    public sealed record V2CutPieceDto(
        int Index,
        int Width,
        int Height,
        int SourceX,
        int SourceY,
        double AreaPx,
        string EdgeType,
        double QualityScore,
        bool IsTouchingSplit,
        string ImagePngBase64);

    public sealed record V2SegmentPiecesResponse(
        string Filename,
        int SourceWidth,
        int SourceHeight,
        string BackgroundType,
        int PieceCount,
        string OverlayPngBase64,
        IReadOnlyList<V2CutPieceDto> Pieces,
        double ProcessingMs);

    public sealed record V2StraightenPieceRequest(
        string ImagePngBase64,
        string? Filename = "piece.png",
        bool AllowFineSkew = true);

    public sealed record V2StraightenPieceResponse(
        int Width,
        int Height,
        double AngleAppliedDeg,
        double Confidence,
        string Method,
        string Reason,
        string DetectedText,
        double? RuledLineAngleDeg,
        int DictWordHits,
        bool NeedsReview,
        string ImagePngBase64,
        double ProcessingMs);

    public sealed record V2RotatePieceRequest(
        string ImagePngBase64,
        double AngleDeg);

    public sealed record V2RotatePieceResponse(
        int Width,
        int Height,
        double AngleDeg,
        string ImagePngBase64);

    public sealed record V2JoinPairRequest(
        string PieceABase64,
        string PieceBBase64,
        string? LabelA = "A",
        string? LabelB = "B",
        bool AllowBFlip180 = false,
        bool AllowFreeRotation = false,
        bool EqualizeExposure = true,
        bool RenderComposite = true);

    public sealed record V2JoinPairResponse(
        bool Matched,
        double Score,
        double Confidence,
        double AngleAppliedDeg,
        bool BFlipped180,
        int RelDx,
        int RelDy,
        string Reason,
        Dictionary<string, double> Metrics,
        int Width,
        int Height,
        string? MergedPngBase64,
        double ProcessingMs);

    [HttpPost("segment-pieces")]
    [RequestSizeLimit(52_428_800)]
    [ProducesResponseType(typeof(V2SegmentPiecesResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<V2SegmentPiecesResponse>> SegmentPieces(
        [FromForm] IFormFile file,
        [FromForm] string mode = "combined",
        [FromForm] int minArea = 120,
        CancellationToken cancellationToken = default)
    {
        if (file is null || file.Length == 0)
        {
            return BadRequest(new { message = "Please upload a non-empty image file." });
        }

        var normalizedMode = string.Equals(mode, "individual", StringComparison.OrdinalIgnoreCase)
            ? "individual"
            : "combined";

        byte[] bytes;
        await using (var ms = new MemoryStream())
        {
            await file.CopyToAsync(ms, cancellationToken);
            bytes = ms.ToArray();
        }

        var payload = new
        {
            image_base64 = Convert.ToBase64String(bytes),
            filename = string.IsNullOrWhiteSpace(file.FileName) ? "upload.png" : file.FileName,
            mode = normalizedMode,
            min_area = Math.Clamp(minArea, 64, 100_000)
        };

        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/v2/segment-pieces")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("X-Correlation-ID", correlationIdAccessor.CorrelationId);

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(cancellationToken);
            return StatusCode((int)response.StatusCode, new { message = $"AI piece detector failed: {err}" });
        }

        var result = await response.Content.ReadFromJsonAsync<V2SegmentPiecesResponse>(SnakeJson, cancellationToken);
        if (result is null)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "AI service returned an empty response." });
        }

        return Ok(result);
    }

    [HttpPost("straighten-piece")]
    [RequestSizeLimit(52_428_800)]
    [ProducesResponseType(typeof(V2StraightenPieceResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<V2StraightenPieceResponse>> StraightenPiece(
        [FromBody] V2StraightenPieceRequest body,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(body.ImagePngBase64))
        {
            return BadRequest(new { message = "imagePngBase64 is required." });
        }

        var payload = new
        {
            image_png_base64 = body.ImagePngBase64,
            filename = string.IsNullOrWhiteSpace(body.Filename) ? "piece.png" : body.Filename,
            allow_fine_skew = body.AllowFineSkew
        };

        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/v2/straighten-piece")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("X-Correlation-ID", correlationIdAccessor.CorrelationId);

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(cancellationToken);
            return StatusCode((int)response.StatusCode, new { message = $"AI piece straightening failed: {err}" });
        }

        var result = await response.Content.ReadFromJsonAsync<V2StraightenPieceResponse>(SnakeJson, cancellationToken);
        if (result is null)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "AI service returned an empty response." });
        }

        return Ok(result);
    }

    [HttpPost("rotate-piece")]
    [RequestSizeLimit(52_428_800)]
    [ProducesResponseType(typeof(V2RotatePieceResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<V2RotatePieceResponse>> RotatePiece(
        [FromBody] V2RotatePieceRequest body,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(body.ImagePngBase64))
        {
            return BadRequest(new { message = "imagePngBase64 is required." });
        }

        var payload = new
        {
            image_png_base64 = body.ImagePngBase64,
            angle_deg = Math.Clamp(body.AngleDeg, -360.0, 360.0)
        };

        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/v2/rotate-piece")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("X-Correlation-ID", correlationIdAccessor.CorrelationId);

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(cancellationToken);
            return StatusCode((int)response.StatusCode, new { message = $"AI piece rotation failed: {err}" });
        }

        var result = await response.Content.ReadFromJsonAsync<V2RotatePieceResponse>(SnakeJson, cancellationToken);
        if (result is null)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "AI service returned an empty response." });
        }

        return Ok(result);
    }

    [HttpPost("join-pair")]
    [RequestSizeLimit(52_428_800)]
    [ProducesResponseType(typeof(V2JoinPairResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<V2JoinPairResponse>> JoinPair(
        [FromBody] V2JoinPairRequest body,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(body.PieceABase64) || string.IsNullOrWhiteSpace(body.PieceBBase64))
        {
            return BadRequest(new { message = "pieceABase64 and pieceBBase64 are required." });
        }

        var payload = new
        {
            piece_a_base64 = body.PieceABase64,
            piece_b_base64 = body.PieceBBase64,
            label_a = string.IsNullOrWhiteSpace(body.LabelA) ? "A" : body.LabelA,
            label_b = string.IsNullOrWhiteSpace(body.LabelB) ? "B" : body.LabelB,
            allow_b_flip_180 = body.AllowBFlip180,
            allow_free_rotation = body.AllowFreeRotation,
            equalize_exposure = body.EqualizeExposure,
            render_composite = body.RenderComposite
        };

        var client = httpClientFactory.CreateClient("AiPreprocessing");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/v2/join-pair")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("X-Correlation-ID", correlationIdAccessor.CorrelationId);

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(cancellationToken);
            return StatusCode((int)response.StatusCode, new { message = $"AI pairwise join failed: {err}" });
        }

        var result = await response.Content.ReadFromJsonAsync<V2JoinPairResponse>(SnakeJson, cancellationToken);
        if (result is null)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "AI service returned an empty response." });
        }

        return Ok(result);
    }
}
