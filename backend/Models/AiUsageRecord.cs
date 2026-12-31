namespace RealEstateAI.Api.Models;

/// <summary>
/// One model call, recorded for the monthly token ceiling and cost reporting (M1.5).
/// Written by AiBudgetService from the single call site in AiService.CallModelAsync.
/// </summary>
public class AiUsageRecord
{
    public int Id { get; set; }

    /// <summary>Null for anonymous callers, who are metered by <see cref="ClientKey"/>.</summary>
    public string? UserId { get; set; }

    /// <summary>
    /// "user:&lt;id&gt;" or "ip:&lt;address&gt;" — the quota partition. Keeping the partition
    /// rather than the bare address means no raw IP is needed to enforce the ceiling.
    /// </summary>
    public string ClientKey { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }

    /// <summary>Estimated USD cost, from Ai:Limits:CostPerMillionTokensUsd.</summary>
    public decimal EstimatedCostUsd { get; set; }

    public bool Succeeded { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
