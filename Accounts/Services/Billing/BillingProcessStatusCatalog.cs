using Accounts.Data;
using Accounts.Models;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Billing;

/// <summary>
/// Billing process (ProcessId=20) status ids resolved from dbo.vgetProcessStatus — no numeric constants.
/// </summary>
public sealed class BillingProcessStatusCatalog
{
    private readonly ApplicationDbContext _db;
    private bool _loaded;
    private int _reProcess;
    private int _paid;
    private int _secondary;
    private int _submitted;

    public BillingProcessStatusCatalog(ApplicationDbContext db) => _db = db;

    public int ReProcess => _reProcess;
    public int Paid => _paid;
    public int Secondary => _secondary;
    public int Submitted => _submitted;

    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_loaded)
            return;

        const string sql = """
            SELECT v.StatusId, v.StatusName
            FROM dbo.vgetProcessStatus v WITH (NOLOCK)
            WHERE v.ProcessId = 20 AND v.StatusId IS NOT NULL
            """;

        var rows = await _db.Database.SqlQueryRaw<ProcessStatusNameRow>(sql).ToListAsync(ct);
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.StatusName))
                continue;
            byName.TryAdd(row.StatusName.Trim(), row.StatusId);
        }

        _reProcess = Require(byName, "Re Process");
        _paid = Require(byName, "Paid");
        _secondary = Require(byName, "Secondary");
        _submitted = Require(byName, "Submitted");
        _loaded = true;
    }

    public int ResolveLineEobStatus(decimal? providerPaid, decimal? coinsurance)
    {
        EnsureLoaded();
        var paid = providerPaid ?? 0m;
        var coins = coinsurance ?? 0m;

        if (paid <= 0m)
        {
            if (coins == 0m) return _reProcess;
            if (coins > 0m) return _secondary;
            return _reProcess;
        }

        if (coins > 0m) return _secondary;
        return _paid;
    }

    public void ApplyClaimHeaderStatuses(BillingClaim claim, decimal? headerPaidAmount)
    {
        EnsureLoaded();
        var paid = headerPaidAmount ?? 0m;
        if (paid > 0m)
        {
            claim.StatusId = _paid;
            claim.EobStatusId = _paid;
            return;
        }

        claim.StatusId = _submitted;
        claim.EobStatusId = _reProcess;
    }

    public void ApplyPaymentFlagsAfterOcr(BillingPaymentRow payment, int lineEobStatus)
    {
        EnsureLoaded();
        payment.IsClosed = false;
        payment.IsReProcess = lineEobStatus == _reProcess;
    }

    private void EnsureLoaded()
    {
        if (!_loaded)
            throw new InvalidOperationException("Billing process statuses are not loaded. Call EnsureLoadedAsync first.");
    }

    private static int Require(IReadOnlyDictionary<string, int> byName, string statusName)
    {
        if (byName.TryGetValue(statusName, out var id))
            return id;
        throw new InvalidOperationException(
            $"Billing process status '{statusName}' (ProcessId=20) was not found in vgetProcessStatus.");
    }

    private sealed class ProcessStatusNameRow
    {
        public int StatusId { get; set; }
        public string StatusName { get; set; } = string.Empty;
    }
}