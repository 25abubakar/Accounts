using Accounts.Data;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Accounts.Services.Ocr.Interfaces;
using Accounts.Services.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Accounts.Services.Ocr;

public sealed class EobReceiptService : IEobReceiptService
{
    private const int BillingReceiptCategoryId = 37;
    private const int BillingReceiptCurrencyId = 2;
    private const int BillingReceiptEnteredStatusId = 14;
    private const int BillingReceiptTypeId = 2;
    private const int LegacyEobToAccountId = 1527;

    private readonly ApplicationDbContext _db;
    private readonly IReferenceGeneratorService _references;
    private readonly ILogger<EobReceiptService> _logger;

    public EobReceiptService(
        ApplicationDbContext db,
        IReferenceGeneratorService references,
        ILogger<EobReceiptService> logger)
    {
        _db = db;
        _references = references;
        _logger = logger;
    }

    public Task WriteReceiptAsync(
        string checkNumber,
        string insuranceName,
        decimal checkAmount,
        DateTime statementDate,
        string attachmentFileName,
        int orgId,
        string? userId,
        CancellationToken ct = default) =>
        UpsertEobReceiptAsync(
            checkNumber,
            insuranceName,
            checkAmount,
            statementDate,
            attachmentFileName,
            orgId,
            userId,
            ct);

    public Task WriteHealthNetReceiptAsync(
        string checkNumber,
        string? insuranceName,
        decimal checkAmount,
        DateTime statementDate,
        string attachmentFileName,
        int orgId,
        string? userId,
        CancellationToken ct = default)
    {
        var effectiveName = string.IsNullOrWhiteSpace(insuranceName) ? "Health Net" : insuranceName.Trim();
        return UpsertEobReceiptAsync(
            checkNumber,
            effectiveName,
            checkAmount,
            statementDate,
            attachmentFileName,
            orgId,
            userId,
            ct);
    }

    private async Task UpsertEobReceiptAsync(
        string checkNumber,
        string insuranceName,
        decimal checkAmount,
        DateTime statementDate,
        string attachmentFileName,
        int tenantId,
        string? userId,
        CancellationToken ct)
    {
        if (checkAmount <= 0 || string.IsNullOrWhiteSpace(checkNumber))
            return;

        var check = checkNumber.Trim();
        var displayName = string.IsNullOrWhiteSpace(insuranceName) ? "Unknown Insurance" : insuranceName.Trim();
        var attachment = NormalizeAttachment(attachmentFileName);

        var existingReceipts = await _db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId
                && x.RoznamchaTypeId == BillingReceiptTypeId
                && (x.InstrumentNo == check || x.EobCheckNo == check)
                && !x.IsDeleted)
            .ToListAsync(ct);
        if (existingReceipts.Count > 1)
            throw new InvalidOperationException($"More than one receipt exists for EOB check {check}; automatic OCR update was stopped.");

        var existing = existingReceipts.SingleOrDefault();

        if (existing != null)
        {
            var workflowAdvanced = existing.IsSettled || existing.IsLocked
                || (existing.EnterStatusId.HasValue && existing.EnterStatusId != BillingReceiptEnteredStatusId);
            if (!workflowAdvanced)
            {
                var existingToAccountId = await ResolveEobToAccountIdAsync(tenantId, ct);
                ApplyReceiptValues(existing, check, displayName, checkAmount, statementDate, attachment, userId,
                    existingToAccountId);
            }
            else
            {
                existing.EobCheckNo = check;
                if (!string.IsNullOrWhiteSpace(attachment))
                    existing.Attachment = attachment;
                existing.UpdatedByUserId = userId;
                existing.UpdatedOnUtc = DateTime.UtcNow;
            }
            await EnsureReceiptDocumentProcessAsync(existing, ct);
            await _db.SaveChangesAsync(ct);
            return;
        }

        var instrumentMatches = await _db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId && x.InstrumentNo == check && !x.IsDeleted)
            .ToListAsync(ct);
        if (instrumentMatches.Count > 1)
            throw new InvalidOperationException($"More than one transaction uses instrument {check}; automatic OCR receipt linking was stopped.");

        var existingByInstrument = instrumentMatches.SingleOrDefault();
        if (existingByInstrument != null)
        {
            // Legacy behavior: an existing non-receipt transaction is only tagged
            // with the EOB check. Never convert or overwrite its accounting fields.
            existingByInstrument.EobCheckNo = check;
            existingByInstrument.UpdatedByUserId = userId;
            existingByInstrument.UpdatedOnUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return;
        }

        var toAccountId = await ResolveEobToAccountIdAsync(tenantId, ct);
        var fromAccount = await GetOrCreateInsuranceAccountAsync(displayName, tenantId, userId, ct);
        var transDate = DateOnly.FromDateTime(statementDate);
        var reference = await _references.AllocateReceiptReferenceAsync(tenantId, ct);

        var entry = new RoznamchaEntry
        {
            TenantId = tenantId,
            Ref = reference,
            RoznamchaTypeId = BillingReceiptTypeId,
            CategoryId = BillingReceiptCategoryId,
            FromAccountId = fromAccount.Id,
            ToAccountId = toAccountId,
            TransDate = transDate,
            InstrumentDate = transDate,
            InstrumentNo = check,
            EobCheckNo = check,
            Descriptions = displayName,
            CurrencyId = BillingReceiptCurrencyId,
            UsdAmount = checkAmount,
            Amount = 0,
            EnterStatusId = BillingReceiptEnteredStatusId,
            Attachment = attachment,
            CreatedByUserId = userId,
            CreatedOnUtc = DateTime.UtcNow
        };

        _db.RoznamchaEntries.Add(entry);
        await _db.SaveChangesAsync(ct);
        await EnsureReceiptDocumentProcessAsync(entry, ct);
        await _db.SaveChangesAsync(ct);
    }

    private static void ApplyReceiptValues(
        RoznamchaEntry receipt,
        string checkNumber,
        string insuranceName,
        decimal checkAmount,
        DateTime statementDate,
        string? attachment,
        string? userId,
        int toAccountId)
    {
        receipt.RoznamchaTypeId = BillingReceiptTypeId;
        receipt.CategoryId = BillingReceiptCategoryId;
        receipt.ToAccountId = toAccountId;
        receipt.CurrencyId = BillingReceiptCurrencyId;
        receipt.Descriptions = insuranceName;
        receipt.InstrumentNo = checkNumber;
        receipt.EobCheckNo = checkNumber;
        receipt.UsdAmount = checkAmount;
        receipt.Amount = 0;
        receipt.TransDate = DateOnly.FromDateTime(statementDate);
        receipt.InstrumentDate = receipt.TransDate;
        if (!string.IsNullOrWhiteSpace(attachment))
            receipt.Attachment = attachment;
        receipt.UpdatedByUserId = userId;
        receipt.UpdatedOnUtc = DateTime.UtcNow;
    }

    private async Task<int> ResolveEobToAccountIdAsync(int tenantId, CancellationToken ct)
    {
        var legacyMisc = await _db.AccountsChartAccounts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == LegacyEobToAccountId && x.IsActive, ct);
        if (legacyMisc != null)
            return legacyMisc.Id;

        var miscByName = await _db.AccountsChartAccounts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.AccountName == "Misc" && x.IsActive, ct);
        if (miscByName != null)
            return miscByName.Id;

        var settings = await _db.AccountsModuleSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId, ct);
        if (settings?.DefaultToAccountId is int configuredId &&
            await _db.AccountsChartAccounts.AnyAsync(x => x.Id == configuredId && x.TenantId == tenantId && x.IsActive, ct))
        {
            return configuredId;
        }

        var bankId = await _db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive && x.AccountNumber.StartsWith("BNK-"))
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (bankId != 0)
            return bankId;

        _logger.LogError("Could not resolve EOB receipt ToAccount for tenant {TenantId}", tenantId);
        throw new InvalidOperationException(
            "The EOB receipt bank account is not configured for this organization. Contact your administrator.");
    }

    private async Task<AccountsChartAccount> GetOrCreateInsuranceAccountAsync(
        string insuranceName,
        int tenantId,
        string? userId,
        CancellationToken ct)
    {
        var chartAccount = await _db.AccountsChartAccounts
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.AccountName == insuranceName && x.IsActive, ct);

        if (chartAccount != null)
            return chartAccount;

        chartAccount = await _db.AccountsChartAccounts
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.CategoryId == BillingReceiptCategoryId && x.AccountName == insuranceName && x.IsActive, ct);
        if (chartAccount != null)
            return chartAccount;

        var count = await _db.AccountsChartAccounts.CountAsync(x => x.TenantId == tenantId && x.CategoryId == BillingReceiptCategoryId, ct);
        var nextSeq = count + 1;
        chartAccount = new AccountsChartAccount
        {
            TenantId = tenantId,
            AccountNumber = $"{BillingReceiptCategoryId}-{nextSeq:D4}",
            AccountName = insuranceName,
            CategoryId = BillingReceiptCategoryId,
            StatusId = 11,
            AccountCode = $"{BillingReceiptCategoryId}-{nextSeq}",
            IsActive = true,
            CreatedByUserId = userId,
            CreatedOnUtc = DateTime.UtcNow
        };
        _db.AccountsChartAccounts.Add(chartAccount);
        await _db.SaveChangesAsync(ct);
        return chartAccount;
    }

    private async Task EnsureReceiptDocumentProcessAsync(RoznamchaEntry receipt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(receipt.Attachment) || string.IsNullOrWhiteSpace(receipt.Ref))
            return;

        var existing = await _db.BillingDocumentProcesses
            .FirstOrDefaultAsync(x => x.EntryRef == receipt.Ref, ct);

        if (existing != null)
        {
            existing.Attachment = receipt.Attachment;
            existing.D_Ref ??= $"Doc-{receipt.Ref}-1";
            return;
        }

        _db.BillingDocumentProcesses.Add(new BillingDocumentProcess
        {
            EntryRef = receipt.Ref,
            D_Ref = $"Doc-{receipt.Ref}-1",
            Attachment = receipt.Attachment,
            CreatedDate = DateTime.UtcNow
        });
    }

    private static string? NormalizeAttachment(string? attachmentFileName)
    {
        if (string.IsNullOrWhiteSpace(attachmentFileName))
            return null;
        var normalized = attachmentFileName.Replace('\\', '/').TrimStart('/');
        return Path.GetFileName(normalized);
    }
}
