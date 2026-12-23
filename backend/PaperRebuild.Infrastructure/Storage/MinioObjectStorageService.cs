using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Infrastructure.Options;

namespace PaperRebuild.Infrastructure.Storage;

public sealed class MinioObjectStorageService : IObjectStorageService, IDisposable
{
    private readonly StorageOptions _options;
    private readonly AmazonS3Client _internalClient;
    private readonly AmazonS3Client _publicSigningClient;
    private readonly ILogger<MinioObjectStorageService> _logger;
    private readonly SemaphoreSlim _bucketLock = new(1, 1);
    private volatile bool _bucketVerified;

    public MinioObjectStorageService(
        IOptions<StorageOptions> options,
        ILogger<MinioObjectStorageService> logger)
    {
        _options = options.Value;
        _logger = logger;

        var credentials = new BasicAWSCredentials(_options.AccessKey, _options.SecretKey);
        _internalClient = CreateClient(_options.Endpoint, credentials);

        var publicEndpoint = string.IsNullOrWhiteSpace(_options.PublicEndpoint)
            ? _options.Endpoint
            : _options.PublicEndpoint;
        _publicSigningClient = string.Equals(publicEndpoint, _options.Endpoint, StringComparison.OrdinalIgnoreCase)
            ? _internalClient
            : CreateClient(publicEndpoint, credentials);
    }

    public async Task PutObjectAsync(
        string objectKey,
        Stream content,
        string contentType,
        CancellationToken cancellationToken)
    {
        await EnsureBucketExistsAsync(cancellationToken);

        if (content.CanSeek)
        {
            content.Position = 0;
        }

        var request = new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false
        };

        await _internalClient.PutObjectAsync(request, cancellationToken);
    }

    public async Task<Stream> GetObjectAsync(string objectKey, CancellationToken cancellationToken)
    {
        var response = await _internalClient.GetObjectAsync(_options.Bucket, objectKey, cancellationToken);
        return response.ResponseStream;
    }

    public Task<string> GetPresignedReadUrlAsync(
        string objectKey,
        TimeSpan expiresIn,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var endpoint = string.IsNullOrWhiteSpace(_options.PublicEndpoint)
            ? _options.Endpoint
            : _options.PublicEndpoint;
        var isHttps = endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        var request = new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(expiresIn),
            Protocol = isHttps ? Protocol.HTTPS : Protocol.HTTP
        };

        return Task.FromResult(_publicSigningClient.GetPreSignedURL(request));
    }

    public async Task<bool> ObjectExistsAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            await _internalClient.GetObjectMetadataAsync(_options.Bucket, objectKey, cancellationToken);
            return true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(objectKey))
        {
            return;
        }

        try
        {
            await _internalClient.DeleteObjectAsync(_options.Bucket, objectKey, cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Ignore already-deleted keys.
        }
    }

    public async Task<int> CleanupAbandonedMultipartUploadsAsync(
        TimeSpan maxAge,
        CancellationToken cancellationToken)
    {
        await EnsureBucketExistsAsync(cancellationToken);

        var cutoff = DateTime.UtcNow - maxAge;
        var aborted = 0;
        string? keyMarker = null;
        string? uploadIdMarker = null;

        do
        {
            var listResponse = await _internalClient.ListMultipartUploadsAsync(new ListMultipartUploadsRequest
            {
                BucketName = _options.Bucket,
                KeyMarker = keyMarker,
                UploadIdMarker = uploadIdMarker
            }, cancellationToken);

            foreach (var upload in listResponse.MultipartUploads ?? [])
            {
                if (upload.Initiated.HasValue && upload.Initiated.Value.ToUniversalTime() <= cutoff)
                {
                    await _internalClient.AbortMultipartUploadAsync(new AbortMultipartUploadRequest
                    {
                        BucketName = _options.Bucket,
                        Key = upload.Key,
                        UploadId = upload.UploadId
                    }, cancellationToken);
                    aborted++;
                }
            }

            if (listResponse.IsTruncated == true)
            {
                keyMarker = listResponse.NextKeyMarker;
                uploadIdMarker = listResponse.NextUploadIdMarker;
            }
            else
            {
                break;
            }
        }
        while (true);

        if (aborted > 0)
        {
            _logger.LogInformation("Aborted {Count} abandoned multipart uploads in bucket {Bucket}", aborted, _options.Bucket);
        }

        return aborted;
    }

    private async Task EnsureBucketExistsAsync(CancellationToken cancellationToken)
    {
        if (_bucketVerified) return;

        await _bucketLock.WaitAsync(cancellationToken);
        try
        {
            if (_bucketVerified) return;

            var exists = await Amazon.S3.Util.AmazonS3Util.DoesS3BucketExistV2Async(_internalClient, _options.Bucket);
            if (!exists)
            {
                await _internalClient.PutBucketAsync(new PutBucketRequest
                {
                    BucketName = _options.Bucket,
                    CannedACL = S3CannedACL.Private
                }, cancellationToken);
            }

            _bucketVerified = true;
        }
        finally
        {
            _bucketLock.Release();
        }
    }

    private static AmazonS3Client CreateClient(string endpoint, AWSCredentials credentials)
    {
        var config = new AmazonS3Config
        {
            ServiceURL = endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1"
        };
        return new AmazonS3Client(credentials, config);
    }

    public void Dispose()
    {
        _internalClient.Dispose();
        if (!ReferenceEquals(_publicSigningClient, _internalClient))
        {
            _publicSigningClient.Dispose();
        }
        _bucketLock.Dispose();
    }
}
