using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RealEstateAI.Api.Data;

namespace RealEstateAI.Api.Services;

/// <summary>
/// One-off rewrite of legacy relative upload paths (M1.2).
/// Listings created before object storage stored "/uploads/&lt;file&gt;", which resolved
/// against the API origin and broke on every Render redeploy. Once a public bucket
/// origin is configured, those values are rewritten to absolute bucket URLs.
/// Idempotent: absolute URLs are left untouched, so it is safe on every startup.
/// </summary>
public static class UploadUrlBackfill
{
    private const string LegacyPrefix = "/uploads/";

    public static async Task RunAsync(AppDbContext db, StorageOptions storage, ILogger logger)
    {
        if (!storage.IsConfigured)
            return;

        var listings = await db.Properties
            .Where(p => p.ImageUrlsJson != null && p.ImageUrlsJson.Contains(LegacyPrefix))
            .ToListAsync();

        if (listings.Count == 0)
            return;

        var rewritten = 0;

        foreach (var listing in listings)
        {
            string[]? urls;
            try
            {
                urls = JsonSerializer.Deserialize<string[]>(listing.ImageUrlsJson!);
            }
            catch (JsonException)
            {
                logger.LogWarning("Listing {Id} has unparseable ImageUrlsJson; left as is", listing.Id);
                continue;
            }

            if (urls is null || urls.Length == 0)
                continue;

            var changed = false;
            for (var i = 0; i < urls.Length; i++)
            {
                if (!urls[i].StartsWith(LegacyPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                // Same key layout the upload path writes, so old and new files resolve alike.
                urls[i] = storage.PublicUrlFor(urls[i][LegacyPrefix.Length..]);
                changed = true;
            }

            if (!changed)
                continue;

            listing.ImageUrlsJson = JsonSerializer.Serialize(urls);
            rewritten++;
        }

        if (rewritten == 0)
            return;

        await db.SaveChangesAsync();
        logger.LogInformation(
            "Rewrote legacy /uploads/ image paths on {Count} listing(s) to {Base}",
            rewritten, storage.NormalizedPublicBaseUrl);
    }
}
