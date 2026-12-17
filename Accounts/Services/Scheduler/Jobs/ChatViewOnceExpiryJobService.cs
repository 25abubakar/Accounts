using Accounts.Data;
using Accounts.Services.Services;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Scheduler.Jobs;

public sealed class ChatViewOnceExpiryJobService(
    IServiceScopeFactory scopeFactory,
    IWebHostEnvironment environment,
    ILogger<ChatViewOnceExpiryJobService> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rulesByTenant = await db.ChatRuleSettings
            .IgnoreQueryFilters()
            .AsNoTracking()
            .ToDictionaryAsync(item => item.TenantId, cancellationToken);
        var now = DateTime.UtcNow;
        var candidates = await db.ChatAttachments
            .IgnoreQueryFilters()
            .Where(item =>
                item.IsViewOnce &&
                item.ViewOnceConsumedOnUtc == null &&
                item.ViewOnceExpiredOnUtc == null)
            .OrderBy(item => item.CreatedOnUtc)
            .Take(500)
            .ToListAsync(cancellationToken);

        var expired = candidates.Where(item =>
        {
            var expiryHours = rulesByTenant.TryGetValue(item.TenantId, out var rule)
                ? rule.ViewOnceUnopenedExpiryHours
                : 14 * 24;
            return now >= item.CreatedOnUtc.AddHours(expiryHours);
        }).ToList();
        if (expired.Count == 0) return;

        foreach (var attachment in expired)
        {
            DeletePhysicalFile(attachment.FilePath);
            attachment.FilePath = string.Empty;
            attachment.ViewOnceExpiredOnUtc = now;
        }
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Expired and wiped {Count} unopened View Once chat attachment(s).", expired.Count);
    }

    private void DeletePhysicalFile(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return;
        if (ChatAttachmentStorage.TryResolvePhysicalPath(
                environment, relativePath, originalFileName: null, out var fullPath) &&
            File.Exists(fullPath))
            File.Delete(fullPath);
    }
}
