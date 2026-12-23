namespace PaperRebuild.Application.DTOs;

public sealed record ExtractFeaturesRequest(
    bool OcrEnabled = true,
    string Script = "latin",
    bool Force = false);

public sealed record GeometryFeaturesDto(
    double AreaPx,
    double PerimeterPx,
    int Width,
    int Height,
    double AspectRatio,
    IReadOnlyList<double> Centroid,
    IReadOnlyList<int> BoundingBox,
    double ConvexHullArea,
    double Solidity,
    double PrincipalOrientationDeg,
    int CornerCount,
    IReadOnlyList<IReadOnlyList<double>> Corners,
    int ContourPointsCount,
    double CurvatureMean,
    double CurvatureStd,
    int ApproxStraightSegmentsCount);

public sealed record BoundaryEdgeSegmentDto(
    int SegmentIndex,
    IReadOnlyList<double> StartPoint,
    IReadOnlyList<double> EndPoint,
    double LengthPx,
    double TangentDeg,
    double CurvatureMean,
    double CurvatureStd,
    double Roughness,
    string EdgeClass,
    double EdgeConfidence,
    IReadOnlyList<double> ShapeSignature,
    IReadOnlyList<double> NearEdgeMeanRgb,
    double NearEdgeGradientEnergy);

public sealed record EdgeFeaturesDto(
    string OverallEdgeClass,
    double StraightEdgeRatio,
    double IrregularEdgeRatio,
    int DominantSidesCount,
    IReadOnlyList<BoundaryEdgeSegmentDto> Segments);

public sealed record LineAnchorDto(
    string Orientation,
    double X1,
    double Y1,
    double X2,
    double Y2,
    double LengthPx);

public sealed record VisualFeaturesDto(
    IReadOnlyList<double> RgbHistogram24,
    IReadOnlyList<double> LabMean,
    IReadOnlyList<double> LabStd,
    IReadOnlyList<IReadOnlyList<int>> DominantColorsRgb,
    IReadOnlyList<double> GradientOrientationHist8,
    IReadOnlyList<double> TextureHistogram8,
    double TextureContrast,
    double TextureEntropy,
    int KeypointCount,
    IReadOnlyList<double> KeypointSpatialQuadrants,
    int TableLineCount,
    int HorizontalLineCount,
    int VerticalLineCount,
    double DiagramStrokeDensity,
    double InkCoverageRatio,
    double PhotographicRegionRatio,
    IReadOnlyList<LineAnchorDto> LineContinuityAnchors,
    IReadOnlyList<string> ContentTypeHints);

public sealed record OcrTextBoxDto(
    string Text,
    double Confidence,
    IReadOnlyList<IReadOnlyList<double>> BoxPolygon,
    IReadOnlyList<double> Center,
    double AngleDeg,
    int OrientationBucket);

public sealed record OcrResultDto(
    bool OcrAvailable,
    string EngineBackend,
    string Script,
    string RecognizedText,
    double MeanConfidence,
    int BoxCount,
    double DominantOrientationDeg,
    IReadOnlyList<OcrTextBoxDto> Boxes,
    string Status,
    string Limitations,
    string? FailureReason);

public sealed record FeatureQualityIndicatorsDto(
    double FeatureQualityScore,
    IReadOnlyList<string> MissingSignals,
    double MaskCoverageRatio,
    bool BackgroundLeakPrevented,
    bool IsLowResolutionForOcr);

public sealed record FragmentFeatureDetailDto(
    Guid Id,
    Guid FragmentId,
    string FragmentCode,
    string FeatureVersion,
    string FeatureHash,
    bool HasDebugOverlay,
    string? OcrText,
    GeometryFeaturesDto Geometry,
    EdgeFeaturesDto Edges,
    VisualFeaturesDto Visual,
    OcrResultDto Ocr,
    FeatureQualityIndicatorsDto QualityIndicators,
    double ProcessingMs,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ExtractPageFeaturesResponse(
    Guid PageId,
    IReadOnlyList<FragmentFeatureDetailDto> Features,
    int TotalFragments,
    int TotalExtracted);
