using System.Data;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using ExcelDataReader;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class BankStatementService(
    ApplicationDbContext db,
    ICurrentUserService current,
    IRoznamchaService roznamcha,
    IFileStorageService files,
    IReferenceGeneratorService references) : IBankStatementService
{
    static BankStatementService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async Task<IReadOnlyList<BankStatementDto>> ListAsync(
        int? accountId,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        CancellationToken ct = default)
    {
        return await SpListQuery.ExecAsync<BankStatementDto>(
            db,
            "EXEC dbo.usp_Accounts_BankStatementList @TenantId, @AccountId, @DateFrom, @DateTo",
            ct,
            SpListQuery.TenantId(current.TenantId),
            SpListQuery.IntNullable("@AccountId", accountId),
            SpListQuery.DateNullable("@DateFrom", dateFrom),
            SpListQuery.DateNullable("@DateTo", dateTo));
    }

    public Task<BankStatementDto?> GetAsync(long id, CancellationToken ct = default) =>
        Map(db.BankStatements.AsNoTracking()).FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<(Stream Stream, string ContentType, string FileName)?> OpenAttachmentByStoredNameAsync(
        string attachment,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(attachment)) return null;

        var trimmed = attachment.Trim();
        var fileName = Path.GetFileName(trimmed.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        // Keep this authorization check fully server-side. The StringComparison
        // overload of EndsWith cannot be translated by the SQL Server provider
        // and used to make attachment requests fail at runtime.
        var forwardSlashSuffix = "/" + fileName;
        var backSlashSuffix = "\\" + fileName;
        var existsForTenant = await db.BankStatements.AsNoTracking().AnyAsync(
            s => s.TenantId == current.TenantId &&
                 s.Attachment != null &&
                 (s.Attachment == trimmed ||
                  s.Attachment == fileName ||
                  s.Attachment.EndsWith(forwardSlashSuffix) ||
                  s.Attachment.EndsWith(backSlashSuffix)),
            ct);
        if (!existsForTenant) return null;

        return await files.OpenAccountsFileAsync(trimmed, ct)
               ?? await files.OpenAccountsFileAsync(fileName, ct);
    }

    public async Task<BankStatementDto> SaveAsync(long? id, SaveBankStatementRequest request, CancellationToken ct = default)
    {
        var account = await ResolveAccountAsync(request.AccountId, ct);
        ValidateAmounts(request.Debit, request.Credit);

        BankStatement row;
        if (id.HasValue)
        {
            row = await db.BankStatements.FirstOrDefaultAsync(x => x.Id == id.Value, ct)
                ?? throw new KeyNotFoundException("Bank statement was not found.");
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
            row.IsManual = request.IsManual;
        }
        else
        {
            row = new BankStatement
            {
                TenantId = current.TenantId,
                CreatedByUserId = current.UserId,
                IsManual = true
            };
            db.BankStatements.Add(row);
        }

        // Updates such as instrument edits must keep the stored Acct Ref.
        // Reversal pairs store the counterpart Stat Ref in AccountNumber.
        ApplyRow(
            row,
            request,
            id.HasValue ? row.AccountNumber : account.AccountReference ?? account.AccountNumber);
        await db.SaveChangesAsync(ct);

        if (string.IsNullOrWhiteSpace(row.ReferenceNumber))
        {
            var allocated = await references.AllocateBankStatementReferencesAsync(current.TenantId, 1, ct);
            row.ReferenceNumber = allocated[0];
            await db.SaveChangesAsync(ct);
        }

        return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Saved bank statement could not be reloaded.");
    }

    public async Task<IReadOnlyList<BankStatementDto>> PairReversalAsync(
        PairBankStatementReversalRequest request,
        CancellationToken ct = default)
    {
        if (request.FirstId <= 0 || request.SecondId <= 0 || request.FirstId == request.SecondId)
            throw new InvalidOperationException("Select exactly two different bank statement lines.");

        async Task<IReadOnlyList<BankStatementDto>> Work()
        {
            var rows = await db.BankStatements
                .Where(x => x.Id == request.FirstId || x.Id == request.SecondId)
                .ToListAsync(ct);
            if (rows.Count != 2)
                throw new KeyNotFoundException("One or both bank statement lines were not found.");

            var first = rows.Single(x => x.Id == request.FirstId);
            var second = rows.Single(x => x.Id == request.SecondId);
            await EnsurePairableAsync(first, ct);
            await EnsurePairableAsync(second, ct);
            ValidateOppositePair(first, second);

            var firstRef = Clean(first.ReferenceNumber, 80)
                ?? throw new InvalidOperationException("Both bank lines need a Stat Ref before they can be paired.");
            var secondRef = Clean(second.ReferenceNumber, 80)
                ?? throw new InvalidOperationException("Both bank lines need a Stat Ref before they can be paired.");

            if (AlreadyPaired(first, secondRef) && AlreadyPaired(second, firstRef))
                return await LoadPairedRowsAsync(first.Id, second.Id, ct);

            await ReleaseSettleHoldsForBankLinesAsync([first.Id, second.Id], ct);
            ApplyReversalPair(first, secondRef);
            ApplyReversalPair(second, firstRef);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex)
            {
                throw new InvalidOperationException(PairSaveError(ex), ex);
            }

            return await LoadPairedRowsAsync(first.Id, second.Id, ct);
        }

        if (!db.Database.IsRelational() || db.Database.CurrentTransaction != null)
            return await Work();

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var result = await Work();
            await transaction.CommitAsync(ct);
            return result;
        });
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var row = await db.BankStatements.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Bank statement was not found.");
        if (row.IsMatched || row.MatchedRoznamchaEntryId.HasValue)
            throw new InvalidOperationException("Matched statement lines cannot be deleted. Reverse the Roznamcha entry first.");
        db.BankStatements.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<BankStatementPreviewResultDto> PreviewExcelAsync(
        int accountId,
        string dateFormat,
        int? year,
        IFormFile excelFile,
        CancellationToken ct = default)
    {
        await ResolveAccountAsync(accountId, ct);
        var format = NormalizeDateFormat(dateFormat);
        if (excelFile == null || excelFile.Length == 0)
            throw new InvalidOperationException("Excel statement file is required.");

        var ext = Path.GetExtension(excelFile.FileName).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xls" or ".csv"))
            throw new InvalidOperationException("Please upload a valid file: .xlsx, .xls, or .csv.");

        await using var stream = excelFile.OpenReadStream();
        using var reader = ext == ".csv"
            ? ExcelReaderFactory.CreateCsvReader(stream)
            : ExcelReaderFactory.CreateReader(stream);
        var dataSet = reader.AsDataSet(new ExcelDataSetConfiguration
        {
            ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = true }
        });

        if (dataSet.Tables.Count == 0)
            throw new InvalidOperationException("The uploaded file has no data rows.");

        var table = dataSet.Tables[0];
        var map = BuildHeaderMap(table);
        var rows = new List<BankStatementPreviewRowDto>();
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var dataRow = table.Rows[i];
            if (IsBlankStatementRow(dataRow, map))
                continue;
            var preview = ParsePreviewRow(i + 2, dataRow, map, format, year);
            rows.Add(preview);
        }

        if (rows.Count == 0)
            throw new InvalidOperationException("The uploaded file has no statement data rows.");

        return new BankStatementPreviewResultDto
        {
            TotalRows = rows.Count,
            ValidRows = rows.Count(x => x.IsValid),
            InvalidRows = rows.Count(x => !x.IsValid),
            Rows = rows
        };
    }

    public async Task<IReadOnlyList<BankStatementDto>> SaveUploadAsync(
        BankStatementUploadSaveRequest request,
        IFormFile? attachment,
        CancellationToken ct = default)
    {
        var account = await ResolveAccountAsync(request.AccountId, ct);
        var format = NormalizeDateFormat(request.DateFormat);
        var sourceRows = request.Rows ?? [];
        var valid = sourceRows
            .Where(x => x.IsValid)
            .Where(x => x.Debit > 0 || x.Credit > 0)
            .ToList();
        if (valid.Count == 0)
            throw new InvalidOperationException("No valid statement rows to save.");
        if (sourceRows.Any(x => !x.IsValid))
            throw new InvalidOperationException("The preview contains invalid rows. Fix the Excel file and preview again.");

        string? attachmentPath = null;
        if (attachment is { Length: > 0 })
        {
            var stored = await files.SaveAccountsFileAsync(
                current.TenantId,
                attachment,
                AccountsLegacyWwwrootFolder.ExcelFiles,
                ct);
            attachmentPath = stored.StoredPath;
        }

        var strategy = db.Database.CreateExecutionStrategy();
        var createdIds = await strategy.ExecuteAsync(async () =>
        {
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var createdRows = valid.Select(item =>
                {
                    var importedAcctRef = Clean(item.AccountReference, 50);
                    string? accountNumber = null;
                    var remarks = Clean(item.Remarks, 2000);
                    if (BankStatementRozSettlement.LooksLikeRoznamchaReference(importedAcctRef))
                    {
                        // Legacy exports surface settled Acct_Ref here; it is not the bank account number.
                        if (string.IsNullOrWhiteSpace(remarks))
                            remarks = importedAcctRef;
                    }
                    else
                        accountNumber = importedAcctRef;

                    return new BankStatement
                    {
                    TenantId = current.TenantId,
                    ChartAccountId = item.AccountId ?? account.Id,
                    AccountNumber = accountNumber,
                    ValueDate = item.ValueDate,
                    PostingDate = item.PostingDate,
                    StatementDate = item.PostingDate ?? item.ValueDate,
                    InstrumentNo = Clean(item.InstrumentNo, 100),
                    Description = Clean(item.TransactionDetails, 1000),
                    TransactionReferenceNumber = Clean(item.TransactionReferenceNo, 100),
                    Debit = decimal.Round(item.Debit, 2),
                    Credit = decimal.Round(item.Credit, 2),
                    Balance = decimal.Round(item.Balance, 2),
                    Remarks = remarks,
                    // Legacy UploadExcel assigns Ref = {Org}-ST-{n} for every imported row and
                    // does not keep bank-export "Ref" values in that column.
                    ReferenceNumber = null,
                    DateFormat = format,
                    YearId = request.YearId,
                    Attachment = Clean(!string.IsNullOrWhiteSpace(item.Attachment) ? item.Attachment : attachmentPath, 500),
                    IsManual = false,
                    CreatedByUserId = current.UserId
                    };
                }).ToList();

                if (createdRows.Count > 0)
                {
                    var seriesPrefix = await references.BankStatementSeriesPrefixAsync(current.TenantId, ct);
                    var allocatedRefs = await references.AllocateBankStatementReferencesAsync(current.TenantId, createdRows.Count, ct);
                    for (var i = 0; i < createdRows.Count; i++)
                    {
                        var imported = Clean(valid[i].ReferenceNo, 80);
                        createdRows[i].ReferenceNumber =
                            IsTenantBankStatementReference(imported, seriesPrefix) ? imported : allocatedRefs[i];
                    }
                }

                db.BankStatements.AddRange(createdRows);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return createdRows.Select(x => x.Id).ToList();
            }
            catch
            {
                // Retried attempts must not reuse entities left in a state
                // produced by a rolled-back transaction.
                db.ChangeTracker.Clear();
                throw;
            }
        });

        return await Map(db.BankStatements.AsNoTracking())
            .Where(x => createdIds.Contains(x.Id))
            .OrderByDescending(x => x.Id)
            .ToListAsync(ct);
    }

    public async Task<BankStatementTransferResultDto> TransferToRoznamchaAsync(
        BankStatementTransferRequest request,
        CancellationToken ct = default)
    {
        if (request.AccountId <= 0) throw new InvalidOperationException("Bank account is required.");
        if (request.DateTo < request.DateFrom) throw new InvalidOperationException("From Date cannot be later than To Date.");
        await ResolveAccountAsync(request.AccountId, ct);

        var settings = await db.AccountsModuleSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == current.TenantId, ct);
        if (settings?.DefaultFromAccountId is null || settings.DefaultToAccountId is null)
            throw new InvalidOperationException(
                "Configure Default From/To accounts in Accounts module settings before transferring statements to Roznamcha.");

        var counterFrom = settings.DefaultFromAccountId.Value;
        var counterTo = settings.DefaultToAccountId.Value;
        await ResolveAccountAsync(counterFrom, ct);
        await ResolveAccountAsync(counterTo, ct);
        if (counterFrom == request.AccountId || counterTo == request.AccountId)
            throw new InvalidOperationException("Default From/To accounts must be different from the selected bank statement account.");

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
        try
        {
        var lines = await db.BankStatements
            .Where(x => x.ChartAccountId == request.AccountId
                        && !x.IsMatched
                        && x.MatchedRoznamchaEntryId == null
                        && (x.PostingDate ?? x.ValueDate ?? x.StatementDate) >= request.DateFrom
                        && (x.PostingDate ?? x.ValueDate ?? x.StatementDate) <= request.DateTo)
            .OrderBy(x => x.PostingDate ?? x.ValueDate ?? x.StatementDate)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

        var transferred = 0;
        var skipped = 0;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var line in lines)
        {
            var debit = line.Debit ?? 0;
            var credit = line.Credit ?? 0;
            var amount = debit > 0 ? debit : credit;
            var transDate = line.PostingDate ?? line.ValueDate ?? line.StatementDate;
            if (amount <= 0 || !transDate.HasValue)
            {
                skipped++;
                continue;
            }

            // Debit on bank statement = money out → Payment (from bank → counter To)
            // Credit on bank statement = money in → Receipt (from counter From → bank)
            var isPayment = debit > 0;
            var entryTypeId = isPayment ? 1 : 2;
            var created = await roznamcha.CreateAsync(entryTypeId, new SaveRoznamchaEntryRequest
            {
                CategoryId = settings.BillingCategoryId,
                FromAccountId = isPayment ? request.AccountId : counterFrom,
                ToAccountId = isPayment ? counterTo : request.AccountId,
                TransactionTypeId = entryTypeId,
                InstrumentNo = line.InstrumentNo,
                Description = line.Description ?? $"Bank statement {line.ReferenceNumber}",
                Amount = amount,
                TransactionDate = transDate.Value,
                Remarks = line.Remarks,
                BankReference = line.TransactionReferenceNumber,
                BankLTReference = line.ReferenceNumber,
                IsManual = false,
                IsSettled = false
            }, ct);

            line.IsMatched = true;
            line.MatchedRoznamchaEntryId = created.Id;
            line.IsSettled = true;
            line.UpdatedByUserId = current.UserId;
            line.UpdatedOnUtc = DateTime.UtcNow;
            transferred++;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new BankStatementTransferResultDto
        {
            TransferredCount = transferred,
            SkippedCount = skipped,
            Message = transferred == 0
                ? "No unmatched statement lines found for the selected account and date range."
                : $"Transferred {transferred} statement line(s) to Roznamcha. Skipped {skipped}."
        };
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
        });
    }

    public async Task<BankStatementTransferSettingsDto> GetTransferSettingsAsync(CancellationToken ct = default)
    {
        var settings = await db.AccountsModuleSettings.AsNoTracking()
            .Where(x => x.TenantId == current.TenantId)
            .Select(x => new { x.DefaultFromAccountId, x.DefaultToAccountId })
            .FirstOrDefaultAsync(ct);

        if (settings == null)
            return new BankStatementTransferSettingsDto();

        var accountIds = new[] { settings.DefaultFromAccountId, settings.DefaultToAccountId }
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .Distinct()
            .ToArray();
        var accounts = await db.AccountsChartAccounts.AsNoTracking()
            .Where(x => accountIds.Contains(x.Id))
            .Select(x => new { x.Id, x.AccountName, x.AccountNumber })
            .ToDictionaryAsync(x => x.Id, ct);

        accounts.TryGetValue(settings.DefaultFromAccountId ?? 0, out var fromAccount);
        accounts.TryGetValue(settings.DefaultToAccountId ?? 0, out var toAccount);
        return new BankStatementTransferSettingsDto
        {
            DefaultFromAccountId = settings.DefaultFromAccountId,
            DefaultFromAccountName = fromAccount?.AccountName,
            DefaultFromAccountNumber = fromAccount?.AccountNumber,
            DefaultToAccountId = settings.DefaultToAccountId,
            DefaultToAccountName = toAccount?.AccountName,
            DefaultToAccountNumber = toAccount?.AccountNumber
        };
    }

    public async Task<BankStatementTransferSettingsDto> SaveTransferSettingsAsync(
        SaveBankStatementTransferSettingsRequest request,
        CancellationToken ct = default)
    {
        if (request.DefaultFromAccountId <= 0 || request.DefaultToAccountId <= 0)
            throw new InvalidOperationException("Default From Account and Default To Account are required.");

        await ResolveAccountAsync(request.DefaultFromAccountId, ct);
        await ResolveAccountAsync(request.DefaultToAccountId, ct);

        var settings = await db.AccountsModuleSettings
            .FirstOrDefaultAsync(x => x.TenantId == current.TenantId, ct);
        if (settings == null)
        {
            settings = new AccountsModuleSettings { TenantId = current.TenantId };
            db.AccountsModuleSettings.Add(settings);
        }

        settings.DefaultFromAccountId = request.DefaultFromAccountId;
        settings.DefaultToAccountId = request.DefaultToAccountId;
        await db.SaveChangesAsync(ct);
        return await GetTransferSettingsAsync(ct);
    }

    private async Task<(int Id, string AccountNumber, string? AccountReference)> ResolveAccountAsync(int accountId, CancellationToken ct)
    {
        var account = await db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.Id == accountId && x.IsActive)
            .Select(x => new { x.Id, x.AccountNumber, x.AccountReference })
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Account was not found or is inactive.");
        return (account.Id, account.AccountNumber, account.AccountReference);
    }

    private static void ValidateAmounts(decimal debit, decimal credit)
    {
        if (debit < 0 || credit < 0) throw new InvalidOperationException("Debit and credit cannot be negative.");
        if (debit > 0 && credit > 0) throw new InvalidOperationException("A statement row cannot contain both debit and credit.");
    }

    private async Task EnsurePairableAsync(BankStatement row, CancellationToken ct)
    {
        if (!row.IsSettled && !row.IsMatched && row.MatchedRoznamchaEntryId is null)
            return;

        string? rozRef = null;
        if (row.MatchedRoznamchaEntryId is long entryId)
        {
            rozRef = await db.RoznamchaEntries.AsNoTracking()
                .Where(x => x.Id == entryId)
                .Select(x => x.Ref)
                .FirstOrDefaultAsync(ct);
        }

        rozRef ??= LooksLikeRozRef(row.AccountNumber) ? row.AccountNumber!.Trim() : null;
        var target = string.IsNullOrWhiteSpace(rozRef) ? "a receipt or payment" : rozRef.Trim();
        throw new InvalidOperationException(
            $"{row.ReferenceNumber} is settled to {target}. Unsettle that entry first, then pair these two bank lines.");
    }

    private static void ValidateOppositePair(BankStatement first, BankStatement second)
    {
        if (first.ChartAccountId is null || first.ChartAccountId != second.ChartAccountId)
            throw new InvalidOperationException("Both lines must belong to the same bank account.");

        var firstDate = first.PostingDate ?? first.ValueDate;
        var secondDate = second.PostingDate ?? second.ValueDate;
        if (firstDate is null || firstDate != secondDate)
            throw new InvalidOperationException("Both lines must have the same posting date.");

        var firstDebit = decimal.Round(first.Debit ?? 0, 2);
        var firstCredit = decimal.Round(first.Credit ?? 0, 2);
        var secondDebit = decimal.Round(second.Debit ?? 0, 2);
        var secondCredit = decimal.Round(second.Credit ?? 0, 2);
        var firstIsDebit = firstDebit > 0 && firstCredit == 0;
        var firstIsCredit = firstCredit > 0 && firstDebit == 0;
        var secondIsDebit = secondDebit > 0 && secondCredit == 0;
        var secondIsCredit = secondCredit > 0 && secondDebit == 0;
        if (!((firstIsDebit && secondIsCredit) || (firstIsCredit && secondIsDebit)))
            throw new InvalidOperationException("Select one debit line and one credit line.");

        var firstAmount = firstIsDebit ? firstDebit : firstCredit;
        var secondAmount = secondIsDebit ? secondDebit : secondCredit;
        if (firstAmount != secondAmount)
            throw new InvalidOperationException("Both lines must have the same amount.");
    }

    private static bool AlreadyPaired(BankStatement row, string counterpartRef) =>
        row.IsReversal
        && string.Equals(row.AccountNumber?.Trim(), counterpartRef, StringComparison.OrdinalIgnoreCase);

    private void ApplyReversalPair(BankStatement row, string counterpartRef)
    {
        row.AccountNumber = Clean(counterpartRef, 50);
        row.IsReversal = true;
        row.IsSettled = false;
        row.IsMatched = false;
        row.MatchedRoznamchaEntryId = null;
        row.IsManual = false;
        row.StatusId = null;
        row.Remarks = null;
        row.UpdatedByUserId = current.UserId;
        row.UpdatedOnUtc = DateTime.UtcNow;
    }

    private async Task ReleaseSettleHoldsForBankLinesAsync(IReadOnlyCollection<long> bankStatementIds, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer() || bankStatementIds.Count == 0)
            return;

        foreach (var bankStatementId in bankStatementIds)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM dbo.BankSettleHold WHERE TenantId = {current.TenantId} AND BankStatementId = {bankStatementId}",
                ct);
        }
    }

    private async Task<IReadOnlyList<BankStatementDto>> LoadPairedRowsAsync(long firstId, long secondId, CancellationToken ct)
    {
        var first = await GetAsync(firstId, ct)
            ?? throw new InvalidOperationException("Paired bank statement could not be reloaded.");
        var second = await GetAsync(secondId, ct)
            ?? throw new InvalidOperationException("Paired bank statement could not be reloaded.");
        return [first, second];
    }

    private static bool LooksLikeRozRef(string? value)
    {
        var text = value?.Trim();
        return !string.IsNullOrWhiteSpace(text)
            && text.Contains('-', StringComparison.Ordinal)
            && (text.StartsWith("SACR-", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("SADB-", StringComparison.OrdinalIgnoreCase));
    }

    private static string PairSaveError(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("held", StringComparison.OrdinalIgnoreCase)
            ? "This bank entry is held and cannot be changed until the settle hold is released. Unsettle the linked receipt or payment first, then pair the two bank lines."
            : message;
    }

    private static void ApplyRow(BankStatement row, SaveBankStatementRequest request, string? accountRef)
    {
        row.ChartAccountId = request.AccountId;
        row.AccountNumber = Clean(accountRef, 50);
        row.ValueDate = request.ValueDate;
        row.PostingDate = request.PostingDate;
        row.StatementDate = request.PostingDate ?? request.ValueDate;
        row.InstrumentNo = Clean(request.InstrumentNo, 100);
        row.Description = Clean(request.TransactionDetails, 1000);
        row.TransactionReferenceNumber = Clean(request.TransactionReferenceNo, 100);
        row.Debit = decimal.Round(request.Debit, 2);
        row.Credit = decimal.Round(request.Credit, 2);
        row.Balance = decimal.Round(request.Balance, 2);
        row.Remarks = Clean(request.Remarks, 2000);
        row.ReferenceNumber = Clean(request.ReferenceNo, 80);
        row.Attachment = Clean(request.Attachment, 500);
        row.IsSettled = request.IsSettled;
        row.IsReversal = request.IsReversal;
        row.StatusId = request.StatusId;
        row.DateFormat = Clean(request.DateFormat, 40);
    }

    private IQueryable<BankStatementDto> Map(IQueryable<BankStatement> query) =>
        from s in query
        join a in db.AccountsChartAccounts.AsNoTracking() on s.ChartAccountId equals a.Id into accounts
        from a in accounts.DefaultIfEmpty()
        select new BankStatementDto
        {
            Id = s.Id,
            ReferenceNo = s.ReferenceNumber,
            AccountId = s.ChartAccountId,
            AccountReference = s.AccountNumber,
            ValueDate = s.ValueDate,
            PostingDate = s.PostingDate,
            InstrumentNo = s.InstrumentNo,
            TransactionDetails = s.Description,
            TransactionReferenceNo = s.TransactionReferenceNumber,
            Debit = s.Debit ?? 0,
            Credit = s.Credit ?? 0,
            Balance = s.Balance ?? 0,
            Remarks = s.Remarks,
            Attachment = s.Attachment,
            IsReversal = s.IsReversal,
            AccountName = a == null ? null : a.AccountName,
            IsSettled = s.IsSettled,
            IsManual = s.IsManual,
            IsMatched = s.IsMatched,
            StatusId = s.StatusId,
            DateFormat = s.DateFormat,
            ColorId = s.ColorId
        };

    private static string NormalizeDateFormat(string? dateFormat)
    {
        var value = (dateFormat ?? string.Empty).Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Please select an Excel Date Format.");
        return value is "MDY" or "DMY"
            ? value
            : throw new InvalidOperationException("Date format must be MDY or DMY.");
    }

    private static Dictionary<string, int> BuildHeaderMap(DataTable table)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var c = 0; c < table.Columns.Count; c++)
        {
            var name = NormalizeHeader(table.Columns[c].ColumnName);
            if (!string.IsNullOrWhiteSpace(name) && !map.ContainsKey(name))
                map[name] = c;
        }
        return map;
    }

    private static string NormalizeHeader(string? header)
    {
        var raw = (header ?? string.Empty).Trim().ToLowerInvariant();
        raw = Regex.Replace(raw, @"[^a-z0-9]+", "");
        return raw switch
        {
            "valuedate" or "value" or "valdate" => "valuedate",
            "postingdate" or "postdate" or "date" or "transdate" or "transactiondate" => "postingdate",
            "instrumentno" or "instrument" or "chequeno" or "checkno" => "instrumentno",
            "transactiondetails" or "details" or "description" or "narration" or "particulars" => "transactiondetails",
            "transactionrefno" or "transactionref" or "transactionreferenceno" or "transactionreferencenumber" or "txnref" or "bankref" => "transactionrefno",
            "stateref" or "ref" or "statementref" or "statementrefno" or "statementreferenceno" or "statementreference" or "referenceno" or "referencenumber" or "reference" or "refno" => "referenceno",
            "acctref" or "accountref" or "acctreference" or "accountreference" or "accountno" or "accountnumber" => "accountref",
            "acctid" or "accountid" => "accountid",
            "debit" or "debitamount" or "withdrawal" or "dr" => "debit",
            "credit" or "creditamount" or "deposit" or "cr" => "credit",
            "type" or "transactiontype" or "amounttype" or "debitcredit" or "drcr" or "entrytype" => "amounttype",
            "amount" or "transactionamount" or "debitcreditamount" or "valueamount" => "amount",
            "category" or "transactioncategory" => "category",
            "balance" or "runningbalance" => "balance",
            "remarks" or "remark" or "note" or "notes" => "remarks",
            "attachment" or "attachmentname" or "file" or "filename" => "attachment",
            _ => raw
        };
    }

    private static bool IsBlankStatementRow(DataRow dataRow, IReadOnlyDictionary<string, int> map)
    {
        static bool HasText(DataRow row, IReadOnlyDictionary<string, int> headers, string key)
        {
            if (!headers.TryGetValue(key, out var index)) return false;
            var value = row[index];
            if (value == null || value == DBNull.Value) return false;
            if (value is DateTime) return true;
            if (value is double or float or decimal or int or long)
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture) != 0;
            return !string.IsNullOrWhiteSpace(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        return !(
            HasText(dataRow, map, "valuedate")
            || HasText(dataRow, map, "postingdate")
            || HasText(dataRow, map, "debit")
            || HasText(dataRow, map, "credit")
            || HasText(dataRow, map, "amount")
            || HasText(dataRow, map, "amounttype")
            || HasText(dataRow, map, "balance")
            || HasText(dataRow, map, "instrumentno")
            || HasText(dataRow, map, "transactiondetails")
            || HasText(dataRow, map, "transactionrefno")
            || HasText(dataRow, map, "referenceno")
            || HasText(dataRow, map, "accountref")
            || HasText(dataRow, map, "attachment")
            || HasText(dataRow, map, "category")
            || HasText(dataRow, map, "remarks"));
    }

    private static BankStatementPreviewRowDto ParsePreviewRow(
        int rowNumber,
        DataRow dataRow,
        IReadOnlyDictionary<string, int> map,
        string dateFormat,
        int? year)
    {
        var errors = new List<string>();
        var valueDate = ReadDate(dataRow, map, "valuedate", dateFormat, year, errors, "Value Date");
        var postingDate = ReadDate(dataRow, map, "postingdate", dateFormat, year, errors, "Posting Date") ?? valueDate;
        var debit = ReadDecimal(dataRow, map, "debit", errors, "Debit");
        var credit = ReadDecimal(dataRow, map, "credit", errors, "Credit");
        var amount = ReadDecimal(dataRow, map, "amount", errors, "Amount");
        var amountType = ReadString(dataRow, map, "amounttype");
        var balance = ReadDecimal(dataRow, map, "balance", errors, "Balance");
        var details = ReadString(dataRow, map, "transactiondetails");

        // Some bank exports use one Amount column plus a Type/DR-CR column.
        // Convert that layout into the canonical Debit/Credit values used by
        // preview, persistence, and Roznamcha transfer.
        if (debit <= 0 && credit <= 0 && amount != 0)
        {
            if (IsDebitAmountType(amountType))
                debit = Math.Abs(amount);
            else if (IsCreditAmountType(amountType))
                credit = Math.Abs(amount);
            else if (string.IsNullOrWhiteSpace(amountType))
                errors.Add("Type is required when the file uses a single Amount column.");
            else
                errors.Add($"Type '{amountType}' must identify Debit or Credit.");
        }

        // Opening Balance lines often carry amount only in Balance (Debit/Credit blank).
        if (debit <= 0 && credit <= 0 && balance != 0 && IsOpeningBalanceDetails(details))
        {
            if (balance > 0) credit = Math.Abs(balance);
            else debit = Math.Abs(balance);
        }

        if (debit > 0 && credit > 0) errors.Add("Both debit and credit are present.");
        if (debit <= 0 && credit <= 0) errors.Add("Debit or Credit amount is required.");
        if (!valueDate.HasValue && !postingDate.HasValue) errors.Add("Value Date or Posting Date is required.");

        return new BankStatementPreviewRowDto
        {
            RowNumber = rowNumber,
            ValueDate = valueDate,
            PostingDate = postingDate,
            InstrumentNo = ReadString(dataRow, map, "instrumentno"),
            TransactionDetails = details,
            TransactionReferenceNo = ReadString(dataRow, map, "transactionrefno"),
            ReferenceNo = ReadString(dataRow, map, "referenceno"),
            AccountReference = ReadString(dataRow, map, "accountref"),
            AccountId = ReadInt(dataRow, map, "accountid"),
            Attachment = ReadString(dataRow, map, "attachment"),
            Debit = debit,
            Credit = credit,
            Balance = balance,
            Remarks = ReadString(dataRow, map, "remarks") ?? ReadString(dataRow, map, "category"),
            IsValid = errors.Count == 0,
            ErrorMessage = errors.Count == 0 ? null : string.Join(" ", errors)
        };
    }

    private static bool IsOpeningBalanceDetails(string? details)
    {
        if (string.IsNullOrWhiteSpace(details)) return false;
        var text = details.Trim().ToLowerInvariant();
        return text.Contains("opening balance")
            || text.Contains("opening bal")
            || text is "opening" or "op. balance" or "op balance";
    }

    private static bool IsDebitAmountType(string? value)
    {
        var type = NormalizeAmountType(value);
        return type is "debit" or "dr" or "withdrawal" or "withdraw" or "payment" or "moneyout" or "out";
    }

    private static bool IsCreditAmountType(string? value)
    {
        var type = NormalizeAmountType(value);
        return type is "credit" or "cr" or "deposit" or "receipt" or "moneyin" or "in";
    }

    private static string NormalizeAmountType(string? value) =>
        Regex.Replace((value ?? string.Empty).Trim().ToLowerInvariant(), @"[^a-z0-9]+", string.Empty);

    private static string? ReadString(DataRow row, IReadOnlyDictionary<string, int> map, string key)
    {
        if (!map.TryGetValue(key, out var index)) return null;
        var value = row[index];
        if (value == null || value == DBNull.Value) return null;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static int? ReadInt(DataRow row, IReadOnlyDictionary<string, int> map, string key)
    {
        if (!map.TryGetValue(key, out var index)) return null;
        var value = row[index];
        if (value == null || value == DBNull.Value) return null;
        if (value is int i) return i;
        if (value is long l) return (int)l;
        if (value is double d) return (int)d;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
        return int.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private static decimal ReadDecimal(DataRow row, IReadOnlyDictionary<string, int> map, string key, List<string> errors, string label)
    {
        if (!map.TryGetValue(key, out var index)) return 0;
        var value = row[index];
        if (value == null || value == DBNull.Value) return 0;
        if (value is double or float or decimal or int or long)
            return Math.Round(Convert.ToDecimal(value, CultureInfo.InvariantCulture), 2);
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(text)) return 0;
        text = text.Replace(",", "").Replace("(", "-").Replace(")", "");
        if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount))
            return Math.Round(amount, 2);
        errors.Add($"{label} is invalid.");
        return 0;
    }

    private static DateOnly? ReadDate(
        DataRow row,
        IReadOnlyDictionary<string, int> map,
        string key,
        string dateFormat,
        int? year,
        List<string> errors,
        string label)
    {
        if (!map.TryGetValue(key, out var index)) return null;
        var value = row[index];
        if (value == null || value == DBNull.Value) return null;
        if (value is DateTime dt) return DateOnly.FromDateTime(dt);
        if (value is double oa)
        {
            try { return DateOnly.FromDateTime(DateTime.FromOADate(oa)); }
            catch { errors.Add($"{label} is invalid."); return null; }
        }

        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return null;

        // When Excel has only day/month, apply selected Year.
        if (year is >= 1900 and <= 2100
            && Regex.IsMatch(text, @"^\d{1,2}([/\-.])\d{1,2}$"))
            text = $"{text}{text[text.IndexOfAny(['/', '-', '.'])]!}{year.Value}";

        var formats = dateFormat == "MDY"
            ? new[] { "M/d/yyyy", "MM/dd/yyyy", "M-d-yyyy", "MM-dd-yyyy", "yyyy-MM-dd" }
            : new[] { "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "yyyy-MM-dd" };

        if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            return DateOnly.FromDateTime(parsed);

        errors.Add($"{label} is invalid for {dateFormat}.");
        return null;
    }

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];

    private static bool IsTenantBankStatementReference(string? value, string seriesPrefix)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        if (!text.StartsWith(seriesPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = text[seriesPrefix.Length..];
        return suffix.Length > 0 && suffix.All(char.IsAsciiDigit);
    }
}
