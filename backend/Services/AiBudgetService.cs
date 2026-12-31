using Microsoft.EntityFrameworkCore;
using RealEstateAI.Api.Data;
using RealEstateAI.Api.Models;

namespace RealEstateAI.Api.Services;

/// <summary>Bound from the "Ai:Limits" configuration section (M1.5).</summary>
public sealed class AiLimitOptions
{
    /// <summary>Global kill switch. False stops every model call; the local agent still answers.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Monthly token ceiling for one caller (user id or IP). 0 disables the per-caller check.</summary>
    public int MonthlyTokenCeilingPerClient { get; set; } = 200_000;

    /// <summary>Monthly token ceiling across all callers. 0 disables the global check.</summary>
    public int MonthlyTokenCeilingGlobal { get; set; } = 5_000_000;

    /// <summary>Used to turn tokens into the logged cost estimate.</summary>
    public decimal CostPerMillionTokensUsd { get; set; } = 0.60m;
}

public interface IAiBudgetService
{
    /// <summary>The quota partition for the current caller: "user:&lt;id&gt;" or "ip:&lt;address&gt;".</summary>
    string CurrentClientKey();

    /// <summary>
    /// False when the kill switch is off or a monthly ceiling is already spent, in which
    /// case the caller must fall back to the local agent instead of calling the model.
    /// </summary>
    Task<bool> CanCallModelAsync();

    Task RecordAsync(string model, int promptTokens, int completionTokens, bool succeeded);
}

public class AiBudgetService : IAiBudgetService
{
    private readonly AppDbContext _db;
    private readonly AiLimitOptions _limits;
    private readonly IHttpContextAccessor _http;
    private readonly ILogger<AiBudgetService> _logger;

    public AiBudgetService(
        AppDbContext db,
        AiLimitOptions limits,
        IHttpContextAccessor http,
        ILogger<AiBudgetService> logger)
    {
        _db = db;
        _limits = limits;
        _http = http;
        _logger = logger;
    }

    public string CurrentClientKey()
    {
        var context = _http.HttpContext;
        if (context is null) return "system";

        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return !string.IsNullOrWhiteSpace(userId)
            ? $"user:{userId}"
            : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
    }

    public async Task<bool> CanCallModelAsync()
    {
        if (!_limits.Enabled)
        {
            _logger.LogWarning("AI kill switch is on (Ai:Limits:Enabled=false); using the local agent");
            return false;
        }

        // Calendar month in UTC, matching how provider invoices are cut.
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        if (_limits.MonthlyTokenCeilingGlobal > 0)
        {
            var globalTokens = await _db.AiUsageRecords
                .Where(r => r.CreatedAt >= monthStart)
                .SumAsync(r => (int?)r.TotalTokens) ?? 0;

            if (globalTokens >= _limits.MonthlyTokenCeilingGlobal)
            {
                _logger.LogError(
                    "Global monthly AI token ceiling reached ({Used}/{Ceiling}); using the local agent",
                    globalTokens, _limits.MonthlyTokenCeilingGlobal);
                return false;
            }
        }

        if (_limits.MonthlyTokenCeilingPerClient > 0)
        {
            var clientKey = CurrentClientKey();
            var clientTokens = await _db.AiUsageRecords
                .Where(r => r.ClientKey == clientKey && r.CreatedAt >= monthStart)
                .SumAsync(r => (int?)r.TotalTokens) ?? 0;

            if (clientTokens >= _limits.MonthlyTokenCeilingPerClient)
            {
                _logger.LogWarning(
                    "Caller {ClientKey} reached its monthly AI token ceiling ({Used}/{Ceiling})",
                    clientKey, clientTokens, _limits.MonthlyTokenCeilingPerClient);
                return false;
            }
        }

        return true;
    }

    public async Task RecordAsync(string model, int promptTokens, int completionTokens, bool succeeded)
    {
        var total = promptTokens + completionTokens;

        var record = new AiUsageRecord
        {
            UserId = _http.HttpContext?.User
                .FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
            ClientKey = CurrentClientKey(),
            Model = model,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            TotalTokens = total,
            EstimatedCostUsd = total / 1_000_000m * _limits.CostPerMillionTokensUsd,
            Succeeded = succeeded
        };

        _db.AiUsageRecords.Add(record);

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            // Metering must never break the answer the caller is waiting for.
            _logger.LogError(ex, "Could not record AI usage for {ClientKey}", record.ClientKey);
        }
    }
}
