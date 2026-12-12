using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using RealEstateAI.Api.Dtos;

namespace RealEstateAI.Api.Services;

/// <summary>
/// Bound from the "Storage" configuration section. Any S3-compatible endpoint works;
/// Cloudflare R2 is the deployed target (M1.2).
/// </summary>
public sealed class StorageOptions
{
    /// <summary>R2: https://&lt;account-id&gt;.r2.cloudflarestorage.com</summary>
    public string? Endpoint { get; set; }
    public string? Bucket { get; set; }
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }

    /// <summary>
    /// Public read origin for the bucket: the r2.dev subdomain or a custom domain.
    /// Stored URLs are built from this, so it must stay stable.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>Key prefix inside the bucket.</summary>
    public string Prefix { get; set; } = "uploads";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Endpoint) &&
        !string.IsNullOrWhiteSpace(Bucket) &&
        !string.IsNullOrWhiteSpace(AccessKey) &&
        !string.IsNullOrWhiteSpace(SecretKey) &&
        !string.IsNullOrWhiteSpace(PublicBaseUrl);

    /// <summary>PublicBaseUrl without a trailing slash.</summary>
    public string NormalizedPublicBaseUrl => (PublicBaseUrl ?? string.Empty).TrimEnd('/');

    /// <summary>The bucket key for an object name, including the configured prefix.</summary>
    public string KeyFor(string objectName) =>
        string.IsNullOrWhiteSpace(Prefix) ? objectName : $"{Prefix.Trim('/')}/{objectName}";

    /// <summary>The absolute, publicly readable URL that gets stored on the listing.</summary>
    public string PublicUrlFor(string objectName) => $"{NormalizedPublicBaseUrl}/{KeyFor(objectName)}";

    /// <summary>
    /// The SDK refuses DisablePayloadSigning over plain HTTP, so it can only be used on
    /// an HTTPS endpoint — which R2 always is. An http:// endpoint keeps normal signing.
    /// </summary>
    public bool CanDisablePayloadSigning =>
        (Endpoint ?? string.Empty).StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Stores uploads in S3-compatible object storage and returns an absolute CDN URL.
/// The absolute URL matters: the frontend assetUrl() passes http(s) through untouched
/// and AiService fetches absolute URLs over HTTP, so nothing downstream changes.
/// </summary>
public class ObjectStorageImageService : IImageService
{
    private readonly IAmazonS3 _s3;
    private readonly StorageOptions _options;
    private readonly ILogger<ObjectStorageImageService> _logger;

    public ObjectStorageImageService(
        IAmazonS3 s3,
        StorageOptions options,
        ILogger<ObjectStorageImageService> logger)
    {
        _s3 = s3;
        _options = options;
        _logger = logger;
    }

    public async Task<UploadResultDto> SaveAsync(IFormFile file)
    {
        var objectName = UploadRules.ValidateAndBuildObjectName(file);
        var key = _options.KeyFor(objectName);

        await using var stream = file.OpenReadStream();

        try
        {
            await _s3.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _options.Bucket,
                Key = key,
                InputStream = stream,
                ContentType = UploadRules.ContentTypeFor(objectName),
                DisablePayloadSigning = _options.CanDisablePayloadSigning // R2 rejects streaming chunked signatures.
            });
        }
        // Every way the write can fail must end as one InvalidOperationException, or the
        // controller returns an unhandled 500. AmazonServiceException covers rejections by
        // the bucket; AmazonClientException covers SDK-side refusals (such as the HTTPS
        // requirement that DisablePayloadSigning imposes); SDK v4 lets transport failures
        // through unwrapped, so HttpRequestException and request timeouts count too.
        catch (Exception ex) when (ex is AmazonServiceException
                                      or AmazonClientException
                                      or HttpRequestException
                                      or TaskCanceledException)
        {
            _logger.LogError(ex, "Upload to object storage failed for key {Key}", key);
            throw new InvalidOperationException("Upload storage is unavailable. Try again.", ex);
        }

        return new UploadResultDto(_options.PublicUrlFor(objectName), objectName);
    }
}
