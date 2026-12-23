using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Exceptions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Processing;

namespace PaperRebuild.Infrastructure.Uploads;

public sealed class ImageInspectorService : IImageInspectorService
{
    private sealed record SupportedFormat(string Extension, string MimeType, string[] AllowedFileExtensions);

    private static readonly SupportedFormat JpegFormat = new("jpg", "image/jpeg", [".jpg", ".jpeg"]);
    private static readonly SupportedFormat PngFormat = new("png", "image/png", [".png"]);
    private static readonly SupportedFormat WebpFormat = new("webp", "image/webp", [".webp"]);
    private static readonly SupportedFormat TiffFormat = new("tiff", "image/tiff", [".tif", ".tiff"]);

    public async Task<InspectedImageResult> InspectAndPrepareWorkingCopyAsync(
        Stream originalStream,
        string fileName,
        UploadLimitsConfig limits,
        CancellationToken cancellationToken)
    {
        if (!originalStream.CanSeek)
        {
            throw new DomainValidationException("Upload stream must be seekable for inspection.");
        }

        originalStream.Position = 0;
        var header = new byte[16];
        var bytesRead = await originalStream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        var signatureFormat = DetectByMagicBytes(header.AsSpan(0, bytesRead));
        if (signatureFormat is null)
        {
            throw new DomainValidationException(
                "Unsupported or invalid image signature. Allowed formats: JPEG, PNG, WebP, TIFF.");
        }

        var fileExt = Path.GetExtension(fileName ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(fileExt) || !signatureFormat.AllowedFileExtensions.Contains(fileExt))
        {
            throw new DomainValidationException(
                $"File extension '{fileExt}' does not match detected {signatureFormat.MimeType} content.");
        }

        originalStream.Position = 0;
        ImageInfo info;
        try
        {
            info = await Image.IdentifyAsync(originalStream, cancellationToken)
                ?? throw new DomainValidationException("Unable to read image metadata.");
        }
        catch (DomainValidationException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new DomainValidationException("File is corrupted or not a valid image.");
        }

        if (info.Width <= 0 || info.Height <= 0)
        {
            throw new DomainValidationException("Image dimensions must be positive.");
        }

        if (info.Width > limits.MaxImageWidth || info.Height > limits.MaxImageHeight)
        {
            throw new DomainValidationException(
                $"Image dimensions ({info.Width}x{info.Height}) exceed maximum allowed ({limits.MaxImageWidth}x{limits.MaxImageHeight}).");
        }

        var totalPixels = (long)info.Width * info.Height;
        if (totalPixels > limits.MaxTotalPixels)
        {
            throw new DomainValidationException(
                $"Image pixel count ({totalPixels}) exceeds maximum allowed ({limits.MaxTotalPixels}).");
        }

        var decodedFormat = await Image.DetectFormatAsync(ResetAndReturn(originalStream), cancellationToken);
        VerifyFormatMatchesSignature(decodedFormat, signatureFormat);

        originalStream.Position = 0;
        using var image = await DecodeSafelyAsync(originalStream, cancellationToken);

        int? exifOrientation = null;
        if (image.Metadata.ExifProfile is not null &&
            image.Metadata.ExifProfile.TryGetValue(ExifTag.Orientation, out var orientationValue))
        {
            exifOrientation = orientationValue.Value;
        }

        byte[]? workingBytes = null;
        string? workingContentType = null;
        var finalWidth = image.Width;
        var finalHeight = image.Height;

        if (exifOrientation.HasValue && exifOrientation.Value > 1 && exifOrientation.Value <= 8)
        {
            using var oriented = image.Clone(ctx => ctx.AutoOrient());
            finalWidth = oriented.Width;
            finalHeight = oriented.Height;

            await using var ms = new MemoryStream();
            await oriented.SaveAsPngAsync(ms, cancellationToken);
            workingBytes = ms.ToArray();
            workingContentType = "image/png";
        }

        originalStream.Position = 0;

        return new InspectedImageResult(
            signatureFormat.Extension,
            signatureFormat.MimeType,
            finalWidth,
            finalHeight,
            exifOrientation,
            workingBytes,
            workingContentType);
    }

    private static Stream ResetAndReturn(Stream stream)
    {
        stream.Position = 0;
        return stream;
    }

    private static async Task<Image> DecodeSafelyAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            return await Image.LoadAsync(stream, cancellationToken);
        }
        catch (Exception)
        {
            throw new DomainValidationException("Image payload could not be decoded cleanly.");
        }
    }

    private static SupportedFormat? DetectByMagicBytes(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return JpegFormat;
        }

        if (header.Length >= 8 &&
            header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
            header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
        {
            return PngFormat;
        }

        if (header.Length >= 12 &&
            header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F' &&
            header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P')
        {
            return WebpFormat;
        }

        if (header.Length >= 4 &&
            ((header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0x00) ||
             (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2A)))
        {
            return TiffFormat;
        }

        return null;
    }

    private static void VerifyFormatMatchesSignature(IImageFormat? decodedFormat, SupportedFormat signatureFormat)
    {
        var matches = signatureFormat.MimeType switch
        {
            "image/jpeg" => decodedFormat is JpegFormat,
            "image/png" => decodedFormat is PngFormat,
            "image/webp" => decodedFormat is WebpFormat,
            "image/tiff" => decodedFormat is TiffFormat,
            _ => false
        };

        if (!matches)
        {
            throw new DomainValidationException("Image header does not match its internal format.");
        }
    }
}
