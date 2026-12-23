using PaperRebuild.Application.Common;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record UploadFailureItemDto(
    string Filename,
    string ErrorCode,
    string Message,
    Guid? ExistingUploadId = null);

public sealed record BatchUploadResponse(
    IReadOnlyList<UploadDto> Uploaded,
    IReadOnlyList<UploadFailureItemDto> Rejected,
    int TotalSubmitted,
    int TotalSucceeded,
    int TotalRejected);

public sealed record UploadListQuery(
    int Page = 1,
    int PageSize = 20,
    Guid? PageId = null,
    UploadType? UploadType = null,
    bool IncludeReplaced = false,
    SortDirection SortDirection = SortDirection.Desc);

public sealed record UpdateUploadRequest(
    Guid? PageId,
    bool UpdatePageId = false,
    UploadType? UploadType = null);

public sealed record SignedUrlResponse(
    Guid UploadId,
    string Url,
    DateTimeOffset ExpiresAtUtc);

public sealed record MultipartCleanupResponse(
    int AbortedUploadsCount,
    DateTimeOffset CheckedAtUtc);
