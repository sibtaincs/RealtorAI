using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using RealEstateAI.Api.Data;
using RealEstateAI.Api.Models;
using RealEstateAI.Api.Services;
using Xunit;

namespace RealEstateAI.Api.Tests;

public sealed class UploadStorageTests
{
    [Fact]
    public void Storage_is_only_configured_when_every_setting_is_present()
    {
        Assert.False(new StorageOptions().IsConfigured);

        var partial = new StorageOptions
        {
            Endpoint = "https://acct.r2.cloudflarestorage.com",
            Bucket = "realestateai",
            AccessKey = "key"
            // SecretKey and PublicBaseUrl missing.
        };
        Assert.False(partial.IsConfigured);

        Assert.True(Configured().IsConfigured);
    }

    [Fact]
    public void Payload_signing_is_only_disabled_on_an_https_endpoint()
    {
        // The SDK throws AmazonClientException if this is set over plain HTTP.
        Assert.True(Configured().CanDisablePayloadSigning);

        var insecure = Configured();
        insecure.Endpoint = "http://localhost:9000";
        Assert.False(insecure.CanDisablePayloadSigning);
    }

    [Fact]
    public void Public_base_url_loses_its_trailing_slash()
    {
        var options = Configured();
        options.PublicBaseUrl = "https://cdn.example.com/";
        Assert.Equal("https://cdn.example.com", options.NormalizedPublicBaseUrl);
    }

    [Fact]
    public void Key_and_public_url_use_the_prefix_and_survive_a_blank_one()
    {
        var options = Configured();
        Assert.Equal("uploads/a.jpg", options.KeyFor("a.jpg"));
        Assert.Equal("https://cdn.example.com/uploads/a.jpg", options.PublicUrlFor("a.jpg"));

        options.Prefix = "/media/";
        Assert.Equal("media/a.jpg", options.KeyFor("a.jpg"));

        options.Prefix = "";
        Assert.Equal("a.jpg", options.KeyFor("a.jpg"));
        Assert.Equal("https://cdn.example.com/a.jpg", options.PublicUrlFor("a.jpg"));
    }

    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("CLIP.MOV")]
    public void Allowed_uploads_get_a_random_object_name_that_keeps_the_extension(string fileName)
    {
        var name = UploadRules.ValidateAndBuildObjectName(FakeFile(fileName, 1024));

        Assert.EndsWith(Path.GetExtension(fileName).ToLowerInvariant(), name);
        // The client's own file name must never become the storage key.
        Assert.DoesNotContain(Path.GetFileNameWithoutExtension(fileName), name);
        Assert.NotEqual(name, UploadRules.ValidateAndBuildObjectName(FakeFile(fileName, 1024)));
    }

    [Fact]
    public void Empty_oversized_and_unsupported_uploads_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => UploadRules.ValidateAndBuildObjectName(FakeFile("a.jpg", 0)));
        Assert.Throws<ArgumentException>(() =>
            UploadRules.ValidateAndBuildObjectName(FakeFile("a.jpg", UploadRules.MaxBytes + 1)));
        Assert.Throws<ArgumentException>(() => UploadRules.ValidateAndBuildObjectName(FakeFile("payload.svg", 10)));
        Assert.Throws<ArgumentException>(() => UploadRules.ValidateAndBuildObjectName(FakeFile("shell.php", 10)));
    }

    [Fact]
    public void Content_type_is_derived_from_the_extension()
    {
        Assert.Equal("image/png", UploadRules.ContentTypeFor("x.png"));
        Assert.Equal("image/webp", UploadRules.ContentTypeFor("x.webp"));
        Assert.Equal("video/mp4", UploadRules.ContentTypeFor("x.mp4"));
        Assert.Equal("image/jpeg", UploadRules.ContentTypeFor("x.jpg"));
    }

    [Fact]
    public async Task Backfill_rewrites_legacy_paths_and_leaves_absolute_urls_alone()
    {
        await using var db = await CreateDbAsync();
        db.Properties.Add(Listing(1, """["/uploads/a.jpg","https://images.unsplash.com/b.jpg"]"""));
        db.Properties.Add(Listing(2, """["https://cdn.example.com/uploads/c.jpg"]"""));
        await db.SaveChangesAsync();

        await UploadUrlBackfill.RunAsync(db, Configured(), NullLogger.Instance);

        Assert.Equal(
            """["https://cdn.example.com/uploads/a.jpg","https://images.unsplash.com/b.jpg"]""",
            (await db.Properties.FindAsync(1))!.ImageUrlsJson);
        Assert.Equal(
            """["https://cdn.example.com/uploads/c.jpg"]""",
            (await db.Properties.FindAsync(2))!.ImageUrlsJson);
    }

    [Fact]
    public async Task Backfill_does_nothing_without_storage_configured()
    {
        await using var db = await CreateDbAsync();
        db.Properties.Add(Listing(1, """["/uploads/a.jpg"]"""));
        await db.SaveChangesAsync();

        await UploadUrlBackfill.RunAsync(db, new StorageOptions(), NullLogger.Instance);

        Assert.Equal("""["/uploads/a.jpg"]""", (await db.Properties.FindAsync(1))!.ImageUrlsJson);
    }

    private static StorageOptions Configured() => new()
    {
        Endpoint = "https://acct.r2.cloudflarestorage.com",
        Bucket = "realestateai",
        AccessKey = "key",
        SecretKey = "secret",
        PublicBaseUrl = "https://cdn.example.com",
        Prefix = "uploads"
    };

    private static IFormFile FakeFile(string fileName, long length)
    {
        var bytes = new byte[Math.Min(length, 16)];
        return new FormFile(new MemoryStream(bytes), 0, length, "file", fileName);
    }

    private static PropertyListing Listing(int id, string imageUrlsJson) => new()
    {
        Id = id, Title = "Test", Description = "Test", Price = 1m,
        Type = "House", ListingType = "Sale", Status = ListingStatus.Active,
        City = "Lahore", Locality = "DHA", Address = "Test", Latitude = 0, Longitude = 0,
        ImageUrlsJson = imageUrlsJson, AgentId = "a1"
    };

    private static async Task<AppDbContext> CreateDbAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        // PropertyListing.AgentId is a required FK, so the owning user must exist first.
        db.Users.Add(new ApplicationUser
        {
            Id = "a1", UserName = "agent@test.pk", Email = "agent@test.pk", FullName = "Agent"
        });
        await db.SaveChangesAsync();
        return db;
    }
}
