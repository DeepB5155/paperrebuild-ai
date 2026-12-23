using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.Abstractions;

public sealed record UploadInputFile(
    string FileName,
    string? ClientContentType,
    long Length,
    Func<Stream> OpenStream);

public sealed record UploadLimitsConfig(
    long MaxFileSizeBytes,
    int MaxBatchFileCount,
    int MaxProjectFileCount,
    int MaxImageWidth,
    int MaxImageHeight,
    long MaxTotalPixels);

public sealed record InspectedImageResult(
    string NormalizedExtension,
    string DetectedContentType,
    int Width,
    int Height,
    int? ExifOrientation,
    byte[]? WorkingCopyBytes,
    string? WorkingContentType);

public interface IImageInspectorService
{
    Task<InspectedImageResult> InspectAndPrepareWorkingCopyAsync(
        Stream originalStream,
        string fileName,
        UploadLimitsConfig limits,
        CancellationToken cancellationToken);
}

public interface IObjectStorageService
{
    Task PutObjectAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken);
    Task<Stream> GetObjectAsync(string objectKey, CancellationToken cancellationToken);
    Task<string> GetPresignedReadUrlAsync(string objectKey, TimeSpan expiresIn, CancellationToken cancellationToken);
    Task<bool> ObjectExistsAsync(string objectKey, CancellationToken cancellationToken);
    Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken);
    Task<int> CleanupAbandonedMultipartUploadsAsync(TimeSpan maxAge, CancellationToken cancellationToken);
}

public interface IUploadService
{
    Task<BatchUploadResponse> UploadBatchAsync(
        Guid userId,
        Guid projectId,
        IReadOnlyList<UploadInputFile> files,
        UploadType uploadType,
        Guid? pageId,
        string? idempotencyKey,
        bool allowDuplicates,
        CancellationToken cancellationToken);

    Task<PagedResult<UploadDto>> ListByProjectAsync(
        Guid userId,
        Guid projectId,
        UploadListQuery query,
        CancellationToken cancellationToken);

    Task<UploadDto> GetByIdAsync(Guid userId, Guid uploadId, CancellationToken cancellationToken);

    Task<UploadDto> UpdateAsync(
        Guid userId,
        Guid uploadId,
        UpdateUploadRequest request,
        CancellationToken cancellationToken);

    Task<UploadDto> ReplaceAsync(
        Guid userId,
        Guid uploadId,
        UploadInputFile file,
        CancellationToken cancellationToken);

    Task DeleteAsync(Guid userId, Guid uploadId, CancellationToken cancellationToken);

    Task<SignedUrlResponse> GetSignedReadUrlAsync(Guid userId, Guid uploadId, CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenContentStreamAsync(
        Guid userId,
        Guid uploadId,
        bool workingCopy,
        CancellationToken cancellationToken);

    Task<MultipartCleanupResponse> CleanupAbandonedUploadsAsync(CancellationToken cancellationToken);
}
