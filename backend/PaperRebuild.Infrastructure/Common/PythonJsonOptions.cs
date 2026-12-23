using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Infrastructure.Common;

internal static class PythonJsonOptions
{
    private static readonly IReadOnlyDictionary<string, string> VisualFieldOverrides =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(VisualFeaturesDto.RgbHistogram24)] = "rgb_histogram_24",
            [nameof(VisualFeaturesDto.GradientOrientationHist8)] = "gradient_orientation_hist_8",
            [nameof(VisualFeaturesDto.TextureHistogram8)] = "texture_histogram_8"
        };

    private static readonly IReadOnlyDictionary<string, string> ProvenanceFieldOverrides =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(FragmentProvenanceRecordDto.AffineMatrix2x3)] = "affine_matrix_2x3"
        };

    public static JsonSerializerOptions SnakeCase { get; } = CreateSnakeCaseOptions();

    private static JsonSerializerOptions CreateSnakeCaseOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(typeInfo =>
        {
            IReadOnlyDictionary<string, string>? overrides = null;
            if (typeInfo.Type == typeof(VisualFeaturesDto))
            {
                overrides = VisualFieldOverrides;
            }
            else if (typeInfo.Type == typeof(FragmentProvenanceRecordDto))
            {
                overrides = ProvenanceFieldOverrides;
            }

            if (overrides is null)
            {
                return;
            }

            foreach (var prop in typeInfo.Properties)
            {
                if (prop.AttributeProvider is System.Reflection.MemberInfo member &&
                    overrides.TryGetValue(member.Name, out var pythonName))
                {
                    prop.Name = pythonName;
                }
            }
        });

        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            TypeInfoResolver = resolver
        };
    }
}
