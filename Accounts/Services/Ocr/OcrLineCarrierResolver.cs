using System.Text.RegularExpressions;
using Accounts.Data;
using Accounts.Models;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Ocr;

/// <summary>Prefer appointment/claim carriers over OCR-parsed payer names that look like addresses.</summary>
internal static class OcrLineCarrierResolver
{
    public static bool IsInvalidCarrierName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return true;

        var u = name.Trim().ToUpperInvariant();
        if (u.Contains("BLVD", StringComparison.Ordinal) ||
            u.Contains("BOULEVARD", StringComparison.Ordinal) ||
            u.Contains(" STE ", StringComparison.Ordinal) ||
            u.Contains("SUITE", StringComparison.Ordinal) ||
            u.Contains("FORSYTH", StringComparison.Ordinal) ||
            u.Contains("PO BOX", StringComparison.Ordinal) ||
            u.Contains("P.O. BOX", StringComparison.Ordinal))
            return true;

        // Street-style lines (e.g. "7700 FORSYTH BLVD.")
        if (Regex.IsMatch(name, @"^\d{2,6}\s+[\w\s\.]+$") && !name.Contains("BC", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    public static async Task<int?> ResolveForLineAsync(
        ApplicationDbContext db,
        int tenantId,
        int? appointmentId,
        int? claimId,
        int? ocrCarrierId,
        CancellationToken ct)
    {
        if (appointmentId.HasValue)
        {
            var siblingIds = await db.BillingApptCodes.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.AppointmentId == appointmentId && x.CarrierId != null)
                .Select(x => x.CarrierId!.Value)
                .ToListAsync(ct);

            var goodSibling = await PickMostCommonGoodCarrierAsync(db, tenantId, siblingIds, ct);
            if (goodSibling.HasValue)
                return goodSibling;
        }

        if (claimId.HasValue)
        {
            var claimCarrierId = await db.BillingClaims.AsNoTracking()
                .Where(x => x.ClaimId == claimId && x.CarrierId != null)
                .Select(x => x.CarrierId)
                .FirstOrDefaultAsync(ct);
            if (claimCarrierId.HasValue && !await IsBadCarrierIdAsync(db, tenantId, claimCarrierId.Value, ct))
                return claimCarrierId;
        }

        if (ocrCarrierId.HasValue && !await IsBadCarrierIdAsync(db, tenantId, ocrCarrierId.Value, ct))
            return ocrCarrierId;

        return null;
    }

    public static async Task ApplyCarrierToLineAsync(
        ApplicationDbContext db,
        BillingApptCode line,
        int tenantId,
        int? ocrCarrierId,
        CancellationToken ct)
    {
        if (line.CarrierId.HasValue && !await IsBadCarrierIdAsync(db, tenantId, line.CarrierId.Value, ct))
            return;

        var resolved = await ResolveForLineAsync(
            db, tenantId, line.AppointmentId, line.ClaimId, ocrCarrierId, ct);
        if (resolved.HasValue)
            line.CarrierId = resolved;
    }

    private static async Task<int?> PickMostCommonGoodCarrierAsync(
        ApplicationDbContext db,
        int tenantId,
        IReadOnlyList<int> carrierIds,
        CancellationToken ct)
    {
        var good = new List<int>();
        foreach (var id in carrierIds.Distinct())
        {
            if (!await IsBadCarrierIdAsync(db, tenantId, id, ct))
                good.Add(id);
        }

        return good.Count == 0
            ? null
            : good.GroupBy(x => x).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
    }

    private static async Task<bool> IsBadCarrierIdAsync(
        ApplicationDbContext db,
        int tenantId,
        int carrierId,
        CancellationToken ct)
    {
        var name = await db.BillingCarriers.AsNoTracking()
            .Where(x => x.CarrierId == carrierId && (x.TenantId == tenantId || x.TenantId == null))
            .Select(x => x.CarrierName)
            .FirstOrDefaultAsync(ct);
        return IsInvalidCarrierName(name);
    }
}