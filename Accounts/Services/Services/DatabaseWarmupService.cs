using Accounts.Data;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>
/// Opens the first SQL connection after the API has started accepting requests.
/// A slow or unavailable SQL Server must not block IIS/ANCM application startup.
/// </summary>
public sealed class DatabaseWarmupService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DatabaseWarmupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("DatabaseStartup:WarmUp", true))
            return;

        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            if (!await db.Database.CanConnectAsync(stoppingToken))
                logger.LogWarning("Database warm-up did not establish a connection.");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal application shutdown.
        }
        catch (Exception error)
        {
            logger.LogWarning(error,
                "Database warm-up failed; the API remains available and /api/health will report database status.");
        }
    }
}
