using PaperRebuild.Application.Abstractions;

namespace PaperRebuild.Api.Services;

public sealed class CorrelationIdAccessor : ICorrelationIdAccessor
{
    public string CorrelationId { get; set; } = string.Empty;
}
