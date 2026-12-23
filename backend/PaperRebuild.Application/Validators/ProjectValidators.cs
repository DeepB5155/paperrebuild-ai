using FluentValidation;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.Validators;

public static class PageSizePresetResolver
{
    public static readonly IReadOnlyDictionary<string, (int Width, int Height)> Presets =
        new Dictionary<string, (int Width, int Height)>(StringComparer.OrdinalIgnoreCase)
        {
            ["A4"] = (2480, 3508),
            ["A3"] = (3508, 4961),
            ["Letter"] = (2550, 3300)
        };

    public static readonly IReadOnlySet<string> AllowedContentTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "text", "handwriting", "tables", "diagrams", "images", "mixed"
    };

    public static (string NormalizedPreset, int Width, int Height) Resolve(string? preset, int? width, int? height)
    {
        var raw = string.IsNullOrWhiteSpace(preset) ? "A4" : preset.Trim();
        if (Presets.TryGetValue(raw, out var dims))
        {
            var canonical = Presets.Keys.First(k => string.Equals(k, raw, StringComparison.OrdinalIgnoreCase));
            return (canonical, width ?? dims.Width, height ?? dims.Height);
        }

        if (string.Equals(raw, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            return ("Custom", width ?? 2480, height ?? 3508);
        }

        return ("A4", 2480, 3508);
    }

    public static bool IsSupportedPreset(string? preset)
    {
        if (string.IsNullOrWhiteSpace(preset)) return true;
        var trimmed = preset.Trim();
        return Presets.ContainsKey(trimmed) || string.Equals(trimmed, "Custom", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class CreateProjectRequestValidator : AbstractValidator<CreateProjectRequest>
{
    public CreateProjectRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Project name is required.")
            .MinimumLength(2).WithMessage("Project name must be at least 2 characters.")
            .MaximumLength(200).WithMessage("Project name cannot exceed 200 characters.");

        RuleFor(x => x.Description)
            .MaximumLength(2000).WithMessage("Description cannot exceed 2000 characters.")
            .When(x => x.Description is not null);

        RuleFor(x => x.InputMode).IsInEnum();
        RuleFor(x => x.OutputMode).IsInEnum();
        RuleFor(x => x.PageMode).IsInEnum();
        RuleFor(x => x.CutType).IsInEnum();

        RuleFor(x => x.ContentTypes)
            .Must(list => list is null || list.All(c => !string.IsNullOrWhiteSpace(c) && PageSizePresetResolver.AllowedContentTypes.Contains(c.Trim())))
            .WithMessage("ContentTypes may only include: text, handwriting, tables, diagrams, images, mixed.");

        RuleFor(x => x.DefaultPageSize)
            .Must(PageSizePresetResolver.IsSupportedPreset)
            .WithMessage("DefaultPageSize must be A4, A3, Letter, or Custom.");

        RuleFor(x => x.DefaultPageWidth)
            .InclusiveBetween(100, 50_000)
            .When(x => x.DefaultPageWidth.HasValue)
            .WithMessage("DefaultPageWidth must be between 100 and 50000 pixels.");

        RuleFor(x => x.DefaultPageHeight)
            .InclusiveBetween(100, 50_000)
            .When(x => x.DefaultPageHeight.HasValue)
            .WithMessage("DefaultPageHeight must be between 100 and 50000 pixels.");

        RuleFor(x => x)
            .Must(x => !string.Equals(x.DefaultPageSize?.Trim(), "Custom", StringComparison.OrdinalIgnoreCase)
                       || (x.DefaultPageWidth.HasValue && x.DefaultPageHeight.HasValue))
            .WithMessage("Custom page size requires both DefaultPageWidth and DefaultPageHeight.");

        RuleFor(x => x.InitialPageCount)
            .InclusiveBetween(1, 200)
            .WithMessage("InitialPageCount must be between 1 and 200.");

        RuleFor(x => x)
            .Must(x => x.PageMode != PageMode.Single || x.InitialPageCount == 1)
            .WithMessage("Single-page projects must start with InitialPageCount = 1.");
    }
}

public sealed class UpdateProjectRequestValidator : AbstractValidator<UpdateProjectRequest>
{
    public UpdateProjectRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Project name is required.")
            .MinimumLength(2).WithMessage("Project name must be at least 2 characters.")
            .MaximumLength(200).WithMessage("Project name cannot exceed 200 characters.");

        RuleFor(x => x.Description)
            .MaximumLength(2000)
            .When(x => x.Description is not null);

        RuleFor(x => x.InputMode).IsInEnum();
        RuleFor(x => x.OutputMode).IsInEnum();
        RuleFor(x => x.PageMode).IsInEnum();
        RuleFor(x => x.CutType).IsInEnum();

        RuleFor(x => x.ContentTypes)
            .NotNull()
            .Must(list => list.All(c => !string.IsNullOrWhiteSpace(c) && PageSizePresetResolver.AllowedContentTypes.Contains(c.Trim())))
            .WithMessage("ContentTypes may only include: text, handwriting, tables, diagrams, images, mixed.");

        RuleFor(x => x.DefaultPageSize)
            .NotEmpty()
            .Must(PageSizePresetResolver.IsSupportedPreset)
            .WithMessage("DefaultPageSize must be A4, A3, Letter, or Custom.");

        RuleFor(x => x.DefaultPageWidth)
            .InclusiveBetween(100, 50_000)
            .When(x => x.DefaultPageWidth.HasValue);

        RuleFor(x => x.DefaultPageHeight)
            .InclusiveBetween(100, 50_000)
            .When(x => x.DefaultPageHeight.HasValue);

        RuleFor(x => x)
            .Must(x => !string.Equals(x.DefaultPageSize?.Trim(), "Custom", StringComparison.OrdinalIgnoreCase)
                       || (x.DefaultPageWidth.HasValue && x.DefaultPageHeight.HasValue))
            .WithMessage("Custom page size requires both DefaultPageWidth and DefaultPageHeight.");
    }
}

public sealed class ProjectListQueryValidator : AbstractValidator<ProjectListQuery>
{
    private static readonly HashSet<string> AllowedSortFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "createdAt", "updatedAt", "name", "status"
    };

    public ProjectListQueryValidator(PagedRequestValidator pagedValidator)
    {
        RuleFor(x => new PagedRequest(x.Page, x.PageSize, x.SortBy, x.SortDirection, x.Search))
            .SetValidator(pagedValidator);

        RuleFor(x => x.SortBy)
            .Must(s => string.IsNullOrWhiteSpace(s) || AllowedSortFields.Contains(s.Trim()))
            .WithMessage("SortBy must be one of: createdAt, updatedAt, name, status.");

        RuleFor(x => x.Status)
            .IsInEnum()
            .When(x => x.Status.HasValue);
    }
}

public sealed class CreatePageRequestValidator : AbstractValidator<CreatePageRequest>
{
    public CreatePageRequestValidator()
    {
        RuleFor(x => x.PageNumber)
            .InclusiveBetween(1, 1000)
            .When(x => x.PageNumber.HasValue);

        RuleFor(x => x.PageSize)
            .Must(PageSizePresetResolver.IsSupportedPreset)
            .WithMessage("PageSize must be A4, A3, Letter, or Custom.");

        RuleFor(x => x.Width)
            .InclusiveBetween(100, 50_000)
            .When(x => x.Width.HasValue);

        RuleFor(x => x.Height)
            .InclusiveBetween(100, 50_000)
            .When(x => x.Height.HasValue);

        RuleFor(x => x)
            .Must(x => !string.Equals(x.PageSize?.Trim(), "Custom", StringComparison.OrdinalIgnoreCase)
                       || (x.Width.HasValue && x.Height.HasValue))
            .WithMessage("Custom page size requires both Width and Height.");
    }
}

public sealed class UpdatePageRequestValidator : AbstractValidator<UpdatePageRequest>
{
    public UpdatePageRequestValidator()
    {
        RuleFor(x => x.PageNumber)
            .InclusiveBetween(1, 1000)
            .When(x => x.PageNumber.HasValue);

        RuleFor(x => x.PageSize)
            .Must(PageSizePresetResolver.IsSupportedPreset)
            .WithMessage("PageSize must be A4, A3, Letter, or Custom.");

        RuleFor(x => x.Width)
            .InclusiveBetween(100, 50_000)
            .When(x => x.Width.HasValue);

        RuleFor(x => x.Height)
            .InclusiveBetween(100, 50_000)
            .When(x => x.Height.HasValue);

        RuleFor(x => x.Status)
            .IsInEnum()
            .When(x => x.Status.HasValue);

        RuleFor(x => x)
            .Must(x => !string.Equals(x.PageSize?.Trim(), "Custom", StringComparison.OrdinalIgnoreCase)
                       || (x.Width.HasValue && x.Height.HasValue))
            .WithMessage("Custom page size requires both Width and Height.");
    }
}

public sealed class ReorderPagesRequestValidator : AbstractValidator<ReorderPagesRequest>
{
    public ReorderPagesRequestValidator()
    {
        RuleFor(x => x.OrderedPageIds)
            .NotNull()
            .NotEmpty().WithMessage("OrderedPageIds must contain at least one page ID.");

        RuleFor(x => x.OrderedPageIds)
            .Must(ids => ids.All(id => id != Guid.Empty))
            .WithMessage("OrderedPageIds cannot contain empty GUIDs.")
            .Must(ids => ids.Distinct().Count() == ids.Count)
            .WithMessage("OrderedPageIds cannot contain duplicate page IDs.");
    }
}
