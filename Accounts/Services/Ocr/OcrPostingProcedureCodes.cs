using Accounts.Data;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Ocr;

/// <summary>
/// Procedure-code lookup for OCR posting without assuming tblProcedureCodes.TenantId exists
/// (legacy imports may omit the column while EF still maps it on <see cref="Models.BillingProcedureCode"/>).
/// </summary>
internal static class OcrPostingProcedureCodes
{
    public static async Task<List<int>> ResolveProcedureCodeIdsAsync(
        ApplicationDbContext db,
        string procedureCode,
        int maxCount,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(procedureCode))
            return [];

        var top = Math.Clamp(maxCount, 1, 20);
        var sql =
            "SELECT TOP (" + top + ") ProcCodeId " +
            "FROM dbo.tblProcedureCodes WITH (NOLOCK) " +
            "WHERE Codes IS NOT NULL AND LEN(LTRIM(RTRIM(Codes))) > 0 AND {0} LIKE Codes + '%' " +
            "ORDER BY LEN(Codes) DESC";
        return await db.Database.SqlQueryRaw<int>(sql, procedureCode).ToListAsync(ct);
    }

    public static async Task<int?> ResolveFirstProcedureCodeIdAsync(
        ApplicationDbContext db,
        string procedureCode,
        CancellationToken ct)
    {
        var ids = await ResolveProcedureCodeIdsAsync(db, procedureCode, 1, ct);
        return ids.Count > 0 ? ids[0] : null;
    }
}