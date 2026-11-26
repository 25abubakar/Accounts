using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

/// <summary>
/// Exposes legacy inActive / isNotRoznamcha on reminder lists and enables receivable CRUD menu grants.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261125143000_ReminderRoznamchaStatusAndList")]
public sealed class ReminderRoznamchaStatusAndList : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            SET NOCOUNT ON;

            CREATE OR ALTER PROCEDURE dbo.usp_Reminders_ReceivableList
                @TenantId INT
            AS
            BEGIN
                SET NOCOUNT ON;

                SELECT
                    r.Id,
                    r.Ref,
                    r.AccountTypeId,
                    accountType.DisplayText AS AccountType,
                    r.ReminderTypeId,
                    reminderType.DisplayText AS ReminderType,
                    r.InvoiceTypeId,
                    r.CategoryId,
                    category.Name AS Category,
                    r.FromAccountId,
                    fromAcct.AccountName AS FromAcctName,
                    fromAcct.AccountNumber AS FromAcctNo,
                    r.ToCategoryId,
                    toCategory.Name AS ToCategory,
                    r.ToAccountId,
                    toAcct.AccountName AS ToAcctName,
                    toAcct.AccountNumber AS ToAcctNo,
                    r.CreatedOn,
                    r.DueDate,
                    r.RemindDay,
                    r.RemindDate,
                    r.ReceivedOn,
                    r.LastPaidDate,
                    r.PaidOn,
                    r.Amount,
                    r.CurrencyId,
                    r.FrequencyTypeId,
                    freq.Name AS Frequency,
                    COALESCE(invoiceType.DisplayText, r.InvoiceType) AS InvoiceType,
                    r.TransTypeId,
                    transType.Name AS TransactionType,
                    r.Remarks,
                    r.Attachment,
                    r.IsActive,
                    r.IsInactive,
                    r.IsNotRoznamcha,
                    r.AlertRoznamcha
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
            END;

            CREATE OR ALTER PROCEDURE dbo.usp_Reminders_PayableList
                @TenantId INT
            AS
            BEGIN
                SET NOCOUNT ON;

                SELECT
                    r.Id,
                    r.Ref,
                    r.AccountTypeId,
                    accountType.DisplayText AS AccountType,
                    r.ReminderTypeId,
                    reminderType.DisplayText AS ReminderType,
                    r.InvoiceTypeId,
                    r.CategoryId,
                    category.Name AS Category,
                    r.FromAccountId,
                    fromAcct.AccountName AS FromAcctName,
                    fromAcct.AccountNumber AS FromAcctNo,
                    r.ToCategoryId,
                    toCategory.Name AS ToCategory,
                    r.ToAccountId,
                    toAcct.AccountName AS ToAcctName,
                    toAcct.AccountNumber AS ToAcctNo,
                    r.CreatedOn,
                    r.DueDate,
                    r.RemindDay,
                    r.RemindDate,
                    r.ReceivedOn,
                    r.LastPaidDate,
                    r.PaidOn,
                    r.Amount,
                    r.CurrencyId,
                    r.FrequencyTypeId,
                    freq.Name AS Frequency,
                    COALESCE(invoiceType.DisplayText, r.InvoiceType) AS InvoiceType,
                    r.TransTypeId,
                    transType.Name AS TransactionType,
                    r.Remarks,
                    r.Attachment,
                    r.IsActive,
                    r.IsInactive,
                    r.IsNotRoznamcha,
                    r.InAlertRoznamcha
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
            END;

            UPDATE dbo.ReminderReceivables
            SET IsInactive = CASE WHEN IsActive = 0 THEN 1 ELSE 0 END;

            UPDATE dbo.ReminderReceivables
            SET
                IsNotRoznamcha = 0,
                AlertRoznamcha = 1
            WHERE IsNotRoznamcha = 0 AND AlertRoznamcha = 0;

            UPDATE dbo.ReminderReceivables
            SET AlertRoznamcha = CASE WHEN IsNotRoznamcha = 1 THEN 0 ELSE 1 END;

            UPDATE dbo.ReminderPayables
            SET IsInactive = CASE WHEN IsActive = 0 THEN 1 ELSE 0 END;

            UPDATE dbo.ReminderPayables
            SET
                IsNotRoznamcha = 0,
                InAlertRoznamcha = 1
            WHERE IsNotRoznamcha = 0 AND InAlertRoznamcha = 0;

            UPDATE dbo.ReminderPayables
            SET InAlertRoznamcha = CASE WHEN IsNotRoznamcha = 1 THEN 0 ELSE 1 END;

            DECLARE @ReceivableMenuId int = (
                SELECT TOP (1) Id FROM dbo.Menus WHERE Route = N'/reminders/receivable' ORDER BY Id);

            IF @ReceivableMenuId IS NOT NULL
            BEGIN
                INSERT INTO dbo.Features (FeatureKey, FeatureName, Module, Description, CreatedDate)
                SELECT source.FeatureKey, source.FeatureName, N'Menu', source.Description, SYSUTCDATETIME()
                FROM (VALUES
                    (CONCAT(N'MENU_', @ReceivableMenuId, N'_ADD'),    N'Receivable - Add',    N'Create receivable reminders.'),
                    (CONCAT(N'MENU_', @ReceivableMenuId, N'_EDIT'),   N'Receivable - Edit',   N'Edit receivable reminders.'),
                    (CONCAT(N'MENU_', @ReceivableMenuId, N'_DELETE'), N'Receivable - Delete', N'Delete receivable reminders.')
                ) source(FeatureKey, FeatureName, Description)
                WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.Features existing WHERE existing.FeatureKey = source.FeatureKey);

                INSERT INTO dbo.MenuPermissions (MenuId, PermissionId)
                SELECT @ReceivableMenuId, feature.PermissionId
                FROM dbo.Features feature
                WHERE feature.FeatureKey IN (
                    CONCAT(N'MENU_', @ReceivableMenuId, N'_ADD'),
                    CONCAT(N'MENU_', @ReceivableMenuId, N'_EDIT'),
                    CONCAT(N'MENU_', @ReceivableMenuId, N'_DELETE'))
                  AND NOT EXISTS (
                      SELECT 1 FROM dbo.MenuPermissions existing
                      WHERE existing.MenuId = @ReceivableMenuId AND existing.PermissionId = feature.PermissionId);

                UPDATE dbo.TenantMenuPermissions
                SET IsAllow = 1, CanView = 1, CanAdd = 1, CanEdit = 1, CanDelete = 1
                WHERE MenuId = @ReceivableMenuId;

                INSERT INTO dbo.TenantMenuPermissions
                    (TenantId, MenuId, IsAllow, CanView, CanAdd, CanEdit, CanDelete, GrantedOnUtc, GrantedByUserId)
                SELECT tenant.Id, @ReceivableMenuId, 1, 1, 1, 1, 1, SYSUTCDATETIME(), N'System: Receivable actions'
                FROM dbo.Tenants tenant
                WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.TenantMenuPermissions existing
                    WHERE existing.TenantId = tenant.Id AND existing.MenuId = @ReceivableMenuId);
            END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // List procedures can be restored from prior migrations if needed; permissions are left in place.
    }
}