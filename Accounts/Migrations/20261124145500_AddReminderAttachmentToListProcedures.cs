using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261124145500_AddReminderAttachmentToListProcedures")]
public sealed class AddReminderAttachmentToListProcedures : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(PayableProcedure);
        migrationBuilder.Sql(ReceivableProcedure);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Attachment is nullable; keeping the expanded column on rollback avoids grid breakage.
    }

    private const string PayableProcedure = """
        CREATE OR ALTER PROCEDURE dbo.usp_Reminders_PayableList
            @TenantId INT
        AS
        BEGIN
            SET NOCOUNT ON;
            SELECT
                r.Id, r.Ref, r.AccountTypeId,
                accountType.DisplayText AS AccountType,
                r.ReminderTypeId, reminderType.DisplayText AS ReminderType,
                r.InvoiceTypeId, r.CategoryId, category.Name AS Category,
                r.FromAccountId, fromAcct.AccountName AS FromAcctName,
                fromAcct.AccountNumber AS FromAcctNo,
                r.ToCategoryId, toCategory.Name AS ToCategory,
                r.ToAccountId, toAcct.AccountName AS ToAcctName,
                toAcct.AccountNumber AS ToAcctNo,
                r.CreatedOn, r.DueDate, r.RemindDay, r.RemindDate,
                r.ReceivedOn, r.LastPaidDate, r.PaidOn, r.Amount, r.CurrencyId,
                r.FrequencyTypeId, freq.Name AS Frequency,
                COALESCE(invoiceType.DisplayText, r.InvoiceType) AS InvoiceType,
                r.TransTypeId, transType.Name AS TransactionType,
                r.Remarks, r.Attachment, r.IsActive, r.InAlertRoznamcha
            FROM dbo.ReminderPayables r
            LEFT JOIN dbo.AppLookupValues accountType ON accountType.LookupValueId = r.AccountTypeId
            LEFT JOIN dbo.AppLookupValues reminderType ON reminderType.LookupValueId = r.ReminderTypeId
            LEFT JOIN dbo.AppLookupValues invoiceType ON invoiceType.LookupValueId = r.InvoiceTypeId
            LEFT JOIN dbo.AccountsCategories category ON category.Id = r.CategoryId AND category.TenantId = r.TenantId
            LEFT JOIN dbo.AccountsChartAccounts fromAcct ON fromAcct.Id = r.FromAccountId AND fromAcct.TenantId = r.TenantId
            LEFT JOIN dbo.AccountsCategories toCategory ON toCategory.Id = r.ToCategoryId AND toCategory.TenantId = r.TenantId
            LEFT JOIN dbo.AccountsChartAccounts toAcct ON toAcct.Id = r.ToAccountId AND toAcct.TenantId = r.TenantId
            LEFT JOIN PlatformTypes.FrequencyTypes freq ON freq.Id = r.FrequencyTypeId AND freq.TenantId = r.TenantId
            LEFT JOIN dbo.AccountsTransTypes transType ON transType.Id = r.TransTypeId
            WHERE r.TenantId = @TenantId
            ORDER BY r.Id DESC;
        END
        """;

    private const string ReceivableProcedure = """
        CREATE OR ALTER PROCEDURE dbo.usp_Reminders_ReceivableList
            @TenantId INT
        AS
        BEGIN
            SET NOCOUNT ON;
            SELECT
                r.Id, r.Ref, r.AccountTypeId,
                accountType.DisplayText AS AccountType,
                r.ReminderTypeId, reminderType.DisplayText AS ReminderType,
                r.InvoiceTypeId, r.CategoryId, category.Name AS Category,
                r.FromAccountId, fromAcct.AccountName AS FromAcctName,
                fromAcct.AccountNumber AS FromAcctNo,
                r.ToCategoryId, toCategory.Name AS ToCategory,
                r.ToAccountId, toAcct.AccountName AS ToAcctName,
                toAcct.AccountNumber AS ToAcctNo,
                r.CreatedOn, r.DueDate, r.RemindDay, r.RemindDate,
                r.ReceivedOn, r.LastPaidDate, r.PaidOn, r.Amount, r.CurrencyId,
                r.FrequencyTypeId, freq.Name AS Frequency,
                COALESCE(invoiceType.DisplayText, r.InvoiceType) AS InvoiceType,
                r.TransTypeId, transType.Name AS TransactionType,
                r.Remarks, r.Attachment, r.IsActive, r.AlertRoznamcha
            FROM dbo.ReminderReceivables r
            LEFT JOIN dbo.AppLookupValues accountType ON accountType.LookupValueId = r.AccountTypeId
            LEFT JOIN dbo.AppLookupValues reminderType ON reminderType.LookupValueId = r.ReminderTypeId
            LEFT JOIN dbo.AppLookupValues invoiceType ON invoiceType.LookupValueId = r.InvoiceTypeId
            LEFT JOIN dbo.AccountsCategories category ON category.Id = r.CategoryId AND category.TenantId = r.TenantId
            LEFT JOIN dbo.AccountsChartAccounts fromAcct ON fromAcct.Id = r.FromAccountId AND fromAcct.TenantId = r.TenantId
            LEFT JOIN dbo.AccountsCategories toCategory ON toCategory.Id = r.ToCategoryId AND toCategory.TenantId = r.TenantId
            LEFT JOIN dbo.AccountsChartAccounts toAcct ON toAcct.Id = r.ToAccountId AND toAcct.TenantId = r.TenantId
            LEFT JOIN PlatformTypes.FrequencyTypes freq ON freq.Id = r.FrequencyTypeId AND freq.TenantId = r.TenantId
            LEFT JOIN dbo.AccountsTransTypes transType ON transType.Id = r.TransTypeId
            WHERE r.TenantId = @TenantId
            ORDER BY r.Id DESC;
        END
        """;
}