using System.Data;
using Accounts.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

/// <summary>Helpers for Wave-1 list stored procedures (SqlQueryRaw).</summary>
public static class SpListQuery
{
    public static SqlParameter TenantId(int tenantId) =>
        new("@TenantId", SqlDbType.Int) { Value = tenantId };

    public static SqlParameter Int(string name, int value) =>
        new(name, SqlDbType.Int) { Value = value };

    public static SqlParameter IntNullable(string name, int? value) =>
        new(name, SqlDbType.Int) { Value = value.HasValue ? value.Value : DBNull.Value };

    public static SqlParameter BigInt(string name, long value) =>
        new(name, SqlDbType.BigInt) { Value = value };

    public static SqlParameter BigIntNullable(string name, long? value) =>
        new(name, SqlDbType.BigInt) { Value = value.HasValue ? value.Value : DBNull.Value };

    public static SqlParameter Decimal(string name, decimal value) =>
        new(name, SqlDbType.Decimal) { Precision = 18, Scale = 4, Value = value };

    public static SqlParameter DecimalNullable(string name, decimal? value, byte scale = 4) =>
        new(name, SqlDbType.Decimal) { Precision = 18, Scale = scale, Value = value.HasValue ? value.Value : DBNull.Value };

    public static SqlParameter NVarChar(string name, string? value) =>
        new(name, SqlDbType.NVarChar) { Value = (object?)value ?? DBNull.Value };

    public static SqlParameter StringNullable(string name, string? value) =>
        new(name, SqlDbType.NVarChar) { Value = (object?)value ?? DBNull.Value };

    public static SqlParameter Date(string name, DateOnly value) =>
        new(name, SqlDbType.Date) { Value = value.ToDateTime(TimeOnly.MinValue) };

    public static SqlParameter DateNullable(string name, DateOnly? value) =>
        new(name, SqlDbType.Date) { Value = value.HasValue ? value.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value };

    public static SqlParameter Bit(string name, bool value) =>
        new(name, SqlDbType.Bit) { Value = value };

    public static SqlParameter BitNullable(string name, bool? value) =>
        new(name, SqlDbType.Bit) { Value = value.HasValue ? value.Value : DBNull.Value };

    public static SqlParameter BoolNullable(string name, bool? value) =>
        new(name, SqlDbType.Bit) { Value = value.HasValue ? value.Value : DBNull.Value };

    public static SqlParameter Guid(string name, Guid? value) =>
        new(name, SqlDbType.UniqueIdentifier) { Value = value.HasValue ? value.Value : DBNull.Value };

    public static Task<List<T>> ExecAsync<T>(
        ApplicationDbContext db,
        string sql,
        CancellationToken ct,
        params object[] parameters)
    {
        db.Database.SetCommandTimeout(180);
        // Required for procs/views that touch indexed views (e.g. chart hierarchy).
        return db.Database.SqlQueryRaw<T>(
            "SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; " + sql,
            parameters).ToListAsync(ct);
    }
}
