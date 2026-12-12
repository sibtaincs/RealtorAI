using RealEstateAI.Api.Dtos;

namespace RealEstateAI.Api.Services;

public interface IImageService
{
    Task<UploadResultDto> SaveAsync(IFormFile file);
}

/// <summary>
/// Validation shared by every <see cref="IImageService"/> implementation, so a file
/// rejected on local disk is rejected identically in object storage.
/// </summary>
public static class UploadRules
{
    public static readonly string[] AllowedImages =
        { ".jpg", ".jpeg", ".png", ".webp", ".gif" };

    public static readonly string[] AllowedVideos =
        { ".mp4", ".webm", ".mov" };

    public const long MaxBytes = 5 * 1024 * 1024;

    /// <summary>
    /// Throws <see cref="ArgumentException"/> when the upload is unusable; otherwise
    /// returns the storage object name: a random name, never the client's file name.
    /// </summary>
    public static string ValidateAndBuildObjectName(IFormFile file)
    {
        if (file is null || file.Length == 0)
            throw new ArgumentException("No file was uploaded.");

        if (file.Length > MaxBytes)
            throw new ArgumentException("File must be 5 MB or smaller.");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedImages.Contains(extension) && !AllowedVideos.Contains(extension))
            throw new ArgumentException("Only JPG, PNG, WEBP, GIF images and MP4, WEBM, MOV videos are allowed.");

        return $"{Guid.NewGuid():N}{extension}";
    }

    public static string ContentTypeFor(string objectName) =>
        Path.GetExtension(objectName).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            _ => "image/jpeg"
        };
}

/// <summary>
/// Local-disk storage. Used when object storage is not configured, which keeps
/// development working without credentials. Files under wwwroot/uploads do NOT
/// survive a Render deploy, so this must not be the production implementation.
/// </summary>
public class ImageService : IImageService
{
    private readonly IWebHostEnvironment _env;

    public ImageService(IWebHostEnvironment env)
    {
        _env = env;
    }

    public async Task<UploadResultDto> SaveAsync(IFormFile file)
    {
        var fileName = UploadRules.ValidateAndBuildObjectName(file);

        // WebRootPath is tied to the content root, not the process working directory,
        // so uploads always land where UseStaticFiles() can serve them from.
        var root = !string.IsNullOrWhiteSpace(_env.WebRootPath)
            ? _env.WebRootPath
            : Path.Combine(_env.ContentRootPath, "wwwroot");
        var uploads = Path.Combine(root, "uploads");
        Directory.CreateDirectory(uploads);

        var path = Path.Combine(uploads, fileName);

        await using var stream = File.Create(path);
        await file.CopyToAsync(stream);

        return new UploadResultDto($"/uploads/{fileName}", fileName);
    }
}
