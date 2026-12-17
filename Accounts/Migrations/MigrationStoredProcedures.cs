using Microsoft.EntityFrameworkCore.Migrations;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Accounts.Migrations;

internal static class MigrationStoredProcedures
{
    /// <summary>
    /// Deploys an embedded .sql file as one migration command using dynamic SQL so
    /// CREATE OR ALTER PROCEDURE is the first statement inside the inner batch.
    /// </summary>
    public static string ReadProcedureBody(string embeddedResourceLogicalName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(embeddedResourceLogicalName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource: {embeddedResourceLogicalName}");
        var sql = new StreamReader(stream).ReadToEnd();
        return StripSessionSetStatements(sql);
    }

    public static void Deploy(MigrationBuilder migrationBuilder, string embeddedResourceLogicalName)
    {
        var body = ReadProcedureBody(embeddedResourceLogicalName);

        foreach (var batch in Regex.Split(body, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            var trimmed = batch.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                continue;
            migrationBuilder.Sql(ExecutableBatch(trimmed));
        }
    }

    /// <summary>
    /// Deploys an inline CREATE OR ALTER PROCEDURE/VIEW/FUNCTION body from a C# string
    /// (e.g. SaleRoznamchaSql constants). Strips leading SET/GO so CREATE is first inside EXEC.
    /// </summary>
    public static void DeployInlineDefinition(MigrationBuilder migrationBuilder, string sql)
    {
        var body = StripSessionSetStatements(sql);
        var createAt = body.IndexOf("CREATE OR ALTER", StringComparison.OrdinalIgnoreCase);
        if (createAt < 0)
        {
            if (!string.IsNullOrWhiteSpace(body))
                migrationBuilder.Sql(body);
            return;
        }

        if (createAt > 0)
        {
            var prefix = body[..createAt].Trim();
            if (!string.IsNullOrWhiteSpace(prefix))
                migrationBuilder.Sql(prefix);
            body = body[createAt..];
        }

        migrationBuilder.Sql(ExecutableBatch(body.Trim()));
    }

    public static string ExecutableBatch(string sql) =>
        $"""
        SET ANSI_NULLS ON;
        SET QUOTED_IDENTIFIER ON;
        EXEC(N'{sql.Replace("'", "''", StringComparison.Ordinal)}');
        """;

    private static string StripSessionSetStatements(string sql)
    {
        var lines = sql.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
        var kept = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (Regex.IsMatch(t, @"^SET\s+ANSI_NULLS\s+ON\s*;?\s*$", RegexOptions.IgnoreCase))
                continue;
            if (Regex.IsMatch(t, @"^SET\s+QUOTED_IDENTIFIER\s+ON\s*;?\s*$", RegexOptions.IgnoreCase))
                continue;
            if (Regex.IsMatch(t, @"^GO\s*$", RegexOptions.IgnoreCase))
                continue;
            kept.Add(line);
        }

        return string.Join(Environment.NewLine, kept).Trim();
    }
}