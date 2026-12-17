using Accounts.Data;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Billing;

/// <summary>
/// Legacy LTAccount PatientService.CorrectReprocessClaims neglect + process-20 priority rollup.
/// </summary>
public static class BillingEobStatusNeglectRollup
{
    public sealed record RollupContext(
        HashSet<int> SpecialStatusIds,
        int? MixedDefaultStatusId,
        IReadOnlyList<int> Process20PriorityStatusIds);

    public static async Task<RollupContext> LoadAsync(ApplicationDbContext db, CancellationToken ct = default)
    {
        var rules = await db.BillingEobStatusRules.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.SortOrder)
            .ToListAsync(ct);

        var special = rules.Select(x => x.StatusId).ToHashSet();
        var mixed = rules.Select(x => x.MixedDefaultStatusId).FirstOrDefault(x => x.HasValue);

        var priorities = await db.Database.SqlQueryRaw<int>(
                """
                SELECT StatusId
                FROM dbo.tblProcessStatus WITH (NOLOCK)
                WHERE ProcessId = 20 AND S_Value IS NOT NULL
                ORDER BY S_Value ASC
                """)
            .ToListAsync(ct);

        return new RollupContext(special, mixed, priorities);
    }

    /// <summary>
    /// Resolves claim EOB status from payment-line EobStatus ids (legacy rules 1–2).
    /// Returns false when legacy would skip (no rule-2 match and rule-1 does not apply).
    /// </summary>
    public static bool TryResolveClaimEobStatus(
        IReadOnlyList<int> lineEobStatusIds,
        RollupContext ctx,
        out int targetStatusId)
    {
        targetStatusId = 0;
        if (lineEobStatusIds.Count == 0)
            return false;

        if (lineEobStatusIds.All(ctx.SpecialStatusIds.Contains))
        {
            var distinct = lineEobStatusIds.Distinct().ToList();
            if (distinct.Count == 1)
            {
                targetStatusId = distinct[0];
                return true;
            }

            if (ctx.MixedDefaultStatusId is int mixed)
            {
                targetStatusId = mixed;
                return true;
            }

            return false;
        }

        foreach (var priorityStatus in ctx.Process20PriorityStatusIds)
        {
            if (lineEobStatusIds.Contains(priorityStatus))
            {
                targetStatusId = priorityStatus;
                return true;
            }
        }

        return false;
    }
}