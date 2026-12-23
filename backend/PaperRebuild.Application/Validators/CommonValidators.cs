using System.Text.RegularExpressions;
using FluentValidation;
using PaperRebuild.Application.Common;

namespace PaperRebuild.Application.Validators;

public sealed partial class PagedRequestValidator : AbstractValidator<PagedRequest>
{
    public const int MaxPageSize = 100;

    public PagedRequestValidator()
    {
        RuleFor(x => x.Page)
            .GreaterThanOrEqualTo(1)
            .WithMessage("Page must be at least 1.");

        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, MaxPageSize)
            .WithMessage($"PageSize must be between 1 and {MaxPageSize}.");

        RuleFor(x => x.SortBy)
            .MaximumLength(50)
            .Must(v => string.IsNullOrEmpty(v) || SortFieldRegex().IsMatch(v))
            .WithMessage("SortBy may only contain letters, digits, and underscores.");

        RuleFor(x => x.SortDirection)
            .IsInEnum()
            .WithMessage("SortDirection must be Asc or Desc.");

        RuleFor(x => x.Search)
            .MaximumLength(200)
            .WithMessage("Search query cannot exceed 200 characters.");
    }

    [GeneratedRegex("^[a-zA-Z0-9_]+$")]
    private static partial Regex SortFieldRegex();
}

public sealed record DimensionsInput(string? PageSize, int? Width, int? Height);

public sealed class DimensionsInputValidator : AbstractValidator<DimensionsInput>
{
    private static readonly HashSet<string> AllowedPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        "A4", "A3", "Letter", "Custom"
    };

    public DimensionsInputValidator()
    {
        RuleFor(x => x.PageSize)
            .Must(v => string.IsNullOrWhiteSpace(v) || AllowedPresets.Contains(v.Trim()))
            .WithMessage("PageSize must be A4, A3, Letter, or Custom.");

        RuleFor(x => x.Width)
            .InclusiveBetween(100, 50_000)
            .When(x => x.Width.HasValue)
            .WithMessage("Width must be between 100 and 50000 pixels.");

        RuleFor(x => x.Height)
            .InclusiveBetween(100, 50_000)
            .When(x => x.Height.HasValue)
            .WithMessage("Height must be between 100 and 50000 pixels.");

        RuleFor(x => x)
            .Must(x => !string.Equals(x.PageSize?.Trim(), "Custom", StringComparison.OrdinalIgnoreCase)
                       || (x.Width.HasValue && x.Height.HasValue))
            .WithMessage("Custom page size requires both Width and Height.");
    }
}
