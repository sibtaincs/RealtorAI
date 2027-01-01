using Amazon.Runtime;
using Amazon.S3;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using RealEstateAI.Api.Data;
using RealEstateAI.Api.Middleware;
using RealEstateAI.Api.Models;
using RealEstateAI.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Database — PostgreSQL everywhere. Local development uses the container in
// docker-compose.yml; Render injects its own managed instance. One provider
// means one set of migrations and no local/production schema drift.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
                       ?? throw new InvalidOperationException(
                           "ConnectionStrings:DefaultConnection is required (PostgreSQL). " +
                           "For local development run: docker compose up -d db");

if (connectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
    connectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
{
    // Render's internal connection string omits the port, so Uri.Port is -1.
    // Npgsql rejects that, so fall back to the PostgreSQL default (5432).
    var uri = new Uri(connectionString);
    var userInfo = uri.UserInfo.Split(':', 2);
    var port = uri.Port > 0 ? uri.Port : 5432;
    var database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
    var username = Uri.UnescapeDataString(userInfo[0]);
    var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty;
    connectionString =
        $"Host={uri.Host};Port={port};Database={database};" +
        $"Username={username};Password={password};SSL Mode=Prefer";
}

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(3)));

// Identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequiredLength = 6;
    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

// JWT authentication
var jwtKey = builder.Configuration["Jwt:Key"]!;
builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
    };
});

builder.Services.AddAuthorization();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<RequestMetrics>();

// Application services
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IPropertyService, PropertyService>();
builder.Services.AddScoped<NearbyService>();
builder.Services.AddScoped<ILeadService, LeadService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(
    builder.Configuration.GetSection("Ai:Limits").Get<AiLimitOptions>() ?? new AiLimitOptions());
builder.Services.AddScoped<IAiBudgetService, AiBudgetService>();
builder.Services.AddScoped<IAiService, AiService>();
// RAG embeddings (M2). A typed client, because the embeddings endpoint needs its own
// timeout: the shared AddHttpClient() default would leave a reindex hanging on a dead
// Ollama for 100 seconds per batch instead of degrading to the local hashing embedder.
builder.Services.AddSingleton(
    builder.Configuration.GetSection("Ai:Embedding").Get<EmbeddingOptions>() ?? new EmbeddingOptions());
builder.Services.AddHttpClient<IEmbeddingService, EmbeddingService>();
builder.Services.AddSingleton(
    builder.Configuration.GetSection("Ai:Rag").Get<RagOptions>() ?? new RagOptions());
builder.Services.AddScoped<IRagIndexer, RagIndexer>();
builder.Services.AddScoped<IRetrievalService, RetrievalService>();
builder.Services.AddHostedService<RagIndexWorker>();
// Uploads: S3-compatible object storage (Cloudflare R2) when configured, local disk
// otherwise. Render has no persistent disk, so the local path loses every file on
// redeploy — production must have the Storage section set.
var storageOptions = builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
builder.Services.AddSingleton(storageOptions);
if (storageOptions.IsConfigured)
{
    builder.Services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(
        new BasicAWSCredentials(storageOptions.AccessKey, storageOptions.SecretKey),
        new AmazonS3Config
        {
            ServiceURL = storageOptions.Endpoint,
            ForcePathStyle = true,          // R2 does not support virtual-host style buckets.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        }));
    builder.Services.AddScoped<IImageService, ObjectStorageImageService>();
}
else
{
    builder.Services.AddScoped<IImageService, ImageService>();
}

builder.Services.AddScoped<IDocumentService, DocumentService>();
builder.Services.AddScoped<ISavedSearchService, SavedSearchService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IWhatsAppService, WhatsAppService>();
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();
builder.Services.AddScoped<INotificationPreferenceService, NotificationPreferenceService>();
builder.Services.AddScoped<IAlertDeliveryService, AlertDeliveryService>();
builder.Services.AddScoped<ITrustService, TrustService>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddScoped<IAgentService, AgentService>();
builder.Services.AddScoped<IReviewService, ReviewService>();
builder.Services.AddScoped<IReportService, ReportService>();
builder.Services.AddScoped<IModerationService, ModerationService>();
builder.Services.AddScoped<IContentService, ContentService>();
builder.Services.AddScoped<IMasterDataService, MasterDataService>();
builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<IWebSearchService, WebSearchService>();
builder.Services.AddScoped<ILeaseService, LeaseService>();
builder.Services.AddScoped<IVisitService, VisitService>();
builder.Services.AddHostedService<AlertWorker>();

builder.Services.AddMemoryCache();
builder.Services.AddControllers()
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Partition by signed-in user, falling back to client IP. A single constant key
    // would make one abuser's traffic lock out every other caller.
    static string PartitionKey(HttpContext context) =>
        context.User.Identity?.IsAuthenticated == true
            ? $"user:{context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? context.User.Identity.Name}"
            : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

    options.AddPolicy("auth-login", context => RateLimitPartition.GetFixedWindowLimiter(
        PartitionKey(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));

    // Every AI endpoint is anonymous and each request costs model tokens, so this is
    // the first line of cost defence; AiBudgetService enforces the monthly ceiling.
    options.AddPolicy("ai", context => RateLimitPartition.GetFixedWindowLimiter(
        PartitionKey(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));

    // Anonymous or cheap-to-send content: leads, inquiries, reviews, reports.
    options.AddPolicy("submit", context => RateLimitPartition.GetFixedWindowLimiter(
        PartitionKey(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) }));

    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message = "Too many requests. Try again in a minute." }, token);
    };
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

var allowedOrigins = (builder.Configuration["Cors:AllowedOrigins"]
                      ?? "http://localhost:4200,http://localhost:4201")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

builder.Services.AddCors(options =>
{
    options.AddPolicy("AngularClient", policy =>
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .WithExposedHeaders("X-Correlation-Id"));
});

var app = builder.Build();

// Seed database on startup (safe to run every time)
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    await DbSeeder.SeedAsync(
        services.GetRequiredService<AppDbContext>(),
        services.GetRequiredService<UserManager<ApplicationUser>>(),
        services.GetRequiredService<RoleManager<IdentityRole>>());

    await UploadUrlBackfill.RunAsync(
        services.GetRequiredService<AppDbContext>(),
        services.GetRequiredService<StorageOptions>(),
        services.GetRequiredService<ILoggerFactory>().CreateLogger("UploadUrlBackfill"));
}

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.MapOpenApi();
}

app.UseMiddleware<RequestObservabilityMiddleware>();
app.UseStaticFiles();
app.UseCors("AngularClient");
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// Friendly root response so the service URL never shows a bare "Not Found".
app.MapGet("/", () => Results.Ok(new
{
    service = "RealEstateAI API",
    status = "ok",
    health = "/api/health",
    properties = "/api/properties",
    time = DateTime.UtcNow
}));

// Lightweight liveness probe used by Render's health check and uptime monitors.
app.MapGet("/api/health", (RequestMetrics metrics) => Results.Ok(new
{
    status = "ok",
    time = DateTime.UtcNow,
    metrics = metrics.Snapshot()
}));

app.MapControllers();

app.Run();

// Public entry point for WebApplicationFactory<Program> in the integration tests.
public partial class Program;
