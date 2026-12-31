using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using RealEstateAI.Api.Data;
using RealEstateAI.Api.Models;
using RealEstateAI.Api.Services;
using Xunit;

namespace RealEstateAI.Api.Tests;

public sealed class AiBudgetTests
{
    [Fact]
    public async Task Kill_switch_stops_model_calls()
    {
        await using var db = await CreateDbAsync();
        var budget = Build(db, new AiLimitOptions { Enabled = false });

        Assert.False(await budget.CanCallModelAsync());
    }

    [Fact]
    public async Task Calls_are_allowed_while_both_ceilings_have_room()
    {
        await using var db = await CreateDbAsync();
        var budget = Build(db, new AiLimitOptions());

        Assert.True(await budget.CanCallModelAsync());
    }

    [Fact]
    public async Task Per_client_ceiling_blocks_only_the_caller_that_spent_it()
    {
        await using var db = await CreateDbAsync();
        var limits = new AiLimitOptions { MonthlyTokenCeilingPerClient = 1000, MonthlyTokenCeilingGlobal = 0 };

        db.AiUsageRecords.Add(Usage("ip:1.1.1.1", 1000, DateTime.UtcNow));
        await db.SaveChangesAsync();

        Assert.False(await Build(db, limits, "1.1.1.1").CanCallModelAsync());
        Assert.True(await Build(db, limits, "2.2.2.2").CanCallModelAsync());
    }

    [Fact]
    public async Task Global_ceiling_blocks_every_caller()
    {
        await using var db = await CreateDbAsync();
        var limits = new AiLimitOptions { MonthlyTokenCeilingPerClient = 0, MonthlyTokenCeilingGlobal = 500 };

        db.AiUsageRecords.Add(Usage("ip:1.1.1.1", 500, DateTime.UtcNow));
        await db.SaveChangesAsync();

        Assert.False(await Build(db, limits, "9.9.9.9").CanCallModelAsync());
    }

    [Fact]
    public async Task Spend_from_an_earlier_month_does_not_count()
    {
        await using var db = await CreateDbAsync();
        var limits = new AiLimitOptions { MonthlyTokenCeilingPerClient = 1000, MonthlyTokenCeilingGlobal = 1000 };

        var now = DateTime.UtcNow;
        var lastMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-1);
        db.AiUsageRecords.Add(Usage("ip:1.1.1.1", 5000, lastMonth));
        await db.SaveChangesAsync();

        Assert.True(await Build(db, limits, "1.1.1.1").CanCallModelAsync());
    }

    [Fact]
    public async Task A_zero_ceiling_disables_that_check()
    {
        await using var db = await CreateDbAsync();
        var limits = new AiLimitOptions { MonthlyTokenCeilingPerClient = 0, MonthlyTokenCeilingGlobal = 0 };

        db.AiUsageRecords.Add(Usage("ip:1.1.1.1", 10_000_000, DateTime.UtcNow));
        await db.SaveChangesAsync();

        Assert.True(await Build(db, limits, "1.1.1.1").CanCallModelAsync());
    }

    [Fact]
    public async Task Recording_stores_tokens_and_the_cost_estimate()
    {
        await using var db = await CreateDbAsync();
        var budget = Build(db, new AiLimitOptions { CostPerMillionTokensUsd = 2m }, "1.1.1.1");

        await budget.RecordAsync("gpt-4o-mini", promptTokens: 400_000, completionTokens: 100_000, succeeded: true);

        var saved = Assert.Single(await db.AiUsageRecords.ToListAsync());
        Assert.Equal("ip:1.1.1.1", saved.ClientKey);
        Assert.Equal(500_000, saved.TotalTokens);
        Assert.Equal(1m, saved.EstimatedCostUsd); // 0.5M tokens at $2/M.
        Assert.True(saved.Succeeded);
    }

    [Fact]
    public async Task An_authenticated_caller_is_metered_by_user_not_ip()
    {
        await using var db = await CreateDbAsync();
        var budget = Build(db, new AiLimitOptions(), "1.1.1.1", userId: "u1");

        Assert.Equal("user:u1", budget.CurrentClientKey());

        await budget.RecordAsync("m", 10, 5, succeeded: true);
        var saved = Assert.Single(await db.AiUsageRecords.ToListAsync());
        Assert.Equal("u1", saved.UserId);
    }

    private static AiBudgetService Build(
        AppDbContext db, AiLimitOptions limits, string ip = "1.1.1.1", string? userId = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(ip);
        if (userId is not null)
        {
            context.User = new System.Security.Claims.ClaimsPrincipal(
                new System.Security.Claims.ClaimsIdentity(
                    new[] { new System.Security.Claims.Claim(
                        System.Security.Claims.ClaimTypes.NameIdentifier, userId) },
                    "test"));
        }

        return new AiBudgetService(
            db, limits, new HttpContextAccessor { HttpContext = context }, NullLogger<AiBudgetService>.Instance);
    }

    private static AiUsageRecord Usage(string clientKey, int tokens, DateTime createdAt) => new()
    {
        ClientKey = clientKey,
        Model = "test",
        PromptTokens = tokens,
        TotalTokens = tokens,
        Succeeded = true,
        CreatedAt = createdAt
    };

    private static async Task<AppDbContext> CreateDbAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }
}
