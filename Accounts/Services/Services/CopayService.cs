using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using ExcelDataReader;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class CopayService(
    ApplicationDbContext db,
    ICurrentUserService current,
    IWebHostEnvironment environment) : ICopayService
{
    private const int LegacyCopayCategoryId = 54;
    private const int LegacyBillingCategoryId = 37;
    /// <summary>Legacy SettledCopayEntryWithBillingRoz searches billing TransDate up to 29 days before IMS date.</summary>
    private const int BillingMatchBackwardDays = 29;
    /// <summary>Legacy IMS machine/bank auto match looks forward 14 days after the same day.</summary>
    private const int LegacyImsAutoForwardDays = 14;
    private const int LegacyCopayHoldingAccountId = 1567;
    private const int LegacyCopayMerchantClearingAccountId = 1568;
    private const int LegacyCopayMerchantAccountId = 3608;
    private const int LegacyReceiptRoznamchaTypeId = 2;

    private const int StatusOpen = 14;
    private const int StatusSettled = 20;
    private const int StatusDeleted = 22;
    private const int StatusMerchantFee = 1060;
    private const int StatusSettledManually = 1066;
    private const int StatusCashCopay = 1058;
    private const int StatusImsWithBank = 1081;
    private const int StatusTargetSettled = 1082;
    private const int StatusWithBilling = 1083;
    private const int StatusWithMachine = 1084;
    private const int StatusWithCopayExcel = 1087;

    static CopayService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // ── Child Module 1: Merchant To Bank ───────────────────────────────────────

    public Task<PagedResult<ImsReceiptItemDto>> GetMerchantToBankListAsync(
        CopayFilterDto filter, CancellationToken ct = default)
        => QueryCopayRoznamchaGridAsync(filter, merchantBatch: true, ct);

    public Task<SettlementResultDto> SettleMerchantToBankAutoAsync(
        DateRangeDto dateRange, CancellationToken ct = default)
    {
        var tenantId = current.TenantId;
        return ExecuteRetriableTransactionAsync(async token =>
        {
            var config = await ResolveConfigAsync(tenantId, token);
        var tolerance = Math.Clamp(dateRange.ToleranceDays ?? config.BankMatchWindowDays, 0, 30);

        var entries = await db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId
                     && x.CategoryId == config.CategoryId
                     && !x.IsShow
                         && !x.IsDeleted
                     && !x.IsSettled
                     && x.TransDate >= dateRange.DateFrom
                     && x.TransDate <= dateRange.DateTo)
            .OrderBy(x => x.TransDate)
                .ThenBy(x => x.Id)
                .ToListAsync(token);

        if (entries.Count == 0)
        {
            return new SettlementResultDto
            {
                MatchedCount = 0,
                FailedCount = 0,
                TotalSettledAmount = 0,
                Messages = ["No unsettled merchant batch entries found in the specified date range."]
            };
        }

        var bankStatements = await db.BankStatements
                .Where(b => b.TenantId == tenantId && !b.IsSettled && b.PostingDate != null)
                .ToListAsync(token);

        var matchedCount = 0;
        decimal totalSettled = 0;

            await using var tx = await db.Database.BeginTransactionAsync(token);
        foreach (var entry in entries)
        {
            var entryAmount = entry.UsdAmount ?? entry.Amount ?? 0;
                if (entryAmount == 0)
                    continue;

                var matchedBank = FindLegacyCopayMerchantToBankMatch(bankStatements, entry.TransDate, entryAmount, tolerance);
                if (matchedBank == null)
                    continue;

                var bankLtRef = ResolveBankStatementLtRef(matchedBank);
                var now = DateTime.UtcNow;
                BankStatementRozSettlement.ApplySettledReceiptLink(
                    matchedBank, entry, current.UserId, now, StatusSettled);

                entry.IsSettled = true;
                entry.BankLtRef = bankLtRef;
                entry.EnterStatusId = StatusSettled;
                entry.ToAccountId = matchedBank.ChartAccountId;
                entry.UpdatedByUserId = current.UserId;
                entry.UpdatedOnUtc = now;

                db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                {
                    TenantId = tenantId,
                    RoznamchaEntryId = entry.Id,
                    Action = "SettledMerchantToBank",
                    Notes = $"Auto-matched with Bank Statement #{matchedBank.Id} (Posting: {matchedBank.PostingDate:yyyy-MM-dd}, Ref: {bankLtRef})",
                    ProcessedByUserId = current.UserId,
                    ProcessedOnUtc = now
                });
                db.CopaySettlementLinks.Add(NewSettlementLink(
                    tenantId, "MERCHANT_TO_BANK", entry.Ref, bankLtRef,
                    sourceRoznamchaEntryId: entry.Id, targetBankStatementId: matchedBank.Id,
                    statusId: StatusSettled, isManual: false));

                matchedCount++;
                totalSettled += Math.Abs(entryAmount);
        }

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

        return new SettlementResultDto
        {
            MatchedCount = matchedCount,
            FailedCount = entries.Count - matchedCount,
            TotalSettledAmount = totalSettled,
                Messages =
                [
                    $"Settlement completed: {matchedCount} batch entries matched with bank statements totaling ${totalSettled:N2}."
                ]
        };
        }, ct);
    }

    // ── Child Module 2: Copay IMS To Merchant Statement ────────────────────────

    public async Task<CopayImportResultDto> ImportMerchantPayoutExcelAsync(
        UploadMerchantPayoutDto dto, CancellationToken ct = default)
    {
        ValidateSpreadsheet(dto.File, "merchant payout");
        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, ct);
        var batch = await StartImportBatchAsync(tenantId, "MERCHANT_TO_BANK", dto.File, ct, allowReimportSameFile: true);

        var table = ReadFirstWorksheet(dto.File);
        if (table == null || table.Rows.Count == 0)
            throw new InvalidOperationException("The uploaded payout sheet contains no data rows.");

        var headers = BuildHeaderIndexMap(table);
        var tenantPrefix = await ResolveTenantPrefixAsync(tenantId, ct);
        var maxSeq = await GetMaxImsReceiptSequenceAsync(tenantId, tenantPrefix, ct);
        var attachmentPath = dto.Attachment == null ? null : await SaveUploadAsync(tenantId, dto.Attachment, ct);
        var attachmentName = dto.File != null ? Path.GetFileName(dto.File.FileName) : null;
        var clearingAccountId = config.MerchantClearingAccountId ?? config.HoldingAccountId;
        var entries = new List<RoznamchaEntry>();
        var results = new List<CopayImportRow>();
        var errors = new List<string>();
        List<BankStatement>? unsettledBanks = dto.AutoSettle
            ? await db.BankStatements.Where(b => b.TenantId == tenantId && !b.IsSettled).ToListAsync(ct)
            : null;
        var autoSettled = 0;
        DateOnly? sheetDateFrom = null;
        DateOnly? sheetDateTo = null;

        try
        {
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var sourceRow = r + 2;
            var row = table.Rows[r];
            batch.TotalRows++;
            var amount = ParseDecimalWithBrackets(ReadString(row, headers,
                "crdbamt", "cr_dbamt", "crdbeamt", "usdamount", "usdamt", "transactionamount", "amount", "payout", "net"));
            var date = ReadDateOnly(row, headers, dto.YearId, "transdate", "paymentdate", "date", "postingdate");
            var instrument = ReadString(row, headers, "instrumentno", "instrument", "batchid", "paymentno", "reference", "authcode");
            var description = ReadString(row, headers, "rdiscriptions", "rdescriptions", "rdiscription", "description", "memo", "remarks");

            if (!amount.HasValue || !date.HasValue || string.IsNullOrWhiteSpace(description))
            {
                AddImportError(results, batch, tenantId, sourceRow, $"invalid-payout|{sourceRow}",
                    "TransDate, Cr_DbAmt (amount), and RDiscriptions are required, matching legacy Copay roznamcha upload.", errors);
                continue;
            }

            if (sheetDateFrom == null || date < sheetDateFrom) sheetDateFrom = date;
            if (sheetDateTo == null || date > sheetDateTo) sheetDateTo = date;

            var legacyDuplicate = await db.RoznamchaEntries.AsNoTracking().AnyAsync(x =>
                x.TenantId == tenantId
                && !x.IsDeleted
                && x.FromAccountId == config.HoldingAccountId
                && x.Descriptions == description
                && x.TransDate == date
                && x.UsdAmount == amount, ct);
            if (legacyDuplicate || entries.Any(x =>
                    x.FromAccountId == config.HoldingAccountId
                    && x.Descriptions == description
                    && x.TransDate == date
                    && x.UsdAmount == amount))
            {
                batch.DuplicateRows++;
                results.Add(NewImportRow(batch, tenantId, sourceRow,
                    HashText($"{tenantId}|dup|{date:yyyyMMdd}|{amount:F2}|{Normalize(description)}"),
                    "Duplicate", "Row already exists in Copay (legacy duplicate rule)."));
                continue;
            }

            var mode = DetectTransactionModeId(ReadString(row, headers, "trancode", "tran_code", "transmode", "mode"));
            var fp = HashText($"{tenantId}|PAYOUT|{date:yyyyMMdd}|{amount:F2}|{mode}|{Normalize(instrument)}|{Normalize(description)}");
            maxSeq++;
            var entry = new RoznamchaEntry
            {
                TenantId = tenantId,
                Ref = $"{tenantPrefix}CR-{maxSeq}",
                TransDate = date.Value,
                Amount = 0,
                UsdAmount = amount,
                CategoryId = config.CategoryId,
                FromAccountId = config.HoldingAccountId,
                ToAccountId = clearingAccountId,
                RoznamchaTypeId = config.ReceiptTypeId,
                CurrencyId = config.CurrencyId,
                TransModeId = mode,
                InstrumentNo = instrument,
                Descriptions = description,
                Remarks = description,
                Attachment = attachmentPath ?? attachmentName,
                IsShow = false,
                IsSettled = false,
                EnterStatusId = StatusOpen,
                CreatedByUserId = current.UserId,
                CreatedOnUtc = DateTime.UtcNow
            };

            if (dto.AutoSettle && unsettledBanks != null)
            {
                var bankMatch = FindLegacyMerchantPayoutBankMatch(unsettledBanks, date.Value, amount.Value);
                if (bankMatch != null)
                {
                    var now = DateTime.UtcNow;
                    BankStatementRozSettlement.ApplySettledReceiptLink(
                        bankMatch, entry, current.UserId, now, StatusSettled);

                    entry.IsSettled = true;
                    entry.EnterStatusId = StatusSettled;
                    entry.ToAccountId = bankMatch.ChartAccountId ?? clearingAccountId;
                    entry.BankLtRef = ResolveBankStatementLtRef(bankMatch);
                    autoSettled++;
                }
            }

            entries.Add(entry);
            results.Add(NewImportRow(batch, tenantId, sourceRow, fp, "Imported", null, entry: entry));
        }

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (entries.Count > 0) await db.RoznamchaEntries.AddRangeAsync(entries, ct);
            if (results.Count > 0) await db.CopayImportRows.AddRangeAsync(results, ct);
            batch.ImportedRows = entries.Count;
            CompleteBatch(batch, errors);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });
        }
        finally
        {
            if (batch.Status == "Processing")
            {
                CompleteBatch(batch, errors);
                await db.SaveChangesAsync(ct);
            }
        }

        var response = ToImportResult(batch, errors);
        response.AutoSettledRows = autoSettled;
        response.SheetDateFrom = sheetDateFrom;
        response.SheetDateTo = sheetDateTo;
        if (sheetDateFrom.HasValue && sheetDateTo.HasValue && entries.Count == 0 && batch.DuplicateRows > 0)
        {
            response.ExistingRowsInRange = await db.RoznamchaEntries.AsNoTracking().CountAsync(x =>
                x.TenantId == tenantId
                && x.CategoryId == config.CategoryId
                && !x.IsShow
                && !x.IsDeleted
                && x.TransDate >= sheetDateFrom
                && x.TransDate <= sheetDateTo, ct);
        }

        if (entries.Count == 0 && errors.Count > 0 && batch.DuplicateRows == 0)
            throw new InvalidOperationException(errors[0]);
        return response;
    }

    public async Task<PagedResult<MerchantStatementItemDto>> GetMerchantStatementsAsync(
        CopayFilterDto filter, CancellationToken ct = default)
    {
        var tenantId = current.TenantId;
        var legacyOrgId = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => t.LegacyOrganizationId)
            .FirstOrDefaultAsync(ct);

        var query = db.CopayStatements.AsNoTracking().Where(x => x.TenantId == tenantId);
        if (legacyOrgId.HasValue)
        {
            query = query.Where(x =>
                x.LegacyOrganizationId == null || x.LegacyOrganizationId == legacyOrgId.Value);
        }

        if (filter.DateFrom.HasValue)
            query = query.Where(x => x.PaymentDate >= filter.DateFrom.Value);

        if (filter.DateTo.HasValue)
            query = query.Where(x => x.PaymentDate <= filter.DateTo.Value);

        if (filter.IsSettled.HasValue)
            query = query.Where(x => x.IsSettled == filter.IsSettled.Value);

        if (filter.StatusId.HasValue)
            query = query.Where(x => x.StatusId == filter.StatusId.Value);

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            var term = filter.SearchTerm.Trim();
            query = query.Where(x =>
                (x.Ref != null && x.Ref.Contains(term)) ||
                (x.CopayRef != null && x.CopayRef.Contains(term)) ||
                (x.CardNumber != null && x.CardNumber.Contains(term)) ||
                (x.PaymentNo != null && x.PaymentNo.Contains(term)) ||
                (x.GBOK_BatchID != null && x.GBOK_BatchID.Contains(term)) ||
                (x.ARNNumber != null && x.ARNNumber.Contains(term)) ||
                (x.BusinessName != null && x.BusinessName.Contains(term)));
        }

        var totalCount = await query.CountAsync(ct);
        var page = Math.Max(1, filter.PageNumber);
        var pageSize = Math.Clamp(filter.PageSize, 1, 200);

        var rows = await query
            .OrderByDescending(x => x.PaymentDate)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var accountIds = rows.Where(x => x.AcctId.HasValue).Select(x => x.AcctId!.Value).Distinct().ToList();
        var accountNames = await db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.AccountName, ct);
        var statusIds = rows.Where(x => x.StatusId.HasValue).Select(x => x.StatusId!.Value).Distinct().ToList();
        var manualSettleStatusId = await FindManualSettleStatusIdAsync(ct);
        if (manualSettleStatusId.HasValue)
            statusIds.Add(manualSettleStatusId.Value);
        statusIds.Add(StatusTargetSettled);
        statusIds.Add(StatusWithBilling);
        statusIds.Add(StatusImsWithBank);
        statusIds.Add(StatusWithCopayExcel);
        var statuses = await LoadCopayStatusStylesAsync(statusIds, ct);
        var manualSettleScope = await RozManualSettleStatus.LoadScopeAsync(db, tenantId, ct);

        var items = rows.Select(r =>
        {
            statuses.TryGetValue(r.StatusId ?? 0, out var status);
            status = ResolveManualSettleStyle(
                r.IsManual, r.IsSettled, r.StatusId, status, statuses, manualSettleScope, StatusWithBilling, r.AcctId);
            return new MerchantStatementItemDto
            {
            Id = r.Id,
            Ref = r.Ref,
            AcctId = r.AcctId,
            CardNumber = r.CardNumber,
            Currency = r.Currency,
            PaymentNo = r.PaymentNo,
            PaymentDate = r.PaymentDate,
            TransactionAmount = r.TransactionAmount,
            FundSource = r.FundSource,
            BusinessName = r.BusinessName,
            MerchantID = r.MerchantID,
            PaymentType = r.PaymentType,
            AdjustmentDescription = r.AdjustmentDescription,
            GBOK_BatchID = r.GBOK_BatchID,
            InterchangeDescription = r.InterchangeDescription,
            ARNNumber = r.ARNNumber,
            CopayRef = r.CopayRef,
            Attachment = r.Attachment,
            Remarks = r.Remarks,
            IsSettled = r.IsSettled,
            StatusId = status.Id > 0 ? status.Id : r.StatusId,
            StatusName = status.Name,
            StatusColor = status.ColorCode,
            StatusFontColor = status.FontColor,
            AccountName = r.AcctId.HasValue && accountNames.TryGetValue(r.AcctId.Value, out var accountName) ? accountName : null,
            IsManual = r.IsManual,
            MatchedRoznamchaEntryId = r.MatchedRoznamchaEntryId
            };
        }).ToList();

        return new PagedResult<MerchantStatementItemDto>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = page,
            PageSize = pageSize
        };
    }

    public async Task<CopayImportResultDto> ImportMerchantStatementExcelAsync(
        UploadMerchantStatementDto dto, CancellationToken ct = default)
    {
        if (dto.File == null || dto.File.Length == 0)
            throw new InvalidOperationException("Please select an Excel or CSV statement file to upload.");

        var ext = Path.GetExtension(dto.File.FileName).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xls" or ".csv"))
            throw new InvalidOperationException("Supported file types are .xlsx, .xls, and .csv.");

        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, ct);
        var accountId = dto.AccountId ?? config.MerchantAccountId;
        if (!accountId.HasValue)
            throw new InvalidOperationException("Select a merchant account or configure the tenant Copay merchant account.");
        if (config.MerchantAccountId.HasValue && accountId.Value != config.MerchantAccountId.Value)
            throw new InvalidOperationException("Copay merchant statement upload must use the configured merchant account.");
        var accountExists = await db.AccountsChartAccounts.AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Id == accountId.Value && x.IsActive, ct);
        if (!accountExists)
            throw new InvalidOperationException("The selected merchant account is not available for this tenant.");

        var batch = await StartImportBatchAsync(tenantId, "IMS_TO_MERCHANT", dto.File, ct, allowReimportSameFile: true);
        var table = ReadFirstWorksheet(dto.File);
        if (table == null || table.Rows.Count == 0)
            throw new InvalidOperationException("The uploaded statement contains no rows.");

        var headers = BuildHeaderIndexMap(table);
        var tenantPrefix = await ResolveTenantPrefixAsync(tenantId, ct);

        // Find the current highest numeric reference for statement rows
        var maxExistingSeq = await GetMaxStatementSequenceAsync(tenantId, tenantPrefix, ct);

        // Pre-fetch active statement fingerprints to avoid duplicates
        var fingerprintSet = (await db.CopayStatements.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SourceFingerprint != null)
            .Select(x => x.SourceFingerprint!)
            .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

        var importedStatements = new List<CopayStatement>();
        var rowResults = new List<CopayImportRow>();
        var errors = new List<string>();
        var sheetFileName = Path.GetFileName(dto.File.FileName.Replace('/', ' '));
        string? attachmentFileName = null;
        string? attachmentPath = null;
        if (dto.Attachment is { Length: > 0 })
        {
            attachmentFileName = Path.GetFileName(dto.Attachment.FileName.Replace('/', ' ').Replace(" ", ""));
            attachmentPath = await SaveUploadAsync(tenantId, dto.Attachment, ct);
        }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var sourceRow = r + 2;
            batch.TotalRows++;
            var amount = ReadDecimal(row, headers, "transactionamount", "amount", "total", "amt", "net", "trnamt");
            var date = ReadDateOnly(row, headers, dto.YearId, "paymentdate", "date", "transdate", "datetime", "settlementdate");
            var card = ReadString(row, headers, "cardnumber", "card", "account", "last4", "maskedpan");
            var paymentNo = ReadString(row, headers, "paymentno", "paymentid", "transno", "transactionid", "receiptno", "authcode");
            var batchId = ReadString(row, headers, "gbok_batchid", "gbokbatchid", "batchid", "batch");
            var arn = ReadString(row, headers, "arnnumber", "arn", "referencenumber");
            var paymentType = ReadString(row, headers, "paymenttype", "type", "transtype");
            var interchange = ReadString(row, headers, "interchangedescription", "interchange", "intdescription");

            if (!amount.HasValue && !date.HasValue && string.IsNullOrWhiteSpace(card) && string.IsNullOrWhiteSpace(paymentNo))
                continue;

            if (!amount.HasValue)
            {
                AddImportError(rowResults, batch, tenantId, sourceRow, $"invalid|{sourceRow}", "Transaction amount is missing or invalid.", errors);
                continue;
            }

            if (!date.HasValue)
            {
                AddImportError(rowResults, batch, tenantId, sourceRow, $"invalid-date|{sourceRow}", "Payment date is missing or invalid.", errors);
                continue;
            }

            var fp = HashText($"{tenantId}|{accountId}|{date:yyyyMMdd}|{amount:F2}|{Normalize(card)}|{Normalize(paymentNo)}|{Normalize(batchId)}|{Normalize(interchange)}|{Normalize(arn)}");
            if (fingerprintSet.Contains(fp))
            {
                batch.DuplicateRows++;
                rowResults.Add(NewImportRow(batch, tenantId, sourceRow, fp, "Duplicate", "The merchant statement row already exists."));
                continue;
            }

            if (await LegacyMerchantStatementExistsAsync(tenantId, amount.Value, card, paymentNo, date.Value, batchId, interchange, arn, ct))
            {
                batch.DuplicateRows++;
                fingerprintSet.Add(fp);
                rowResults.Add(NewImportRow(batch, tenantId, sourceRow, fp, "Duplicate", "The merchant statement row already exists (legacy key match)."));
                continue;
            }

            fingerprintSet.Add(fp);
            maxExistingSeq++;

            var isFee = string.Equals(paymentType, "Fee", StringComparison.OrdinalIgnoreCase)
                || paymentType?.Contains("fee", StringComparison.OrdinalIgnoreCase) == true;

            var statement = new CopayStatement
            {
                TenantId = tenantId,
                Ref = $"{tenantPrefix}-CO-{maxExistingSeq}",
                AcctId = accountId,
                YearId = dto.YearId,
                CardNumber = card,
                Currency = ReadString(row, headers, "currency") ?? "USD",
                PaymentNo = paymentNo,
                PaymentDate = date,
                TransactionAmount = amount,
                FundSource = ReadString(row, headers, "fundsource", "fund", "source", "cardtype"),
                BusinessName = ReadString(row, headers, "businessname", "business", "location", "merchantname"),
                MerchantID = ReadString(row, headers, "merchantid", "mid", "terminalid", "tid"),
                PaymentType = paymentType,
                AdjustmentDescription = ReadString(row, headers, "adjustmentdescription", "adjustment", "adjdescription", "description"),
                GBOK_BatchID = batchId,
                InterchangeDescription = interchange,
                ARNNumber = arn,
                Remarks = ReadString(row, headers, "remarks", "note"),
                IsSettled = false,
                StatusId = isFee ? StatusMerchantFee : StatusOpen,
                Attachment = attachmentFileName ?? sheetFileName,
                ImportBatchId = batch.Id,
                SourceRowNumber = sourceRow,
                SourceFingerprint = fp,
                CreatedByUserId = current.UserId,
                CreatedOnUtc = DateTime.UtcNow
            };

            importedStatements.Add(statement);
            rowResults.Add(NewImportRow(batch, tenantId, sourceRow, fp, "Imported", null, statement: statement));
        }

        if (importedStatements.Count == 0 && errors.Count == 0 && batch.DuplicateRows > 0)
            throw new InvalidOperationException("All rows in this merchant statement file already exist in Copay.");
        if (importedStatements.Count == 0 && errors.Count > 0)
            throw new InvalidOperationException($"No merchant statement rows could be imported. {errors[0]}");

        return await ExecuteRetriableTransactionAsync(async token =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
        if (importedStatements.Count > 0)
        {
                await db.CopayStatements.AddRangeAsync(importedStatements, token);
                await db.SaveChangesAsync(token);
                foreach (var statement in importedStatements)
                    await EnsureMerchantStatementDocumentAsync(tenantId, statement, sheetFileName, attachmentFileName, attachmentPath, token);
            }
            if (rowResults.Count > 0) await db.CopayImportRows.AddRangeAsync(rowResults, token);
        batch.ImportedRows = importedStatements.Count;
        CompleteBatch(batch, errors);
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            var response = ToImportResult(batch, errors);
            if (importedStatements.Count > 0)
            {
                response.SheetDateFrom = importedStatements.Min(x => x.PaymentDate)!.Value;
                response.SheetDateTo = importedStatements.Max(x => x.PaymentDate)!.Value;
            }
            return response;
        }, ct);
    }

    // ── Child Module 3: Copay IMS - Excel ──────────────────────────────────────

    public Task<PagedResult<ImsReceiptItemDto>> GetImsReceiptsAsync(
        CopayFilterDto filter, CancellationToken ct = default)
        => QueryCopayRoznamchaGridAsync(filter, merchantBatch: false, ct);

    public async Task<ImsReceiptItemDto> CreateImsReceiptAsync(
        CreateImsReceiptDto dto, CancellationToken ct = default)
    {
        if (dto.Amount <= 0) throw new InvalidOperationException("Amount must be greater than zero.");
        if (dto.TransDate == default) throw new InvalidOperationException("Transaction date is required.");

        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, ct);
        var toAccount = await db.AccountsChartAccounts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId
                && x.Id == dto.ToAccountId
                && x.CategoryId == config.CategoryId
                && x.IsActive, ct)
            ?? throw new InvalidOperationException("Select a valid Copay account.");

        var statusId = dto.StatusId ?? StatusOpen;
        var validStatus = await db.AccountsEntryStatuses.AsNoTracking()
            .AnyAsync(x => x.Id == statusId && x.IsActive
                && (x.TenantId == null || x.TenantId == tenantId), ct);
        if (!validStatus) throw new InvalidOperationException("Select a valid status.");

        var tenantPrefix = await ResolveTenantPrefixAsync(tenantId, ct);
        var sequence = await GetMaxImsReceiptSequenceAsync(tenantId, tenantPrefix, ct) + 1;
        var attachmentPath = dto.Attachment == null ? null : await SaveUploadAsync(tenantId, dto.Attachment, ct);
        var now = DateTime.UtcNow;
        var description = dto.PatientDescription?.Trim();
        var remarks = dto.Remarks?.Trim();
        var manualSettleStatusId = await FindManualSettleStatusIdAsync(ct);

        var entry = new RoznamchaEntry
        {
            TenantId = tenantId,
            Ref = $"{tenantPrefix}CR-{sequence}",
            RoznamchaTypeId = config.ReceiptTypeId,
            CategoryId = config.CategoryId,
            FromAccountId = config.HoldingAccountId,
            ToAccountId = toAccount.Id,
            CurrencyId = config.CurrencyId,
            Amount = 0,
            UsdAmount = dto.Amount,
            InstrumentNo = dto.InstrumentNo?.Trim(),
            Descriptions = description,
            PatientInfo = description,
            Remarks = remarks,
            TransDate = dto.TransDate,
            EnterStatusId = statusId,
            Attachment = attachmentPath,
            IsShow = true,
            IsSettled = statusId == StatusSettled || statusId == manualSettleStatusId,
            IsManual = true,
            CreatedByUserId = current.UserId,
            CreatedOnUtc = now
        };

        db.RoznamchaEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = tenantId,
            RoznamchaEntryId = entry.Id,
            Action = "Created",
            Notes = "Manual Copay IMS receipt created.",
            ProcessedByUserId = current.UserId,
            ProcessedOnUtc = now
        });
        await db.SaveChangesAsync(ct);

        var created = await QueryCopayRoznamchaGridAsync(new CopayFilterDto
        {
            DateFrom = dto.TransDate,
            DateTo = dto.TransDate,
            SearchTerm = entry.Ref,
            PageNumber = 1,
            PageSize = 1
        }, merchantBatch: false, ct);
        return created.Items.First();
    }

    private async Task<PagedResult<ImsReceiptItemDto>> QueryCopayRoznamchaGridAsync(
        CopayFilterDto filter, bool merchantBatch, CancellationToken ct)
    {
        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, ct);
        var query = db.RoznamchaEntries.AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.CategoryId == config.CategoryId
                && !x.IsDeleted);

        // Legacy /Copay/Index (Merchant To Bank) lists category 54 receipts where isShow IS NULL.
        // IMS Excel / CopayView lists isShow = true patient collections.
        if (merchantBatch)
            query = query.Where(x => !x.IsShow && x.RoznamchaTypeId == config.ReceiptTypeId);
        else
            query = query.Where(x => x.IsShow);

        if (filter.DateFrom.HasValue)
            query = query.Where(x => x.TransDate >= filter.DateFrom.Value);

        if (filter.DateTo.HasValue)
            query = query.Where(x => x.TransDate <= filter.DateTo.Value);

        if (!merchantBatch)
            query = query.Where(x => x.RoznamchaTypeId == config.ReceiptTypeId);

        if (filter.IsSettled.HasValue)
            query = query.Where(x => x.IsSettled == filter.IsSettled.Value);

        if (filter.StatusId.HasValue)
            query = query.Where(x => x.EnterStatusId == filter.StatusId.Value);

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            var term = filter.SearchTerm.Trim();
            query = query.Where(x =>
                (x.Ref != null && x.Ref.Contains(term)) ||
                (x.Descriptions != null && x.Descriptions.Contains(term)) ||
                (x.PatientInfo != null && x.PatientInfo.Contains(term)) ||
                (x.InstrumentNo != null && x.InstrumentNo.Contains(term)) ||
                (x.Reference != null && x.Reference.Contains(term)) ||
                (x.BankLtRef != null && x.BankLtRef.Contains(term)) ||
                (x.Remarks != null && x.Remarks.Contains(term)));
        }

        var totalCount = await query.CountAsync(ct);
        var page = Math.Max(1, filter.PageNumber);
        var pageSize = Math.Clamp(filter.PageSize, 1, 200);

        var rows = await query
            .OrderByDescending(x => x.TransDate)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var statusIds = rows.Where(x => x.EnterStatusId.HasValue).Select(x => x.EnterStatusId!.Value).Distinct().ToList();
        var manualSettleStatusId = await FindManualSettleStatusIdAsync(ct);
        if (manualSettleStatusId.HasValue)
            statusIds.Add(manualSettleStatusId.Value);
        statusIds.Add(StatusSettled);
        statusIds.Add(StatusTargetSettled);
        if (merchantBatch)
        {
            statusIds.Add(StatusOpen);
            statusIds.Add(18);
            statusIds.Add(StatusSettled);
        }
        var manualSettleScope = await RozManualSettleStatus.LoadScopeAsync(db, tenantId, ct);
        var statuses = merchantBatch
            ? await LoadRoznamchaStatusStylesAsync(statusIds, ct)
            : await LoadCopayStatusStylesAsync(statusIds, ct);
        var modeIds = rows.Where(x => x.TransModeId.HasValue).Select(x => x.TransModeId!.Value).Distinct().ToList();
        var modes = await db.AccountsTransModes.AsNoTracking().Where(x => modeIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var typeIds = rows.Where(x => x.TransTypeId.HasValue).Select(x => x.TransTypeId!.Value).Distinct().ToList();
        var types = await db.AccountsTransTypes.AsNoTracking().Where(x => typeIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var accountIds = rows.SelectMany(x => new int?[] { x.FromAccountId, x.ToAccountId }).Where(x => x.HasValue)
            .Select(x => x!.Value).Distinct().ToList();
        var accounts = await db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);

        var rtypeIds = rows.Where(x => x.RoznamchaTypeId.HasValue).Select(x => x.RoznamchaTypeId!.Value).Distinct().ToList();
        var rozTypes = await db.AccountsRoznamchaTypes.AsNoTracking()
            .Where(x => rtypeIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        var catIds = accounts.Values.Where(a => a.CategoryId.HasValue).Select(a => a.CategoryId!.Value)
            .Concat(rows.Where(r => r.CategoryId.HasValue).Select(r => r.CategoryId!.Value)).Distinct().ToList();
        var categories = await db.AccountsCategories.AsNoTracking()
            .Where(x => x.TenantId == tenantId && catIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        var currencyIds = rows.Where(x => x.CurrencyId.HasValue).Select(x => x.CurrencyId!.Value).Distinct().ToList();
        var currencies = await db.AccountsCurrencies.AsNoTracking().Where(x => currencyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, ct);

        var items = rows.Select(r =>
        {
            var statusStyle = ResolveRozGridStatus(r, merchantBatch, statuses, manualSettleStatusId, manualSettleScope);
            accounts.TryGetValue(r.FromAccountId ?? 0, out var fromAcc);
            accounts.TryGetValue(r.ToAccountId ?? 0, out var toAcc);

            var catName = r.CategoryId.HasValue && categories.TryGetValue(r.CategoryId.Value, out var cn) ? cn : "Copay";
            var toCatName = toAcc?.CategoryId.HasValue == true && categories.TryGetValue(toAcc.CategoryId.Value, out var tcn) ? tcn : catName;
            var rtypeName = r.RoznamchaTypeId.HasValue && rozTypes.TryGetValue(r.RoznamchaTypeId.Value, out var rtn) ? rtn : "Receipt";

            return new ImsReceiptItemDto
            {
                Id = r.Id,
                SNo = r.SNo,
                Ref = r.Ref,
                RoznamchaTypeName = rtypeName,
                CategoryName = catName,
                FromAccountId = r.FromAccountId,
                FromAccountName = fromAcc?.AccountName,
                FromAccountNumber = fromAcc?.AccountNumber,
                ToCategoryName = toCatName,
                ToAccountId = r.ToAccountId,
                ToAccountName = toAcc?.AccountName,
                ToAccountNumber = toAcc?.AccountNumber,
                TransTypeId = r.TransTypeId,
                TransTypeName = r.TransTypeId.HasValue && types.TryGetValue(r.TransTypeId.Value, out var typeName) ? typeName : "Not Specified",
                TransModeId = r.TransModeId,
                TransModeName = r.TransModeId.HasValue && modes.TryGetValue(r.TransModeId.Value, out var modeName) ? modeName : GetTransModeName(r.TransModeId),
                CreatedDate = r.CreatedOnUtc,
                InstrumentNo = r.InstrumentNo,
                Description = r.Descriptions,
                BankLtRef = r.BankLtRef,
                TransDate = r.TransDate,
                Adjustment = r.Adjustment,
                Amount = r.Amount,
                UsdAmount = r.UsdAmount,
                PaidCopayAmount = r.PaidCopayAmount,
                PatientInfo = r.PatientInfo,
                Reference = r.Reference,
                ReferralSource = r.ReferralSource,
                Qty = r.Qty,
                Rate = r.Rate,
                EnterStatusId = statusStyle.Id,
                EnterStatusName = statusStyle.Name,
                IsDeleted = r.IsDeleted,
                Attachment = r.Attachment,
                Image = r.Attachment,
                LibRef = r.LibRef,
                Remarks = r.Remarks,
                IsSettled = r.IsSettled,
                StatusColor = statusStyle.ColorCode,
                StatusFontColor = statusStyle.FontColor,
                CurrencyId = r.CurrencyId,
                CurrencyCode = r.CurrencyId.HasValue && currencies.TryGetValue(r.CurrencyId.Value, out var code) ? code : null,
                CreatedOnUtc = r.CreatedOnUtc,
                IsManual = r.IsManual
            };
        }).ToList();

        return new PagedResult<ImsReceiptItemDto>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = page,
            PageSize = pageSize
        };
    }

    public async Task<IReadOnlyList<ImsReceiptItemDto>> GetImsVerificationAsync(
        DateRangeDto dateRange, CancellationToken ct = default)
    {
        if (dateRange.DateTo < dateRange.DateFrom)
            throw new InvalidOperationException("Date To must be on or after Date From.");

        var result = await GetImsReceiptsAsync(new CopayFilterDto
        {
            DateFrom = dateRange.DateFrom,
            DateTo = dateRange.DateTo,
            PageNumber = 1,
            PageSize = 200
        }, ct);
        return result.Items;
    }

    public async Task<IReadOnlyList<CopayProcessLogDto>> GetProcessLogsAsync(
        long entryId, CancellationToken ct = default)
    {
        var tenantId = current.TenantId;
        var entryExists = await db.RoznamchaEntries.AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Id == entryId, ct);
        var statementExists = await db.CopayStatements.AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Id == entryId, ct);
        if (!entryExists && !statementExists) throw new KeyNotFoundException("Copay entry was not found.");

        var logs = await db.RoznamchaEntryProcessLogs.AsNoTracking()
            .Where(x => entryExists && x.TenantId == tenantId && x.RoznamchaEntryId == entryId)
            .OrderByDescending(x => x.ProcessedOnUtc)
            .ToListAsync(ct);
        var links = await db.CopaySettlementLinks.AsNoTracking()
            .Where(x => x.TenantId == tenantId &&
                ((entryExists && (x.SourceRoznamchaEntryId == entryId || x.TargetRoznamchaEntryId == entryId)) ||
                 (statementExists && (x.SourceCopayStatementId == entryId || x.TargetCopayStatementId == entryId))))
            .OrderByDescending(x => x.CreatedOnUtc)
            .ToListAsync(ct);
        var statusIds = logs.Where(x => x.StatusId.HasValue).Select(x => x.StatusId!.Value)
            .Concat(links.Where(x => x.StatusId.HasValue).Select(x => x.StatusId!.Value)).Distinct().ToList();
        var statusStyles = await LoadCopayStatusStylesAsync(statusIds, ct);

        var result = logs.Select(x => new CopayProcessLogDto
        {
            Id = x.Id,
            RoznamchaEntryId = x.RoznamchaEntryId,
            Action = x.Action,
            Notes = x.Notes,
            StatusId = x.StatusId,
            StatusName = x.StatusId.HasValue && statusStyles.TryGetValue(x.StatusId.Value, out var style) ? style.Name : null,
            ProcessedByUserId = x.ProcessedByUserId,
            ProcessedOnUtc = x.ProcessedOnUtc
        }).ToList();
        result.AddRange(links.Select(x => new CopayProcessLogDto
        {
            Id = x.Id,
            RoznamchaEntryId = x.SourceRoznamchaEntryId,
            CopayStatementId = x.SourceCopayStatementId,
            SourceReference = x.SourceReference,
            TargetReference = x.TargetReference,
            LinkType = x.LinkType,
            IsActive = x.IsActive,
            Action = x.IsActive ? x.LinkType : $"{x.LinkType} (Un-set)",
            Notes = x.Remarks ?? $"{x.SourceReference} → {x.TargetReference}",
            StatusId = x.StatusId,
            StatusName = x.StatusId.HasValue && statusStyles.TryGetValue(x.StatusId.Value, out var linkStyle) ? linkStyle.Name : null,
            ProcessedByUserId = x.IsActive ? x.CreatedByUserId : x.VoidedByUserId,
            ProcessedOnUtc = x.IsActive ? x.CreatedOnUtc : x.VoidedOnUtc ?? x.CreatedOnUtc
        }));
        return result.OrderByDescending(x => x.ProcessedOnUtc).ToList();
    }

    public async Task<CopayImportResultDto> ImportImsDailySheetAsync(UploadImsSheetDto dto, CancellationToken ct = default)
    {
        if (dto.File == null || dto.File.Length == 0)
            throw new InvalidOperationException("Please select an IMS collection sheet file to upload.");

        var ext = Path.GetExtension(dto.File.FileName).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xls" or ".csv"))
            throw new InvalidOperationException("Supported file types are .xlsx, .xls, and .csv.");

        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, ct);
        if (!config.MerchantClearingAccountId.HasValue)
            throw new InvalidOperationException("Copay merchant clearing account is not configured for this tenant.");

        var batch = await StartImportBatchAsync(tenantId, "IMS_EXCEL", dto.File, ct, allowReimportSameFile: true);
        if (batch.Status == "Duplicate") return ToImportResult(batch);

        var sheetStoredPath = await SaveUploadAsync(tenantId, dto.File, ct);
        var sheetFileName = Path.GetFileName(dto.File.FileName.Replace('\\', '/'));
        string? attachmentStoredPath = null;
        string? attachmentFileName = null;
        if (dto.Attachment != null)
        {
            attachmentStoredPath = await SaveUploadAsync(tenantId, dto.Attachment, ct);
            attachmentFileName = Path.GetFileName(dto.Attachment.FileName.Replace('\\', '/'));
        }

        var table = ReadFirstWorksheet(dto.File);
        if (table == null || table.Rows.Count == 0)
            throw new InvalidOperationException("The uploaded sheet has no data rows.");

        var headers = BuildHeaderIndexMap(table);
        var tenantPrefix = await ResolveTenantPrefixAsync(tenantId, ct);
        var maxSeq = await GetMaxImsReceiptSequenceAsync(tenantId, tenantPrefix, ct);

        var entries = new List<RoznamchaEntry>();
        var rowResults = new List<CopayImportRow>();
        var errors = new List<string>();

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var sourceRow = r + 2;
            if (IsSpreadsheetRowEmpty(row))
                continue;

            batch.TotalRows++;

            var amount = ReadDecimal(row, headers, "crdbamt", "cr_dbamt", "usdamount", "amount", "copay", "amt")
                ?? ParseDecimalWithBrackets(ReadString(row, headers, "crdbamt", "cr_dbamt", "usdamount", "amount", "copay", "amt"));
            if (!amount.HasValue)
            {
                AddImportError(rowResults, batch, tenantId, sourceRow, $"invalid|{sourceRow}", "Copay amount (Cr_DbAmt) is missing or invalid.", errors);
                continue;
            }

            var date = ReadDateOnly(row, headers, dto.YearId, "transdate", "date", "receiptdate");
            if (!date.HasValue)
            {
                AddImportError(rowResults, batch, tenantId, sourceRow, $"invalid-date|{sourceRow}", "Transaction date (TransDate) is missing or invalid. Use MM/dd/yyyy or a valid Excel date.", errors);
                continue;
            }

            var modeRaw = ReadString(row, headers, "trancode", "tran_code", "transmode", "trans_mode", "mode", "paymentmode", "transmodeid");
            var transModeId = DetectTransactionModeId(modeRaw);
            var transTypeId = DetectTransactionTypeId(ReadString(row, headers,
                "transtype", "trans_type", "cardtype", "card_type"));

            // Legacy CopayView maps RDiscriptions separately from PatientInfo / Remarks.
            var description = ReadString(row, headers, "rdiscriptions", "rdescriptions", "description", "discriptions");
            var patientInfo = ReadString(row, headers, "patientinfo", "patientname", "patient", "mrn", "name", "account");
            if (string.IsNullOrWhiteSpace(patientInfo))
                patientInfo = description;
            var instrumentNo = ReadString(row, headers, "instrumentno", "instrument_no", "checkno", "check_no", "cardlast4", "auth");
            var remarks = ReadString(row, headers, "remarks", "note");
            var reference = ReadString(row, headers, "refrence", "reference", "receiptno", "transactionreference");
            var referralSource = ReadString(row, headers, "referralsource", "referral", "source");
            var paidCopay = ReadDecimal(row, headers, "paidcopamt", "paidcopayamount", "paid")
                ?? ParseDecimalWithBrackets(ReadString(row, headers, "paidcopamt", "paidcopayamount", "paid"));

            var fp = HashText($"{tenantId}|{date:yyyyMMdd}|{amount:F2}|{transModeId}|{Normalize(instrumentNo)}|{Normalize(description)}|{Normalize(patientInfo)}|{Normalize(reference)}");

            maxSeq++;
            var entry = new RoznamchaEntry
            {
                TenantId = tenantId,
                Ref = $"{tenantPrefix}CR-{maxSeq}",
                TransDate = date.Value,
                Amount = 0,
                UsdAmount = amount,
                CategoryId = config.CategoryId,
                FromAccountId = config.HoldingAccountId,
                ToAccountId = config.MerchantClearingAccountId,
                RoznamchaTypeId = config.ReceiptTypeId,
                CurrencyId = config.CurrencyId,
                TransModeId = transModeId,
                TransTypeId = transTypeId,
                IsShow = true,
                IsSettled = false,
                EnterStatusId = transModeId == 1 ? StatusCashCopay : StatusOpen,
                PatientInfo = patientInfo,
                InstrumentNo = instrumentNo,
                Descriptions = description,
                Remarks = remarks,
                Reference = reference,
                ReferralSource = referralSource,
                PaidCopayAmount = paidCopay,
                Attachment = attachmentFileName ?? sheetFileName,
                CreatedByUserId = current.UserId,
                CreatedOnUtc = DateTime.UtcNow
            };

            entries.Add(entry);
            rowResults.Add(NewImportRow(batch, tenantId, sourceRow, fp, "Imported", null, entry: entry));
        }

        if (entries.Count == 0 && errors.Count == 0 && batch.TotalRows > 0)
            throw new InvalidOperationException("No IMS receipt rows could be imported. Every row was empty or skipped.");
        if (entries.Count == 0 && errors.Count > 0)
            throw new InvalidOperationException($"No IMS receipt rows could be imported. {errors[0]}");

        return await ExecuteRetriableTransactionAsync(async token =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
        if (entries.Count > 0)
        {
                await db.RoznamchaEntries.AddRangeAsync(entries, token);
                await db.SaveChangesAsync(token);
        }
            if (rowResults.Count > 0) await db.CopayImportRows.AddRangeAsync(rowResults, token);
        batch.ImportedRows = entries.Count;
        CompleteBatch(batch, errors);
            foreach (var entry in entries)
                await EnsureImsImportDocumentAsync(tenantId, entry, sheetFileName, sheetStoredPath, attachmentFileName, attachmentStoredPath, token);

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            var response = ToImportResult(batch, errors);
            if (entries.Count > 0)
            {
                response.SheetDateFrom = entries.Min(x => x.TransDate);
                response.SheetDateTo = entries.Max(x => x.TransDate);
            }
            return response;
        }, ct);
    }

    public Task<SettlementResultDto> SettleImsAutoAsync(
        DateRangeDto dateRange, CancellationToken ct = default)
    {
        return ExecuteRetriableTransactionAsync(async token =>
    {
        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, token);
        var tolerance = Math.Clamp(Math.Min(config.MerchantMatchWindowDays, LegacyImsAutoForwardDays), 0, LegacyImsAutoForwardDays);

        // Fetch unsettled patient copay collection entries (excluding Cash (CA), which never appears on a card terminal statement)
        var entries = await db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId
                     && x.CategoryId == config.CategoryId
                     && x.IsShow
                     && !x.IsDeleted
                     && !x.IsSettled
                     && x.TransModeId != 1 // Cash is excluded from merchant terminal reconciliation
                     && (x.UsdAmount ?? 0) > 0
                     && x.TransDate >= dateRange.DateFrom
                     && x.TransDate <= dateRange.DateTo)
            .OrderBy(x => x.TransDate)
            .ToListAsync(token);

        if (entries.Count == 0)
        {
            return new SettlementResultDto
            {
                MatchedCount = 0,
                FailedCount = 0,
                TotalSettledAmount = 0,
                Messages = ["No unsettled non-cash IMS collection entries found in the given date range."]
            };
        }

        // Fetch candidate unsettled merchant statements
        var maxStatementDate = dateRange.DateTo.AddDays(tolerance);
        var statements = await db.CopayStatements
            .Where(s => s.TenantId == tenantId
                     && !s.IsSettled
                     && s.PaymentDate != null
                     && s.PaymentDate >= dateRange.DateFrom
                     && s.PaymentDate <= maxStatementDate)
            .ToListAsync(token);

        // Legacy SettledCopayEntry matched -ST- instruments against any tenant bank line with that instrument.
        var bankStatements = await db.BankStatements
            .Where(b => b.TenantId == tenantId && b.InstrumentNo != null)
            .ToListAsync(token);

        var matchedCount = 0;
        decimal totalSettled = 0;
        var messages = new List<string>();

        await using var tx = await db.Database.BeginTransactionAsync(token);

        foreach (var entry in entries)
        {
            var amount = entry.UsdAmount ?? entry.Amount ?? 0;

            // Direct check for -ST- (Statement/Direct Bank deposit instruments)
            if (entry.InstrumentNo != null && entry.InstrumentNo.Contains("-ST-", StringComparison.OrdinalIgnoreCase))
            {
                var bankMatch = bankStatements.FirstOrDefault(b =>
                    string.Equals(b.InstrumentNo, entry.InstrumentNo, StringComparison.Ordinal));

                if (bankMatch != null)
                {
                    var bankLtRef = ResolveBankStatementLtRef(bankMatch);
                    var settledStatus = entry.IsManual
                        ? await ResolveManualSettleStatusIdAsync(
                            StatusSettledManually, token, entry.FromAccountId, entry.ToAccountId, bankMatch.ChartAccountId)
                        : StatusSettled;
                    bankMatch.IsSettled = true;
                    bankMatch.IsManual = true;
                    StoreBankAcctRef(bankMatch, entry.Ref);
                    bankMatch.MatchedRoznamchaEntryId = entry.Id;
                    bankMatch.UpdatedByUserId = current.UserId;
                    bankMatch.UpdatedOnUtc = DateTime.UtcNow;

                    entry.IsSettled = true;
                    entry.IsManual = true;
                    entry.IsShow = true;
                    entry.EnterStatusId = settledStatus;
                    entry.BankLtRef = bankLtRef;
                    entry.ToAccountId = bankMatch.ChartAccountId;
                    entry.UpdatedByUserId = current.UserId;
                    entry.UpdatedOnUtc = DateTime.UtcNow;

                    db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                    {
                        TenantId = tenantId,
                        RoznamchaEntryId = entry.Id,
                        Action = "SettledImsWithBank",
                        Notes = $"Auto-matched via InstrumentNo {entry.InstrumentNo} with Bank Statement #{bankMatch.Id}",
                        ProcessedByUserId = current.UserId,
                        ProcessedOnUtc = DateTime.UtcNow
                    });
                    db.CopaySettlementLinks.Add(NewSettlementLink(
                        tenantId, "IMS_TO_BANK", entry.Ref, bankMatch.BankRef ?? bankMatch.TransactionReferenceNumber,
                        sourceRoznamchaEntryId: entry.Id, targetBankStatementId: bankMatch.Id,
                        statusId: settledStatus, isManual: true));

                    matchedCount++;
                    totalSettled += amount;
                    continue;
                }
            }

            var match = FindFirstMerchantMatch(statements, entry.TransDate, amount, tolerance);

            if (match != null)
            {
                // Link merchant statement
                match.IsSettled = true;
                match.CopayRef = entry.Ref;
                match.StatusId = StatusSettled;
                match.MatchedRoznamchaEntryId = entry.Id;
                match.UpdatedByUserId = current.UserId;
                match.UpdatedOnUtc = DateTime.UtcNow;

                // Link roznamcha entry
                entry.IsSettled = true;
                entry.EnterStatusId = StatusSettled;
                entry.Reference = match.Ref;
                entry.BankLtRef = match.Ref;
                entry.ToAccountId = match.AcctId ?? entry.ToAccountId;
                entry.IsShow = true;
                entry.UpdatedByUserId = current.UserId;
                entry.UpdatedOnUtc = DateTime.UtcNow;

                db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                {
                    TenantId = tenantId,
                    RoznamchaEntryId = entry.Id,
                    Action = "SettledImsAuto",
                    Notes = $"Auto-matched with Merchant Statement {match.Ref} (Date: {match.PaymentDate:yyyy-MM-dd}, Amount: ${match.TransactionAmount:N2})",
                    ProcessedByUserId = current.UserId,
                    ProcessedOnUtc = DateTime.UtcNow
                });
                db.CopaySettlementLinks.Add(NewSettlementLink(
                    tenantId, "IMS_TO_MERCHANT", entry.Ref, match.Ref,
                    sourceRoznamchaEntryId: entry.Id, targetCopayStatementId: match.Id,
                    statusId: StatusSettled, isManual: false));

                matchedCount++;
                totalSettled += amount;
            }
        }

        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);

        messages.Add($"Auto settlement completed: {matchedCount} collection entries matched with merchant statements totaling ${totalSettled:N2}.");
        return new SettlementResultDto
        {
            MatchedCount = matchedCount,
            FailedCount = entries.Count - matchedCount,
            TotalSettledAmount = totalSettled,
            Messages = messages
        };
        }, ct);
    }

    public Task<SettlementResultDto> SettleImsWithBankAutoAsync(
        DateRangeDto dateRange, CancellationToken ct = default)
    {
        return ExecuteRetriableTransactionAsync(async token =>
    {
        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, token);
        var tolerance = Math.Clamp(Math.Min(config.MerchantMatchWindowDays, LegacyImsAutoForwardDays), 0, LegacyImsAutoForwardDays);

        // Fetch unsettled collection entries (Cheques, direct payments, etc.)
        var entries = await db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId
                     && x.CategoryId == config.CategoryId
                     && x.IsShow
                     && !x.IsDeleted
                     && !x.IsSettled
                     && x.RoznamchaTypeId == config.ReceiptTypeId
                     && x.TransModeId != 1
                     && (x.UsdAmount ?? 0) > 0
                     && x.TransDate >= dateRange.DateFrom
                     && x.TransDate <= dateRange.DateTo)
            .OrderBy(x => x.TransDate)
            .ToListAsync(token);

        if (entries.Count == 0)
        {
            return new SettlementResultDto
            {
                MatchedCount = 0,
                FailedCount = 0,
                TotalSettledAmount = 0,
                Messages = ["No unsettled IMS collection entries found in the given date range."]
            };
        }

        var maxBankDate = dateRange.DateTo.AddDays(tolerance);
        var bankStatements = await db.BankStatements
            .Where(b => b.TenantId == tenantId
                     && !b.IsSettled
                     && b.PostingDate != null
                     && b.PostingDate >= dateRange.DateFrom
                     && b.PostingDate <= maxBankDate)
            .ToListAsync(token);

        var matchedCount = 0;
        decimal totalSettled = 0;
        var messages = new List<string>();
        var tenantPrefix = await ResolveTenantPrefixAsync(tenantId, token);
        var maxReceiptSequence = await GetMaxImsReceiptSequenceAsync(tenantId, tenantPrefix, token);
        var normalizedMatches = new List<(RoznamchaEntry Source, BankStatement Bank, RoznamchaEntry Summary)>();

        await using var tx = await db.Database.BeginTransactionAsync(token);

        foreach (var entry in entries)
        {
            var amount = entry.UsdAmount ?? entry.Amount ?? 0;
            if (amount <= 0) continue;

            var matchedBank = FindFirstBankCreditMatch(bankStatements, entry.TransDate, amount, tolerance);

            if (matchedBank != null
                && matchedBank.Credit.GetValueOrDefault() > 0
                && matchedBank.Debit.GetValueOrDefault() <= 0)
            {
                matchedBank.IsSettled = true;
                matchedBank.ReferenceNumber = entry.Ref;
                matchedBank.StatusId = 1082; // Settled with Bank
                matchedBank.MatchedRoznamchaEntryId = entry.Id;
                matchedBank.UpdatedByUserId = current.UserId;
                matchedBank.UpdatedOnUtc = DateTime.UtcNow;

                entry.IsSettled = true;
                entry.EnterStatusId = 1081; // Settled with Bank
                entry.BankLtRef = matchedBank.BankRef ?? $"BANK-{matchedBank.Id}";
                entry.Reference = matchedBank.BankRef ?? $"BANK-{matchedBank.Id}";
                entry.ToAccountId = matchedBank.ChartAccountId;
                entry.UpdatedByUserId = current.UserId;
                entry.UpdatedOnUtc = DateTime.UtcNow;

                maxReceiptSequence++;
                var summary = NewBankSettlementSummary(
                    tenantId, $"{tenantPrefix}CR-{maxReceiptSequence}", entry, matchedBank, amount,
                    await ResolveManualSettleStatusIdAsync(
                        StatusSettled, ct, entry.FromAccountId, entry.ToAccountId, matchedBank.ChartAccountId));
                db.RoznamchaEntries.Add(summary);

                db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                {
                    TenantId = tenantId,
                    RoznamchaEntryId = entry.Id,
                    Action = "SettledImsWithBank",
                    Notes = $"Directly matched with Bank Statement #{matchedBank.Id} (Posting: {matchedBank.PostingDate:yyyy-MM-dd}, Amount: ${matchedBank.Credit:N2})",
                    ProcessedByUserId = current.UserId,
                    ProcessedOnUtc = DateTime.UtcNow
                });
                normalizedMatches.Add((entry, matchedBank, summary));

                matchedCount++;
                totalSettled += amount;
            }
        }

        await db.SaveChangesAsync(token);
        foreach (var match in normalizedMatches)
        {
            db.CopaySettlementLinks.Add(NewSettlementLink(
                tenantId, "IMS_TO_BANK", match.Source.Ref,
                match.Bank.BankRef ?? match.Bank.TransactionReferenceNumber ?? $"BANK-{match.Bank.Id}",
                sourceRoznamchaEntryId: match.Source.Id,
                targetRoznamchaEntryId: match.Summary.Id,
                targetBankStatementId: match.Bank.Id,
                statusId: StatusImsWithBank,
                isManual: false));
        }
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);

        messages.Add($"Direct bank settlement completed: {matchedCount} collection entries matched with bank statements totaling ${totalSettled:N2}.");
        return new SettlementResultDto
        {
            MatchedCount = matchedCount,
            FailedCount = entries.Count - matchedCount,
            TotalSettledAmount = totalSettled,
            Messages = messages
        };
        }, ct);
    }

    public Task<SettlementResultDto> SettleImsWithBillingAutoAsync(
        DateRangeDto dateRange, CancellationToken ct = default)
    {
        return ExecuteRetriableTransactionAsync(async token =>
    {
        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, token);
        var settings = await db.AccountsModuleSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId, token);
        var billingCategoryId = settings?.BillingCategoryId ?? LegacyBillingCategoryId;

        var entries = await db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId
                     && x.CategoryId == config.CategoryId
                     && x.IsShow
                     && !x.IsSettled
                     && x.RoznamchaTypeId == config.ReceiptTypeId
                     && x.TransModeId != 1
                     && (x.UsdAmount ?? 0) > 0
                     && x.TransDate >= dateRange.DateFrom
                     && x.TransDate <= dateRange.DateTo)
            .OrderBy(x => x.TransDate)
            .ToListAsync(token);

        if (entries.Count == 0)
        {
            return new SettlementResultDto
            {
                MatchedCount = 0,
                FailedCount = 0,
                TotalSettledAmount = 0,
                Messages = ["No unsettled receipt-type IMS collection entries found in the given date range."]
            };
        }

        var billingCandidates = await db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId
                     && x.CategoryId == billingCategoryId
                     && !x.IsSettled
                     && !x.IsMatchedCopay
                     && !x.IsDeleted)
            .ToListAsync(token);

        var matchedCount = 0;
        decimal totalSettled = 0;
        var messages = new List<string>();

        await using var tx = await db.Database.BeginTransactionAsync(token);

        foreach (var entry in entries)
        {
            var amount = entry.UsdAmount ?? 0m;
            if (amount <= 0) continue;

            RoznamchaEntry? billingMatch = billingCandidates.FirstOrDefault(b =>
                !b.IsMatchedCopay
                && !b.IsSettled
                && (b.UsdAmount ?? 0m) == amount
                && b.TransDate == entry.TransDate);

            if (billingMatch == null)
            {
                for (var dayOffset = 1; dayOffset <= BillingMatchBackwardDays; dayOffset++)
                {
                    var billingDate = entry.TransDate.AddDays(-dayOffset);
                    billingMatch = billingCandidates.FirstOrDefault(b =>
                        !b.IsMatchedCopay
                        && !b.IsSettled
                        && (b.UsdAmount ?? 0m) == amount
                        && b.TransDate == billingDate);
                    if (billingMatch != null) break;
                }
            }

            if (billingMatch == null) continue;

            billingMatch.IsMatchedCopay = true;
            billingMatch.UpdatedByUserId = current.UserId;
            billingMatch.UpdatedOnUtc = DateTime.UtcNow;

            entry.IsSettled = true;
            entry.EnterStatusId = StatusWithBilling;
            entry.BankLtRef = billingMatch.Ref;
            entry.Reference = billingMatch.Ref;
            entry.ToAccountId = billingMatch.ToAccountId ?? billingMatch.FromAccountId;
            entry.UpdatedByUserId = current.UserId;
            entry.UpdatedOnUtc = DateTime.UtcNow;

            db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
            {
                TenantId = tenantId,
                RoznamchaEntryId = entry.Id,
                Action = "SettledImsWithBilling",
                Notes = $"Auto-matched with Billing Roznamcha {billingMatch.Ref}",
                StatusId = StatusWithBilling,
                ProcessedByUserId = current.UserId,
                ProcessedOnUtc = DateTime.UtcNow
            });
            db.CopaySettlementLinks.Add(NewSettlementLink(
                tenantId, "IMS_TO_BILLING", entry.Ref, billingMatch.Ref,
                sourceRoznamchaEntryId: entry.Id, targetRoznamchaEntryId: billingMatch.Id,
                statusId: StatusWithBilling, isManual: false));

            matchedCount++;
            totalSettled += amount;
        }

        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);

        messages.Add($"Billing Roznamcha settlement completed: {matchedCount} collection entries matched totaling ${totalSettled:N2}.");
        return new SettlementResultDto
        {
            MatchedCount = matchedCount,
            FailedCount = entries.Count - matchedCount,
            TotalSettledAmount = totalSettled,
            Messages = messages
        };
        }, ct);
    }

    // ── Manual Reconciliation & Un-settle ───────────────────────────────────────

    public async Task<SettlementResultDto> SettleImsManualAsync(
        ManualSettleRequestDto request, CancellationToken ct = default)
    {
        if (request.EntryIds == null || request.EntryIds.Count == 0)
            throw new InvalidOperationException("Please select at least one collection row to settle.");
        if (string.IsNullOrWhiteSpace(request.TargetType))
            throw new InvalidOperationException("Link target type is required.");
        request.TargetRef = CleanReference(request.TargetRef);
        if (string.IsNullOrWhiteSpace(request.TargetRef))
            throw new InvalidOperationException("Target reference is required.");

        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, ct);
        var entries = await db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId
                     && request.EntryIds.Contains(x.Id)
                     && x.CategoryId == config.CategoryId
                     && x.IsShow
                     && !x.IsDeleted)
            .ToListAsync(ct);

        var requestedCount = request.EntryIds.Distinct().Count();
        if (entries.Count != requestedCount)
            throw new InvalidOperationException("One or more selected collection entries are unavailable for this tenant or are not IMS Copay rows.");

        var calAmount = entries.Sum(e => e.UsdAmount ?? e.Amount ?? 0);
        var tenantPrefix = await ResolveTenantPrefixAsync(tenantId, ct);
        var targetType = request.TargetType.Trim().ToUpperInvariant();
        if (targetType is not ("BANK" or "COPAY_EXCEL" or "BILLING" or "MACHINE" or "MERCHANT"))
            throw new InvalidOperationException("Target type must be BANK, COPAY_EXCEL, BILLING, or MACHINE.");

        var now = DateTime.UtcNow;

        return await ExecuteRetriableTransactionAsync(async token =>
        {
        RoznamchaEntry? bankSummary = null;
        await using var tx = await db.Database.BeginTransactionAsync(token);

        if (targetType == "BANK")
        {
            var bankTarget = await ResolveBankStatementTargetAsync(tenantId, request.TargetRef!, token);
            var bankLtRef = ResolveBankStatementLtRef(bankTarget);
            await ClearPriorImsManualBankLinksAsync(tenantId, bankLtRef, bankTarget, token);

        foreach (var entry in entries)
        {
                ApplyImsManualLinkToEntry(entry, bankLtRef, StatusImsWithBank, request.Remarks, now);
                entry.ToAccountId = bankTarget.ChartAccountId;
                AddImsManualProcessLog(tenantId, entry, bankLtRef, StatusImsWithBank, request.Remarks, now);
                db.CopaySettlementLinks.Add(NewSettlementLink(
                    tenantId, "IMS_TO_BANK", entry.Ref, bankLtRef,
                    sourceRoznamchaEntryId: entry.Id, targetBankStatementId: bankTarget.Id,
                    statusId: StatusImsWithBank, isManual: true, remarks: request.Remarks));
            }

                bankTarget.IsSettled = true;
                bankTarget.IsManual = true;
                bankTarget.StatusId = StatusTargetSettled;
                bankTarget.ReferenceNumber = AppendReferences(bankTarget.ReferenceNumber, entries.Select(x => x.Ref));
                bankTarget.UpdatedByUserId = current.UserId;
            bankTarget.UpdatedOnUtc = now;

            var maxReceiptSequence = await GetMaxImsReceiptSequenceAsync(tenantId, tenantPrefix, token);
            maxReceiptSequence++;
            var anchor = entries[0];
            bankSummary = NewBankSettlementSummary(
                tenantId, $"{tenantPrefix}CR-{maxReceiptSequence}", anchor, bankTarget, calAmount,
                await ResolveManualSettleStatusIdAsync(
                    StatusSettled, token, anchor.FromAccountId, anchor.ToAccountId, bankTarget.ChartAccountId));
            bankSummary.UsdAmount = calAmount;
            bankSummary.Remarks = request.Remarks;
            bankSummary.IsManual = true;
            await db.RoznamchaEntries.AddAsync(bankSummary, token);
            await db.SaveChangesAsync(token);

            db.CopaySettlementLinks.Add(NewSettlementLink(
                tenantId, "IMS_TO_BANK", anchor.Ref ?? bankLtRef, bankLtRef,
                sourceRoznamchaEntryId: anchor.Id, targetRoznamchaEntryId: bankSummary.Id,
                targetBankStatementId: bankTarget.Id,
                statusId: StatusSettled, isManual: true, remarks: request.Remarks));
        }
        else if (targetType == "COPAY_EXCEL")
        {
            _ = await db.RoznamchaEntries
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.Ref == request.TargetRef, token)
                ?? throw new InvalidOperationException("The target Copay Excel entry was not found for this tenant.");

            foreach (var entry in entries)
            {
                ApplyImsManualLinkToEntry(entry, request.TargetRef!, StatusWithCopayExcel, request.Remarks, now);
                AddImsManualProcessLog(tenantId, entry, request.TargetRef!, StatusWithCopayExcel, request.Remarks, now);
                db.CopaySettlementLinks.Add(NewSettlementLink(
                    tenantId, "IMS_TO_COPAY_EXCEL", entry.Ref, request.TargetRef,
                    sourceRoznamchaEntryId: entry.Id, statusId: StatusWithCopayExcel,
                    isManual: true, remarks: request.Remarks));
            }
        }
        else if (targetType is "MACHINE" or "MERCHANT")
        {
            var statementTarget = await db.CopayStatements
                .FirstOrDefaultAsync(s => s.TenantId == tenantId && s.Ref == request.TargetRef, token)
                ?? throw new InvalidOperationException("The target merchant statement was not found for this tenant.");

            statementTarget.IsSettled = false;
            statementTarget.CopayRef = null;
            statementTarget.StatusId = StatusOpen;
            statementTarget.IsManual = false;
            statementTarget.UpdatedByUserId = current.UserId;
            statementTarget.UpdatedOnUtc = now;
            await db.SaveChangesAsync(token);

            foreach (var entry in entries)
            {
                entry.IsSettled = false;
                entry.EnterStatusId = StatusOpen;
                entry.IsManual = false;
                entry.BankLtRef = null;
            }
            await db.SaveChangesAsync(token);

            foreach (var entry in entries)
            {
                ApplyImsManualLinkToEntry(entry, request.TargetRef!, StatusWithMachine, request.Remarks, now);
                statementTarget.CopayRef = AppendReferences(statementTarget.CopayRef, new[] { entry.Ref });
                AddImsManualProcessLog(tenantId, entry, request.TargetRef!, StatusWithMachine, request.Remarks, now);
                db.CopaySettlementLinks.Add(NewSettlementLink(
                    tenantId, "IMS_TO_MERCHANT", entry.Ref, request.TargetRef,
                    sourceRoznamchaEntryId: entry.Id, targetCopayStatementId: statementTarget.Id,
                    statusId: StatusWithMachine, isManual: true, remarks: request.Remarks));
            }

            statementTarget.IsSettled = true;
            statementTarget.IsManual = true;
            statementTarget.StatusId = await ResolveManualSettleStatusIdAsync(
                StatusTargetSettled, token, statementTarget.AcctId);
            statementTarget.UpdatedByUserId = current.UserId;
            statementTarget.UpdatedOnUtc = now;
        }
        else // BILLING
        {
            var billingTarget = await db.RoznamchaEntries
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.Ref == request.TargetRef, token)
                ?? throw new InvalidOperationException("The target Billing Roznamcha entry was not found for this tenant.");

            billingTarget.IsSettled = false;
            billingTarget.IsManual = false;
            billingTarget.IsClosed = false;
            billingTarget.BankLtRef = null;
            billingTarget.EnterStatusId = StatusOpen;
            billingTarget.UpdatedByUserId = current.UserId;
            billingTarget.UpdatedOnUtc = now;
            await db.SaveChangesAsync(token);

            var billingClosed = false;
            foreach (var entry in entries)
            {
                if (entry.EnterStatusId is StatusImsWithBank or StatusWithMachine)
                {
                    billingClosed = true;
                    billingTarget.BankLtRef = AppendReferences(billingTarget.BankLtRef, new[] { entry.Ref });
                }

                AddImsManualProcessLog(tenantId, entry, request.TargetRef!, entry.EnterStatusId ?? StatusOpen, request.Remarks, now);
                db.CopaySettlementLinks.Add(NewSettlementLink(
                    tenantId, "IMS_TO_BILLING", entry.Ref, request.TargetRef,
                    sourceRoznamchaEntryId: entry.Id, targetRoznamchaEntryId: billingTarget.Id,
                    statusId: entry.EnterStatusId, isManual: true, remarks: request.Remarks));
            }

            if (billingClosed)
            {
                billingTarget.IsSettled = true;
                billingTarget.IsManual = true;
                billingTarget.IsClosed = true;
                billingTarget.EnterStatusId = await ResolveManualSettleStatusIdAsync(
                    StatusTargetSettled, token, billingTarget.FromAccountId, billingTarget.ToAccountId);
                billingTarget.UpdatedByUserId = current.UserId;
                billingTarget.UpdatedOnUtc = now;
            }
        }

        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);

        var linkLabel = bankSummary?.Ref ?? request.TargetRef;
        return new SettlementResultDto
        {
            MatchedCount = entries.Count,
            FailedCount = 0,
            TotalSettledAmount = calAmount,
            Messages = [$"Successfully linked {entries.Count} IMS receipt row(s) to {linkLabel} totaling ${calAmount:N2}."]
        };
        }, ct);
    }

    public async Task<SettlementResultDto> SettleMerchantStatementsManualAsync(
        ManualSettleRequestDto request, CancellationToken ct = default)
    {
        if (request.EntryIds == null || request.EntryIds.Count == 0)
            throw new InvalidOperationException("Please select at least one merchant statement row.");
        if (string.IsNullOrWhiteSpace(request.TargetType) || string.IsNullOrWhiteSpace(request.TargetRef))
            throw new InvalidOperationException("Target type and target reference are required.");

        var tenantId = current.TenantId;
        var entries = await db.CopayStatements
            .Where(x => x.TenantId == tenantId && request.EntryIds.Contains(x.Id))
            .ToListAsync(ct);
        if (entries.Count != request.EntryIds.Distinct().Count())
            throw new InvalidOperationException("One or more selected merchant statement rows are unavailable for this tenant.");

        var targetType = request.TargetType.Trim().ToUpperInvariant();
        var targetRef = request.TargetRef.Trim();
        var now = DateTime.UtcNow;
        BankStatement? bankTarget = null;
        CopayStatement? statementTarget = null;
        RoznamchaEntry? rozTarget = null;

        string? linkedTargetDisplayRef = targetRef;

        if (targetType == "BANK")
        {
            bankTarget = await db.BankStatements.FirstOrDefaultAsync(x => x.TenantId == tenantId &&
                (x.BankRef == targetRef || x.ReferenceNumber == targetRef || x.TransactionReferenceNumber == targetRef || x.Id.ToString() == targetRef), ct)
                ?? throw new InvalidOperationException("The selected bank statement was not found for this tenant.");
            linkedTargetDisplayRef = ResolveBankStatementLtRef(bankTarget);
        }
        else if (targetType is "MACHINE" or "MERCHANT")
        {
            statementTarget = await db.CopayStatements.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Ref == targetRef, ct)
                ?? throw new InvalidOperationException("The target merchant statement was not found for this tenant.");
            if (entries.Any(x => x.Id == statementTarget.Id))
                throw new InvalidOperationException("The target merchant statement cannot also be a selected source row.");

            statementTarget.IsSettled = false;
            statementTarget.CopayRef = null;
            statementTarget.StatusId = StatusOpen;
            statementTarget.IsManual = false;
        }
        else if (targetType == "BILLING")
        {
            rozTarget = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.Ref == targetRef, ct)
                ?? throw new InvalidOperationException("The target Billing Roznamcha entry was not found for this tenant.");

            rozTarget.BankLtRef = null;
            rozTarget.IsSettled = false;
            rozTarget.EnterStatusId = StatusOpen;
            rozTarget.IsManual = false;
            rozTarget.IsClosed = false;
        }
        else if (targetType != "COPAY_EXCEL")
        {
            throw new InvalidOperationException("Target type must be BANK, COPAY_EXCEL, BILLING, or MACHINE.");
        }

        return await ExecuteRetriableTransactionAsync(async token =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
        var sourceStatus = targetType switch
        {
            "BANK" => StatusImsWithBank,
            "COPAY_EXCEL" => StatusWithCopayExcel,
            _ => StatusWithBilling
        };
        foreach (var entry in entries)
        {
                entry.CopayRef = linkedTargetDisplayRef;
            entry.IsSettled = true;
            entry.IsManual = true;
            entry.StatusId = await ResolveManualSettleStatusIdAsync(sourceStatus, token, entry.AcctId);
            entry.UpdatedByUserId = current.UserId;
            entry.UpdatedOnUtc = now;
            db.CopaySettlementLinks.Add(NewSettlementLink(
                    tenantId, $"STATEMENT_TO_{targetType}", entry.Ref, linkedTargetDisplayRef,
                sourceCopayStatementId: entry.Id,
                targetRoznamchaEntryId: rozTarget?.Id,
                targetCopayStatementId: statementTarget?.Id,
                targetBankStatementId: bankTarget?.Id,
                statusId: sourceStatus, isManual: true, remarks: request.Remarks));
        }

        if (bankTarget != null)
        {
            bankTarget.IsSettled = true;
                bankTarget.IsMatched = true;
            bankTarget.IsManual = true;
            bankTarget.StatusId = StatusTargetSettled;
                StoreBankAcctRef(bankTarget, AppendReferences(bankTarget.Remarks ?? bankTarget.AccountNumber, entries.Select(x => x.Ref)));
            bankTarget.UpdatedByUserId = current.UserId;
            bankTarget.UpdatedOnUtc = now;
        }
        if (statementTarget != null)
        {
            statementTarget.CopayRef = AppendReferences(statementTarget.CopayRef, entries.Select(x => x.Ref));
            statementTarget.IsSettled = true;
            statementTarget.IsManual = true;
            statementTarget.StatusId = await ResolveManualSettleStatusIdAsync(
                StatusTargetSettled, token, statementTarget.AcctId);
            statementTarget.UpdatedByUserId = current.UserId;
            statementTarget.UpdatedOnUtc = now;
        }
        if (rozTarget != null)
        {
            rozTarget.BankLtRef = AppendReferences(rozTarget.BankLtRef, entries.Select(x => x.Ref));
            rozTarget.IsSettled = true;
            rozTarget.IsManual = true;
            rozTarget.IsClosed = true;
            rozTarget.EnterStatusId = StatusWithMachine;
            rozTarget.UpdatedByUserId = current.UserId;
            rozTarget.UpdatedOnUtc = now;
        }

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
        return new SettlementResultDto
        {
            MatchedCount = entries.Count,
            TotalSettledAmount = entries.Sum(x => Math.Abs(x.TransactionAmount ?? 0)),
                Messages = [$"{entries.Count} merchant statement row(s) linked to {targetType} {linkedTargetDisplayRef}."]
            };
        }, ct);
    }

    public async Task<bool> UnsettleMerchantStatementsManualAsync(ManualSettleRequestDto request, CancellationToken ct = default)
    {
        if (request.EntryIds is not { Count: > 0 })
            return false;

        var tenantId = current.TenantId;
        var targetType = request.TargetType?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(targetType))
            return false;

        var entries = await db.CopayStatements
            .Where(x => x.TenantId == tenantId && request.EntryIds.Contains(x.Id))
            .ToListAsync(ct);
        if (entries.Count == 0)
            return false;

        var linkedRefs = entries
            .Select(x => x.CopayRef)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return await ExecuteRetriableTransactionAsync(async token =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var now = DateTime.UtcNow;
            foreach (var statementId in entries.Select(x => x.Id))
                await DeactivateSettlementLinksAsync(tenantId, null, statementId, request.Remarks, token);

            if (targetType == "BANK" && linkedRefs.Count > 0)
            {
                var banks = await db.BankStatements
                    .Where(b => b.TenantId == tenantId &&
                        (linkedRefs.Contains(b.ReferenceNumber!) || linkedRefs.Contains(b.BankRef!) ||
                         linkedRefs.Contains(b.TransactionReferenceNumber!)))
                    .ToListAsync(token);
                foreach (var bank in banks)
                {
                    bank.IsSettled = false;
                    bank.IsMatched = false;
                    bank.IsManual = false;
                    bank.MatchedRoznamchaEntryId = null;
                    bank.StatusId = StatusOpen;
                    bank.Remarks = null;
                    bank.AccountNumber = null;
                    bank.UpdatedByUserId = current.UserId;
                    bank.UpdatedOnUtc = now;
                }
            }
            else if (targetType is "MACHINE" or "MERCHANT" && linkedRefs.Count > 0)
            {
                var hubs = await db.CopayStatements
                    .Where(s => s.TenantId == tenantId && linkedRefs.Contains(s.Ref!))
                    .ToListAsync(token);
                foreach (var hub in hubs)
                {
                    hub.IsSettled = false;
                    hub.IsManual = false;
                    hub.CopayRef = null;
                    hub.StatusId = StatusOpen;
                    hub.UpdatedByUserId = current.UserId;
                    hub.UpdatedOnUtc = now;
                }
            }
            else if (targetType == "BILLING" && linkedRefs.Count > 0)
            {
                var billingRows = await db.RoznamchaEntries
                    .Where(r => r.TenantId == tenantId && !r.IsDeleted && linkedRefs.Contains(r.Ref!))
                    .ToListAsync(token);
                foreach (var billing in billingRows)
                {
                    billing.BankLtRef = null;
                    billing.IsSettled = false;
                    billing.EnterStatusId = StatusOpen;
                    billing.IsManual = false;
                    billing.IsClosed = false;
                    billing.UpdatedByUserId = current.UserId;
                    billing.UpdatedOnUtc = now;
                }
            }

            foreach (var entry in entries)
            {
                entry.IsSettled = false;
                entry.IsManual = false;
                entry.CopayRef = null;
                entry.StatusId = StatusOpen;
                entry.UpdatedByUserId = current.UserId;
                entry.UpdatedOnUtc = now;
            }

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return true;
        }, ct);
    }

    public async Task<bool> UnsettleCopayReceiptAsync(long roznamchaEntryId, CancellationToken ct = default)
    {
        var tenantId = current.TenantId;
        var data = await db.RoznamchaEntries
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == roznamchaEntryId, ct);
        if (data is null)
            return false;

        if (data.EnterStatusId != StatusSettled || data.IsSettled != true)
            return true;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await ClearLinkedBankStatementsForCopayRozAsync(data, tenantId, ct);

        var machineStatements = await db.CopayStatements
            .Where(s => s.TenantId == tenantId && s.CopayRef == data.Ref)
            .ToListAsync(ct);
        foreach (var stmt in machineStatements)
        {
            stmt.IsSettled = false;
            stmt.CopayRef = null;
            stmt.StatusId = StatusOpen;
            stmt.UpdatedByUserId = current.UserId;
            stmt.UpdatedOnUtc = DateTime.UtcNow;
        }

        data.EnterStatusId = StatusOpen;
        data.IsSettled = false;
        data.IsApproved = true;
        data.BankLtRef = null;
        data.UpdatedByUserId = current.UserId;
        data.UpdatedOnUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<bool> UnsettleImsManualAsync(ManualSettleRequestDto request, CancellationToken ct = default)
    {
        if (request.EntryIds is not { Count: > 0 })
            return Task.FromResult(false);

        var tenantId = current.TenantId;
        var targetType = request.TargetType?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(targetType))
            return Task.FromResult(false);

        return ExecuteRetriableTransactionAsync(async token =>
        {
        var entries = await db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId && request.EntryIds.Contains(x.Id) && !x.IsDeleted)
            .ToListAsync(token);
        if (entries.Count == 0)
            return false;

        await using var tx = await db.Database.BeginTransactionAsync(token);
        var now = DateTime.UtcNow;

        foreach (var entry in entries)
        {
            var linkRef = entry.BankLtRef;
            if (!string.IsNullOrEmpty(linkRef))
            {
                if (targetType == "BANK")
                {
                    await ClearLinkedBankStatementsForCopayRozAsync(entry, tenantId, token);
                }
                else if (targetType == "COPAY_EXCEL")
                {
                    var roz = await db.RoznamchaEntries
                        .FirstOrDefaultAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.Ref == linkRef, token);
                    if (roz != null)
                    {
                        roz.IsSettled = false;
                        roz.IsManual = false;
                        roz.BankLtRef = null;
                        roz.EnterStatusId = StatusOpen;
                        roz.UpdatedByUserId = current.UserId;
                        roz.UpdatedOnUtc = now;
                    }
                }
                else if (targetType is "MACHINE" or "MERCHANT")
                {
                    var stmt = await db.CopayStatements
                        .FirstOrDefaultAsync(s => s.TenantId == tenantId && s.Ref == linkRef, token);
                    if (stmt != null)
                    {
                        stmt.IsSettled = false;
                        stmt.IsManual = false;
                        stmt.CopayRef = null;
                        stmt.StatusId = StatusOpen;
                        stmt.UpdatedByUserId = current.UserId;
                        stmt.UpdatedOnUtc = now;
                    }
                }
            }

            entry.IsSettled = false;
            entry.EnterStatusId = StatusOpen;
            entry.IsManual = false;
            entry.BankLtRef = null;
            entry.Reference = null;
            entry.UpdatedByUserId = current.UserId;
            entry.UpdatedOnUtc = now;
        }

        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return true;
        }, ct);
    }

    public async Task<bool> UnsettleEntryAsync(UnsettleRequestDto request, CancellationToken ct = default)
    {
        var tenantId = current.TenantId;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var hasNormalizedLinks = await DeactivateSettlementLinksAsync(
            tenantId, request.RoznamchaEntryId, request.StatementId, request.Remarks, ct);

        if (request.RoznamchaEntryId.HasValue)
        {
            var entry = await db.RoznamchaEntries
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == request.RoznamchaEntryId.Value, ct);

            if (entry != null)
            {
                // 1. If this was a summary batch (isSHow == false), rollback all child items linked to it
                if (!hasNormalizedLinks && !entry.IsShow && !string.IsNullOrEmpty(entry.Ref))
                {
                    var childEntries = await db.RoznamchaEntries
                        .Where(x => x.TenantId == tenantId && x.Reference == entry.Ref)
                        .ToListAsync(ct);

                    foreach (var child in childEntries)
                    {
                        child.IsSettled = false;
                        child.EnterStatusId = StatusOpen;
                        child.Reference = null;
                        child.UpdatedByUserId = current.UserId;
                        child.UpdatedOnUtc = DateTime.UtcNow;

                        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                        {
                            TenantId = tenantId,
                            RoznamchaEntryId = child.Id,
                            Action = "Unsettled",
                            Notes = $"Unsettled because batch {entry.Ref} was un-settled. {request.Remarks}".Trim(),
                            ProcessedByUserId = current.UserId,
                            ProcessedOnUtc = DateTime.UtcNow
                        });
                    }
                }

                // 2. Clear any linked CopayStatement
                if (!hasNormalizedLinks && (!string.IsNullOrEmpty(entry.Reference) || !string.IsNullOrEmpty(entry.Ref)))
                {
                    var statements = await db.CopayStatements
                        .Where(s => s.TenantId == tenantId &&
                                    (s.Ref == entry.Reference || s.CopayRef == entry.Ref || s.MatchedRoznamchaEntryId == entry.Id))
                        .ToListAsync(ct);

                    foreach (var stmt in statements)
                    {
                        stmt.IsSettled = false;
                        stmt.CopayRef = null;
                        stmt.StatusId = StatusOpen;
                        stmt.MatchedRoznamchaEntryId = null;
                        stmt.UpdatedByUserId = current.UserId;
                        stmt.UpdatedOnUtc = DateTime.UtcNow;
                    }
                }

                // 3. Clear any linked BankStatement
                if (!hasNormalizedLinks)
                    await ClearLinkedBankStatementsForCopayRozAsync(entry, tenantId, ct);

                // 4. Reset entry itself
                entry.IsSettled = false;
                entry.EnterStatusId = StatusOpen;
                entry.BankLtRef = null;
                entry.Reference = null;
                entry.IsManual = false;
                entry.IsClosed = false;
                entry.UpdatedByUserId = current.UserId;
                entry.UpdatedOnUtc = DateTime.UtcNow;

                db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                {
                    TenantId = tenantId,
                    RoznamchaEntryId = entry.Id,
                    Action = "Unsettled",
                    Notes = $"Entry un-settled. {request.Remarks}".Trim(),
                    ProcessedByUserId = current.UserId,
                    ProcessedOnUtc = DateTime.UtcNow
                });
            }
        }

        if (request.StatementId.HasValue)
        {
            var statement = await db.CopayStatements
                .FirstOrDefaultAsync(s => s.TenantId == tenantId && s.Id == request.StatementId.Value, ct);

            if (statement != null)
            {
                // Revert linked roznamcha entry if present
                if (!hasNormalizedLinks && (!string.IsNullOrEmpty(statement.CopayRef) || statement.MatchedRoznamchaEntryId.HasValue))
                {
                    var linkedEntries = await db.RoznamchaEntries
                        .Where(x => x.TenantId == tenantId &&
                                    (x.Ref == statement.CopayRef || x.Id == statement.MatchedRoznamchaEntryId))
                        .ToListAsync(ct);

                    foreach (var le in linkedEntries)
                    {
                        le.IsSettled = false;
                        le.EnterStatusId = StatusOpen;
                        le.Reference = null;
                        le.UpdatedByUserId = current.UserId;
                        le.UpdatedOnUtc = DateTime.UtcNow;
                    }
                }

                statement.IsSettled = false;
                statement.CopayRef = null;
                statement.StatusId = StatusOpen;
                statement.IsManual = false;
                statement.MatchedRoznamchaEntryId = null;
                statement.UpdatedByUserId = current.UserId;
                statement.UpdatedOnUtc = DateTime.UtcNow;
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // ── Lookups & Dropdowns for React UI ───────────────────────────────────────

    public async Task<bool> UpdateImsBankRefAsync(long entryId, string? bankLtRef, CancellationToken ct = default)
    {
        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, ct);
        var entry = await db.RoznamchaEntries.FirstOrDefaultAsync(x =>
            x.TenantId == tenantId
            && x.Id == entryId
            && x.CategoryId == config.CategoryId
            && x.IsShow
            && !x.IsDeleted, ct);
        if (entry == null) return false;

        var cleaned = CleanReference(bankLtRef);
        entry.BankLtRef = cleaned;
        entry.IsManual = true;
        entry.UpdatedByUserId = current.UserId;
        entry.UpdatedOnUtc = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(cleaned) && cleaned.Contains("SA-ST-", StringComparison.OrdinalIgnoreCase))
        {
            var bank = await db.BankStatements.FirstOrDefaultAsync(x =>
                x.TenantId == tenantId && (x.ReferenceNumber == cleaned || x.BankRef == cleaned), ct);
            if (bank != null)
            {
                if (!bank.IsSettled)
                {
                    StoreBankAcctRef(bank, entry.Ref);
                    bank.IsSettled = true;
                    bank.IsManual = true;
                    bank.StatusId = StatusTargetSettled;
                    bank.MatchedRoznamchaEntryId = entry.Id;
                    bank.UpdatedByUserId = current.UserId;
                    bank.UpdatedOnUtc = DateTime.UtcNow;
                }

                entry.IsSettled = true;
                entry.EnterStatusId = StatusImsWithBank;
            }
        }
        else if (!string.IsNullOrWhiteSpace(cleaned) && cleaned.Contains("SA-CO-", StringComparison.OrdinalIgnoreCase))
        {
            var machine = await db.CopayStatements.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Ref == cleaned, ct);
            if (machine != null)
            {
                if (!machine.IsSettled)
                {
                    machine.IsSettled = true;
                    machine.CopayRef = entry.Ref;
                    machine.IsManual = true;
                    machine.StatusId = await ResolveManualSettleStatusIdAsync(
                        StatusTargetSettled, ct, machine.AcctId, entry.FromAccountId, entry.ToAccountId);
                    machine.MatchedRoznamchaEntryId = entry.Id;
                    machine.UpdatedByUserId = current.UserId;
                    machine.UpdatedOnUtc = DateTime.UtcNow;
                }

                entry.IsSettled = true;
                entry.EnterStatusId = StatusWithMachine;
            }
        }

        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = tenantId,
            RoznamchaEntryId = entry.Id,
            Action = "UpdatedImsBankRef",
            Notes = string.IsNullOrWhiteSpace(cleaned) ? "Bank ref cleared." : $"Bank ref set to {cleaned}.",
            StatusId = entry.EnterStatusId,
            ProcessedByUserId = current.UserId,
            ProcessedOnUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<CopayLookupsDto> GetLookupsAsync(CancellationToken ct = default)
    {
        var tenantId = current.TenantId;
        var config = await ResolveConfigAsync(tenantId, ct);
        // Legacy CopayStatment upload: Acct dropdown was only tblAccounts.Id == 3608 (merchant statement account).
        var accounts = config.MerchantAccountId is int merchantAccountId
            ? await db.AccountsChartAccounts.AsNoTracking()
                .Where(a => a.TenantId == tenantId && a.IsActive && a.Id == merchantAccountId)
            .Select(a => new LookupItemDto
            {
                Id = a.Id,
                    DisplayText = (a.AccountNumber ?? string.Empty) + " (" + a.AccountName + ")"
            })
                .ToListAsync(ct)
            : [];

        var rawStatuses = await db.AccountsEntryStatuses.AsNoTracking()
            .Where(x => x.IsActive && (x.TenantId == null || x.TenantId == tenantId))
            .ToListAsync(ct);
        var statuses = rawStatuses
            .GroupBy(x => x.Id)
            .Select(x => x.OrderByDescending(s => s.TenantId == tenantId).First())
            .OrderBy(x => x.Name)
            .Select(x => new LookupItemDto { Id = x.Id, DisplayText = x.Name })
            .ToList();

        var modes = await db.AccountsTransModes.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new LookupItemDto { Id = x.Id, DisplayText = x.Name })
            .ToListAsync(ct);

        var copayAccounts = await db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive && x.CategoryId == config.CategoryId)
            .OrderBy(x => x.AccountName)
            .Select(x => new LookupItemDto
            {
                Id = x.Id,
                DisplayText = x.AccountNumber + " (" + x.AccountName + ")"
            })
            .ToListAsync(ct);
        var categoryName = await db.AccountsCategories.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == config.CategoryId)
            .Select(x => x.Name)
            .FirstOrDefaultAsync(ct) ?? "Copay";
        var holdingAccountName = await db.AccountsChartAccounts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == config.HoldingAccountId)
            .Select(x => x.AccountNumber + " (" + x.AccountName + ")")
            .FirstOrDefaultAsync(ct) ?? string.Empty;
        var currencyCode = await db.AccountsCurrencies.AsNoTracking()
            .Where(x => x.Id == config.CurrencyId)
            .Select(x => x.Code)
            .FirstOrDefaultAsync(ct) ?? "USD";

        var currentYear = DateTime.UtcNow.Year;
        var years = Enumerable.Range(currentYear - 4, 6).OrderByDescending(y => y).ToList();

        return new CopayLookupsDto
        {
            Accounts = accounts,
            CopayAccounts = copayAccounts,
            Statuses = statuses,
            TransactionModes = modes,
            AvailableYears = years,
            CopayCategoryId = config.CategoryId,
            CopayCategoryName = categoryName,
            HoldingAccountId = config.HoldingAccountId,
            HoldingAccountName = holdingAccountName,
            CurrencyId = config.CurrencyId,
            CurrencyCode = currencyCode,
            DefaultStatusId = StatusOpen
        };
    }

    // ── Helper Utilities ───────────────────────────────────────────────────────

    private async Task<T> ExecuteRetriableTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            try
            {
                return await work(ct);
            }
            catch
            {
                db.ChangeTracker.Clear();
                throw;
            }
        });
    }

    private async Task<bool> DeactivateSettlementLinksAsync(
        int tenantId, long? sourceRoznamchaId, long? sourceStatementId, string? remarks, CancellationToken ct)
    {
        var links = await db.CopaySettlementLinks
            .Where(x => x.TenantId == tenantId && x.IsActive &&
                ((sourceRoznamchaId.HasValue && x.SourceRoznamchaEntryId == sourceRoznamchaId) ||
                 (sourceStatementId.HasValue && x.SourceCopayStatementId == sourceStatementId)))
            .ToListAsync(ct);
        if (links.Count == 0) return false;

        var now = DateTime.UtcNow;
        foreach (var link in links)
        {
            link.IsActive = false;
            link.VoidedByUserId = current.UserId;
            link.VoidedOnUtc = now;
            if (!string.IsNullOrWhiteSpace(remarks))
                link.Remarks = $"{link.Remarks} {remarks}".Trim();
        }

        var linkIds = links.Select(x => x.Id).ToList();
        foreach (var targetId in links.Where(x => x.TargetBankStatementId.HasValue).Select(x => x.TargetBankStatementId!.Value).Distinct())
        {
            var stillLinked = await db.CopaySettlementLinks.AnyAsync(x => x.TenantId == tenantId && x.IsActive &&
                x.TargetBankStatementId == targetId && !linkIds.Contains(x.Id), ct);
            if (!stillLinked)
            {
                var target = await db.BankStatements.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == targetId, ct);
                if (target != null)
                {
                    target.IsSettled = false;
                    target.IsMatched = false;
                    target.IsManual = false;
                    target.StatusId = StatusOpen;
                    target.Remarks = null;
                    target.MatchedRoznamchaEntryId = null;
                    target.UpdatedByUserId = current.UserId;
                    target.UpdatedOnUtc = now;
                }
            }
        }
        foreach (var targetId in links.Where(x => x.TargetCopayStatementId.HasValue).Select(x => x.TargetCopayStatementId!.Value).Distinct())
        {
            var stillLinked = await db.CopaySettlementLinks.AnyAsync(x => x.TenantId == tenantId && x.IsActive &&
                x.TargetCopayStatementId == targetId && !linkIds.Contains(x.Id), ct);
            if (!stillLinked)
            {
                var target = await db.CopayStatements.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == targetId, ct);
                if (target != null)
                {
                    target.IsSettled = false; target.IsManual = false; target.StatusId = StatusOpen;
                    target.CopayRef = null; target.MatchedRoznamchaEntryId = null;
                    target.UpdatedByUserId = current.UserId; target.UpdatedOnUtc = now;
                }
            }
        }
        foreach (var targetId in links.Where(x => x.TargetRoznamchaEntryId.HasValue).Select(x => x.TargetRoznamchaEntryId!.Value).Distinct())
        {
            var stillLinked = await db.CopaySettlementLinks.AnyAsync(x => x.TenantId == tenantId && x.IsActive &&
                x.TargetRoznamchaEntryId == targetId && !linkIds.Contains(x.Id), ct);
            if (!stillLinked && targetId != sourceRoznamchaId)
            {
                var target = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == targetId, ct);
                if (target != null)
                {
                    target.IsSettled = false; target.IsManual = false; target.IsClosed = false;
                    target.EnterStatusId = target.IsShow ? StatusOpen : StatusDeleted;
                    target.IsDeleted = !target.IsShow;
                    target.BankLtRef = null; target.Reference = null;
                    target.UpdatedByUserId = current.UserId; target.UpdatedOnUtc = now;
                }
            }
        }
        return true;
    }

    private CopaySettlementLink NewSettlementLink(
        int tenantId,
        string linkType,
        string? sourceReference,
        string? targetReference,
        long? sourceRoznamchaEntryId = null,
        long? sourceCopayStatementId = null,
        long? targetRoznamchaEntryId = null,
        long? targetCopayStatementId = null,
        long? targetBankStatementId = null,
        int? statusId = null,
        bool isManual = false,
        string? remarks = null) => new()
    {
        TenantId = tenantId,
        LinkType = linkType,
        SourceReference = sourceReference,
        TargetReference = targetReference,
        SourceRoznamchaEntryId = sourceRoznamchaEntryId,
        SourceCopayStatementId = sourceCopayStatementId,
        TargetRoznamchaEntryId = targetRoznamchaEntryId,
        TargetCopayStatementId = targetCopayStatementId,
        TargetBankStatementId = targetBankStatementId,
        StatusId = statusId,
        IsManual = isManual,
        Remarks = remarks,
        CreatedByUserId = current.UserId,
        CreatedOnUtc = DateTime.UtcNow
    };

    private async Task<BankStatement> ResolveBankStatementTargetAsync(int tenantId, string targetRef, CancellationToken ct)
    {
        var trimmed = targetRef.Trim();
        return await db.BankStatements
            .FirstOrDefaultAsync(b => b.TenantId == tenantId && (
                b.BankRef == trimmed
                || b.ReferenceNumber == trimmed
                || b.TransactionReferenceNumber == trimmed
                || b.Id.ToString() == trimmed), ct)
            ?? throw new InvalidOperationException("The target bank statement was not found for this tenant.");
    }

    private async Task ClearPriorImsManualBankLinksAsync(
        int tenantId, string bankLtRef, BankStatement bankTarget, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var priorVisible = await db.RoznamchaEntries
            .Where(x => x.TenantId == tenantId && x.IsShow && !x.IsDeleted && x.BankLtRef == bankLtRef)
            .ToListAsync(ct);
        foreach (var row in priorVisible)
        {
            row.IsSettled = false;
            row.IsManual = false;
            row.EnterStatusId = StatusOpen;
            row.BankLtRef = null;
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = now;
        }

        var hiddenSummary = await db.RoznamchaEntries
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && !x.IsShow && !x.IsDeleted && x.BankLtRef == bankLtRef, ct);
        if (hiddenSummary != null)
        {
            hiddenSummary.EnterStatusId = StatusDeleted;
            hiddenSummary.IsDeleted = true;
            hiddenSummary.UpdatedByUserId = current.UserId;
            hiddenSummary.UpdatedOnUtc = now;
        }

        bankTarget.IsSettled = false;
        bankTarget.IsManual = false;
        bankTarget.StatusId = StatusOpen;
        bankTarget.ReferenceNumber = null;
        bankTarget.UpdatedByUserId = current.UserId;
        bankTarget.UpdatedOnUtc = now;
        await db.SaveChangesAsync(ct);
    }

    private static void ApplyImsManualLinkToEntry(
        RoznamchaEntry entry, string bankLtRef, int statusId, string? remarks, DateTime utcNow)
    {
        entry.IsSettled = true;
        entry.IsManual = true;
        entry.EnterStatusId = statusId;
        entry.BankLtRef = bankLtRef;
        if (!string.IsNullOrWhiteSpace(remarks))
            entry.Remarks = $"{entry.Remarks} {remarks}".Trim();
        entry.UpdatedOnUtc = utcNow;
    }

    private void AddImsManualProcessLog(
        int tenantId, RoznamchaEntry entry, string settledRef, int statusId, string? remarks, DateTime utcNow)
    {
        entry.UpdatedByUserId = current.UserId;
        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = tenantId,
            RoznamchaEntryId = entry.Id,
            Action = "SettledImsManual",
            Notes = string.IsNullOrWhiteSpace(remarks)
                ? $"Manually linked with {settledRef}"
                : $"Manually linked with {settledRef}. {remarks}",
            StatusId = statusId,
            ProcessedByUserId = current.UserId,
            ProcessedOnUtc = utcNow
        });
    }

    private async Task EnsureImsImportDocumentAsync(
        int tenantId,
        RoznamchaEntry entry,
        string sheetFileName,
        string sheetStoredPath,
        string? attachmentFileName,
        string? attachmentStoredPath,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(entry.Ref))
            return;

        await UpsertDocumentProcessAsync(tenantId, entry.Ref, sheetFileName, sheetStoredPath, ct);
        if (!string.IsNullOrWhiteSpace(attachmentFileName))
            await UpsertDocumentProcessAsync(tenantId, entry.Ref, attachmentFileName, attachmentStoredPath ?? attachmentFileName, ct);
    }

    private async Task UpsertDocumentProcessAsync(
        int tenantId, string entryRef, string attachment, string attachmentPath, CancellationToken ct)
    {
        var existing = await db.BillingDocumentProcesses
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.EntryRef == entryRef && x.Attachment == attachment, ct);
        if (existing != null)
            return;

        var docCount = await db.BillingDocumentProcesses
            .CountAsync(x => x.TenantId == tenantId && x.EntryRef == entryRef, ct);

        db.BillingDocumentProcesses.Add(new BillingDocumentProcess
        {
            TenantId = tenantId,
            EntryRef = entryRef,
            D_Ref = $"Doc-{entryRef}-{docCount + 1}",
            Attachment = attachment,
            AttachmentPath = attachmentPath,
            CreatedDate = DateTime.UtcNow
        });
    }

    private RoznamchaEntry NewBankSettlementSummary(
        int tenantId,
        string reference,
        RoznamchaEntry source,
        BankStatement bank,
        decimal amount,
        int? manualSettleStatusId = null) => new()
    {
        TenantId = tenantId,
        Ref = reference,
        RoznamchaTypeId = source.RoznamchaTypeId,
        CategoryId = source.CategoryId,
        FromAccountId = source.FromAccountId,
        ToAccountId = bank.ChartAccountId,
        TransTypeId = source.TransTypeId,
        TransModeId = source.TransModeId,
        InstrumentNo = source.InstrumentNo,
        Descriptions = source.InstrumentNo,
        CurrencyId = source.CurrencyId,
        Amount = 0,
        UsdAmount = amount,
        EnterStatusId = source.IsManual ? manualSettleStatusId ?? StatusSettledManually : StatusSettled,
        BankLtRef = bank.BankRef ?? bank.TransactionReferenceNumber ?? $"BANK-{bank.Id}",
        TransDate = bank.PostingDate ?? source.TransDate,
        IsShow = false,
        IsSettled = true,
        IsApproved = source.IsApproved,
        IsManual = source.IsManual,
        PatientInfo = source.PatientInfo,
        PaidCopayAmount = source.PaidCopayAmount,
        ReferralSource = source.ReferralSource,
        Reference = source.Reference,
        Remarks = source.Remarks,
        CreatedByUserId = current.UserId,
        CreatedOnUtc = DateTime.UtcNow
    };

    private static string? AppendReferences(string? existing, IEnumerable<string?> values)
    {
        var refs = (existing ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(values.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return refs.Count == 0 ? null : string.Join(',', refs);
    }

    /// <summary>Legacy tblBankStatment.Acct_Ref. Tenant bank rows keep that link in Remarks, and AccountNumber holds the first 50 characters.</summary>
    private static void StoreBankAcctRef(BankStatement bank, string? acctRef)
    {
        var text = string.IsNullOrWhiteSpace(acctRef) ? null : acctRef.Trim();
        bank.Remarks = text;
        bank.AccountNumber = text == null ? null : text.Length <= 50 ? text : text[..50];
    }

    private static string ResolveBankStatementLtRef(BankStatement bank) =>
        !string.IsNullOrWhiteSpace(bank.ReferenceNumber)
            ? bank.ReferenceNumber.Trim()
            : !string.IsNullOrWhiteSpace(bank.BankRef)
                ? bank.BankRef.Trim()
                : !string.IsNullOrWhiteSpace(bank.TransactionReferenceNumber)
                    ? bank.TransactionReferenceNumber.Trim()
                    : $"BANK-{bank.Id}";

    private static bool BankAmountMatches(decimal? bankSide, decimal signedAmount)
    {
        if (!bankSide.HasValue)
            return false;
        return decimal.Round(bankSide.Value, 2, MidpointRounding.AwayFromZero)
               == decimal.Round(Math.Abs(signedAmount), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Legacy Copay/Index SettledCopayMainEntry: first unsettled bank line by amount, date, then +N days forward.</summary>
    private static BankStatement? FindLegacyCopayMerchantToBankMatch(
        IEnumerable<BankStatement> candidates, DateOnly sourceDate, decimal signedAmount, int toleranceDays)
    {
        if (signedAmount == 0)
            return null;

        for (var offset = 0; offset <= toleranceDays; offset++)
        {
            var date = sourceDate.AddDays(offset);
            BankStatement? match;
            if (signedAmount > 0)
            {
                match = candidates.FirstOrDefault(x =>
                    !x.IsSettled && x.PostingDate == date && BankAmountMatches(x.Credit, signedAmount));
            }
            else
            {
                match = candidates.FirstOrDefault(x =>
                    !x.IsSettled && x.PostingDate == date && BankAmountMatches(x.Debit, signedAmount));
            }

            if (match != null)
                return match;
        }

        return null;
    }

    private async Task ClearLinkedBankStatementsForCopayRozAsync(
        RoznamchaEntry entry, int tenantId, CancellationToken ct)
    {
        var banks = await QueryLinkedBankStatementsForCopayRoz(entry, tenantId).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var bank in banks)
            ResetBankStatementAfterCopayUnsettle(bank, entry, now);
    }

    private IQueryable<BankStatement> QueryLinkedBankStatementsForCopayRoz(RoznamchaEntry entry, int tenantId)
    {
        var refText = entry.Ref?.Trim();
        var bankLtRef = entry.BankLtRef?.Trim();
        return db.BankStatements.Where(b => b.TenantId == tenantId && (
            b.MatchedRoznamchaEntryId == entry.Id
            || (refText != null && b.Remarks == refText)
            || (bankLtRef != null && (b.ReferenceNumber == bankLtRef || b.BankRef == bankLtRef))));
    }

    private void ResetBankStatementAfterCopayUnsettle(BankStatement bank, RoznamchaEntry entry, DateTime utcNow)
    {
        var rozRef = entry.Ref?.Trim();
        if (!string.IsNullOrEmpty(rozRef) &&
            string.Equals(bank.Remarks?.Trim(), rozRef, StringComparison.OrdinalIgnoreCase))
        {
            bank.Remarks = null;
        }

        bank.IsSettled = false;
        bank.IsMatched = false;
        bank.MatchedRoznamchaEntryId = null;
        bank.StatusId = StatusOpen;
        bank.IsManual = false;
        bank.UpdatedByUserId = current.UserId;
        bank.UpdatedOnUtc = utcNow;
    }

    private static BankStatement? FindLegacyMerchantPayoutBankMatch(
        IEnumerable<BankStatement> candidates, DateOnly sourceDate, decimal amount)
    {
        for (var offset = 0; offset <= 2; offset++)
        {
            var date = sourceDate.AddDays(offset);
            var match = candidates.FirstOrDefault(x =>
                !x.IsSettled
                && x.PostingDate == date
                && BankAmountMatches(x.Credit, amount));
            if (match != null)
                return match;
        }
        return null;
    }

    private static BankStatement? FindFirstBankCreditMatch(
        IEnumerable<BankStatement> candidates, DateOnly sourceDate, decimal amount, int toleranceDays)
    {
        for (var offset = 0; offset <= toleranceDays; offset++)
        {
            var date = sourceDate.AddDays(offset);
            var match = candidates.FirstOrDefault(x => !x.IsSettled && x.PostingDate == date && x.Credit == amount);
            if (match != null) return match;
        }
        return null;
    }

    private static CopayStatement? FindFirstMerchantMatch(
        IEnumerable<CopayStatement> candidates, DateOnly sourceDate, decimal amount, int toleranceDays)
    {
        for (var offset = 0; offset <= toleranceDays; offset++)
        {
            var date = sourceDate.AddDays(offset);
            var match = candidates.FirstOrDefault(x => !x.IsSettled && x.PaymentDate == date && x.TransactionAmount == amount);
            if (match != null) return match;
        }
        return null;
    }

    private sealed record CopayStatusStyle(int Id, string Name, string? ColorCode, string? FontColor);

    private async Task<IReadOnlyDictionary<int, CopayStatusStyle>> LoadCopayStatusStylesAsync(
        IEnumerable<int> statusIds, CancellationToken ct)
        => await LoadProcessStatusStylesAsync(statusIds, ct, "Copay", "Receipt", "Payment");

    /// <summary>
    /// Merchant-to-bank is a Receipt roz grid. Old software reads StatusName/ColorCode from
    /// vgetProcessStatus for Payment (14) and Receipt (15), not the shared status master.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, CopayStatusStyle>> LoadRoznamchaStatusStylesAsync(
        IEnumerable<int> statusIds, CancellationToken ct)
        => await LoadProcessStatusStylesAsync(statusIds, ct, "Receipt", "Payment");

    private async Task<IReadOnlyDictionary<int, CopayStatusStyle>> LoadProcessStatusStylesAsync(
        IEnumerable<int> statusIds, CancellationToken ct, params string[] processNames)
    {
        var ids = statusIds.Where(x => x > 0).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, CopayStatusStyle>();

        var map = new Dictionary<int, CopayStatusStyle>();
        foreach (var processName in processNames)
        {
            var missing = ids.Where(id => !map.ContainsKey(id)).ToList();
            if (missing.Count == 0) break;

            var catalog = await RoznamchaStatusCatalog.Query(db, processName)
                .Where(x => missing.Contains(x.Id))
                .ToListAsync(ct);
            foreach (var row in catalog)
                map[row.Id] = new CopayStatusStyle(row.Id, row.Name, row.ColorCode, row.FontColor);
        }

        foreach (var id in ids.Where(id => !map.ContainsKey(id)))
            map[id] = new CopayStatusStyle(id, "Unspecified", null, null);

        return map;
    }

    private async Task<int?> FindManualSettleStatusIdAsync(CancellationToken ct) =>
        await RozManualSettleStatus.FindIdAsync(db, "Copay", ct)
        ?? await RozManualSettleStatus.FindIdAsync(db, "Receipt", ct)
        ?? await RozManualSettleStatus.FindIdAsync(db, "Payment", ct);

    private async Task<int> ResolveManualSettleStatusIdAsync(
        int legacyStatusId, CancellationToken ct, params int?[] accountIds) =>
        await RozManualSettleStatus.ResolveWriteStatusIdAsync(
            db, current.TenantId, "Copay", legacyStatusId, ct, accountIds);

    private static CopayStatusStyle ResolveManualSettleStyle(
        bool isManual,
        bool isSettled,
        int? statusId,
        CopayStatusStyle current,
        IReadOnlyDictionary<int, CopayStatusStyle> statuses,
        ManualSettleScope scope,
        int fallbackStatusId,
        params int?[] accountIds)
    {
        var allowed = RozManualSettleStatus.Allows(scope, accountIds);
        if (allowed && RozManualSettleStatus.ShouldUseCopayManualSettle(isManual, isSettled, statusId))
        {
            var manual = statuses.Values.FirstOrDefault(x => RozManualSettleStatus.IsManualSettleName(x.Name));
            return manual ?? current;
        }

        if (statusId == 1103 || RozManualSettleStatus.IsManualSettleName(current?.Name))
            return statuses.TryGetValue(fallbackStatusId, out var fallback) ? fallback : current;

        return current;
    }

    private static CopayStatusStyle ResolveRozGridStatus(
        RoznamchaEntry row,
        bool merchantBatch,
        IReadOnlyDictionary<int, CopayStatusStyle> statuses,
        int? manualSettleStatusId,
        ManualSettleScope scope)
    {
        var allowed = RozManualSettleStatus.Allows(scope, row.FromAccountId, row.ToAccountId);
        if (merchantBatch && !row.IsShow)
        {
            if (allowed && row.IsSettled && row.IsManual && manualSettleStatusId is int manualId
                && statuses.TryGetValue(manualId, out var manualSettle))
                return manualSettle;
            if (row.IsSettled && statuses.TryGetValue(StatusSettled, out var settledHidden))
                return settledHidden;
            if (row.IsApproved && statuses.TryGetValue(18, out var approved))
                return approved;
        }

        var useManualSettle = allowed && (merchantBatch
            ? RozManualSettleStatus.ShouldUseManualSettle(row.IsManual, row.IsSettled, row.EnterStatusId)
            : RozManualSettleStatus.ShouldUseCopayManualSettle(row.IsManual, row.IsSettled, row.EnterStatusId));
        if (useManualSettle
            && manualSettleStatusId is int storedManualId
            && statuses.TryGetValue(storedManualId, out var storedManualSettle))
            return storedManualSettle;

        if (row.EnterStatusId is int statusId && statuses.TryGetValue(statusId, out var stored)
            && !string.Equals(stored.Name, "Unspecified", StringComparison.OrdinalIgnoreCase)
            && !(statusId == 1103 || RozManualSettleStatus.IsManualSettleName(stored.Name)))
            return stored;

        if ((row.EnterStatusId == 1103 || (row.EnterStatusId is int storedId
                && statuses.TryGetValue(storedId, out var storedStyle)
                && RozManualSettleStatus.IsManualSettleName(storedStyle.Name)))
            && statuses.TryGetValue(merchantBatch ? StatusSettled : StatusTargetSettled, out var fallbackSettled))
            return fallbackSettled;

        if (merchantBatch && statuses.TryGetValue(StatusOpen, out var entered))
            return entered;

        return new CopayStatusStyle(row.EnterStatusId ?? 0, "Unspecified", null, null);
    }

    private static string GetTransModeName(int? modeId) => modeId switch
    {
        1 => "Cash (CA)",
        2 => "Cheque (CK)",
        7 => "Debit (DT)",
        8 => "Credit Card (CT)",
        _ => "Credit Card (CT)"
    };

    private static int DetectTransactionModeId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 8; // Default Credit Card
        var lower = text.ToLowerInvariant();
        if (lower.Contains("(ca)") || lower.Contains("cash")) return 1;
        if (lower.Contains("(ck)") || lower.Contains("cheque") || lower.Contains("check")) return 2;
        if (lower.Contains("(dt)") || lower.Contains("debit")) return 7;
        if (lower.Contains("(ct)") || lower.Contains("credit") || lower.Contains("card")) return 8;
        return 8;
    }

    private static int? DetectTransactionTypeId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalized = text.Trim().ToLowerInvariant();
        if (normalized.Contains("not specified")) return 10;
        if (normalized.Contains("visa")) return 11;
        if (normalized == "cash" || normalized.Contains("(cash)")) return 12;
        if (normalized.Contains("master")) return 13;
        if (normalized.Contains("debit")) return 14;
        if (normalized.Contains("american") || normalized.Contains("amex")) return 15;
        return null;
    }

    private static string? CleanReference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Regex.Replace(value, @"\s+", string.Empty);
    }

    private static decimal? ParseDecimalWithBrackets(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = text.Trim().Replace("$", "").Replace(",", "");
        var isNegative = false;

        if (clean.StartsWith('(') && clean.EndsWith(')'))
        {
            isNegative = true;
            clean = clean[1..^1].Trim();
        }
        else if (clean.StartsWith('-'))
        {
            isNegative = true;
            clean = clean[1..].Trim();
        }

        if (decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out var val))
            return isNegative ? -val : val;

        return null;
    }

    private static DataTable? ReadFirstWorksheet(Microsoft.AspNetCore.Http.IFormFile file)
    {
        using var stream = file.OpenReadStream();
        using var mem = new MemoryStream();
        stream.CopyTo(mem);
        mem.Position = 0;

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        using var reader = ext == ".csv"
            ? ExcelReaderFactory.CreateCsvReader(mem)
            : ExcelReaderFactory.CreateReader(mem);

        var ds = reader.AsDataSet(new ExcelDataSetConfiguration
        {
            ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = true }
        });

        return ds.Tables.Cast<DataTable>().FirstOrDefault(t => t.Rows.Count > 0);
    }

    private async Task<bool> LegacyMerchantStatementExistsAsync(
        int tenantId,
        decimal amount,
        string? cardNumber,
        string? paymentNo,
        DateOnly paymentDate,
        string? batchId,
        string? interchange,
        string? arn,
        CancellationToken ct)
    {
        return await db.CopayStatements.AsNoTracking().AnyAsync(x =>
            x.TenantId == tenantId
            && x.TransactionAmount == amount
            && x.CardNumber == cardNumber
            && x.PaymentNo == paymentNo
            && x.PaymentDate == paymentDate
            && x.GBOK_BatchID == batchId
            && x.InterchangeDescription == interchange
            && x.ARNNumber == arn, ct);
    }

    private async Task EnsureMerchantStatementDocumentAsync(
        int tenantId,
        CopayStatement statement,
        string sheetFileName,
        string? attachmentFileName,
        string? attachmentPath,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(statement.Ref))
            return;
        await UpsertDocumentProcessAsync(tenantId, statement.Ref, sheetFileName, sheetFileName, ct);
        if (!string.IsNullOrWhiteSpace(attachmentFileName))
            await UpsertDocumentProcessAsync(tenantId, statement.Ref, attachmentFileName, attachmentPath ?? attachmentFileName, ct);
    }

    private static bool IsSpreadsheetRowEmpty(DataRow row)
    {
        foreach (var item in row.ItemArray)
        {
            if (item == null || item == DBNull.Value)
                continue;
            if (item is string s && string.IsNullOrWhiteSpace(s))
                continue;
            return false;
        }
        return true;
    }

    private static Dictionary<string, int> BuildHeaderIndexMap(DataTable table)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var raw = table.Columns[i].ColumnName;
            var clean = Regex.Replace(raw ?? "", @"[^a-zA-Z0-9]", "").ToLowerInvariant();
            if (!string.IsNullOrEmpty(clean) && !map.ContainsKey(clean))
                map[clean] = i;
        }
        return map;
    }

    private static string? ReadString(DataRow row, Dictionary<string, int> headers, params string[] candidates)
    {
        foreach (var c in candidates)
        {
            var clean = Regex.Replace(c, @"[^a-zA-Z0-9]", "").ToLowerInvariant();
            if (headers.TryGetValue(clean, out var idx) && idx < row.ItemArray.Length)
            {
                var val = FormatCellAsString(row[idx]);
                if (!string.IsNullOrEmpty(val)) return val;
            }
        }
        return null;
    }

    private static decimal? ReadDecimal(DataRow row, Dictionary<string, int> headers, params string[] candidates)
    {
        foreach (var c in candidates)
        {
            var clean = Regex.Replace(c, @"[^a-zA-Z0-9]", "").ToLowerInvariant();
            if (!headers.TryGetValue(clean, out var idx) || idx >= row.ItemArray.Length)
                continue;

            var val = row[idx];
            if (val == null || val == DBNull.Value)
                continue;
            if (val is decimal dec)
                return dec;
            if (val is double dbl)
                return (decimal)dbl;
            if (val is float fl)
                return (decimal)fl;
            if (val is int i)
                return i;

            var text = FormatCellAsString(val);
            var parsed = ParseDecimalWithBrackets(text);
            if (parsed.HasValue)
                return parsed;
        }
        return null;
    }

    private static string? FormatCellAsString(object? val)
    {
        if (val == null || val == DBNull.Value)
            return null;
        return val switch
        {
            DateTime dt => dt.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
            _ => val.ToString()?.Trim()
        };
    }

    private static DateOnly? ReadDateOnly(DataRow row, Dictionary<string, int> headers, params string[] candidates)
        => ReadDateOnly(row, headers, null, candidates);

    private static DateOnly? ReadDateOnly(DataRow row, Dictionary<string, int> headers, int? defaultYear, params string[] candidates)
    {
        foreach (var c in candidates)
        {
            var clean = Regex.Replace(c, @"[^a-zA-Z0-9]", "").ToLowerInvariant();
            if (headers.TryGetValue(clean, out var idx) && idx < row.ItemArray.Length)
            {
                var val = row[idx];
                if (val is DateTime cellDate)
                    return DateOnly.FromDateTime(cellDate);
                if (val is double oa && oa > 0)
                {
                    try { return DateOnly.FromDateTime(DateTime.FromOADate(oa)); }
                    catch { /* fall through to text parsing */ }
                }
            }
        }

        var raw = ReadString(row, headers, candidates);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var trimmed = raw.Trim();

        // Support "MM/dd" or "M/d" where year is omitted (common in merchant statements)
        if (trimmed.Contains('/') && trimmed.Split('/').Length == 2)
        {
            var parts = trimmed.Split('/');
            if (int.TryParse(parts[0].Trim(), out var m) && int.TryParse(parts[1].Trim(), out var d))
            {
                var y = defaultYear ?? DateTime.UtcNow.Year;
                if (m >= 1 && m <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m))
                    return new DateOnly(y, m, d);
            }
        }

        if (trimmed.Contains('-') && trimmed.Split('-').Length == 2)
        {
            var parts = trimmed.Split('-');
            if (int.TryParse(parts[0].Trim(), out var m) && int.TryParse(parts[1].Trim(), out var d))
            {
                var y = defaultYear ?? DateTime.UtcNow.Year;
                if (m >= 1 && m <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m))
                    return new DateOnly(y, m, d);
            }
        }

        string[] formats = ["MM/dd/yyyy", "M/d/yyyy", "MM-dd-yyyy", "M-d-yyyy", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd", "dd-MMM-yyyy", "MM/dd/yy", "dd/MM/yy"];
        if (DateTime.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtExact))
            return DateOnly.FromDateTime(dtExact);

        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return DateOnly.FromDateTime(dt);

        if (DateTime.TryParse(trimmed, out dt))
            return DateOnly.FromDateTime(dt);

        return null;
    }

    private sealed record CopayConfig(
        int CategoryId,
        int HoldingAccountId,
        int? MerchantClearingAccountId,
        int? MerchantAccountId,
        int CurrencyId,
        int ReceiptTypeId,
        int MerchantMatchWindowDays,
        int BankMatchWindowDays);

    private async Task<CopayConfig> ResolveConfigAsync(int tenantId, CancellationToken ct)
    {
        var settings = await db.AccountsModuleSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId, ct);

        var categoryId = settings?.CopayCategoryId
            ?? await db.AccountsCategories.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.IsActive && (x.Code == "COPAY" || x.Name == "Copay"))
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct)
            ?? await db.AccountsCategories.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == LegacyCopayCategoryId)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);

        var holdingId = settings?.CopayHoldingAccountId
            ?? await db.AccountsChartAccounts.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.IsActive &&
                    (x.AccountCode == "COPAY_HOLDING" || x.AccountName.Contains("Copay Patient")))
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct)
            ?? await db.AccountsChartAccounts.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == LegacyCopayHoldingAccountId)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);

        var clearingId = settings?.CopayMerchantClearingAccountId
            ?? await db.AccountsChartAccounts.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.IsActive &&
                    (x.AccountCode == "COPAY_MERCHANT_CLEARING" || x.AccountName.Contains("Copay Merchant")))
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct)
            ?? await db.AccountsChartAccounts.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == LegacyCopayMerchantClearingAccountId)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);

        var currencyId = settings?.CopayCurrencyId
            ?? await db.AccountsCurrencies.AsNoTracking().Where(x => x.Code == "USD" && x.IsActive)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        var receiptTypeId = settings?.CopayReceiptTypeId ?? settings?.ReceiptRozTypeId
            ?? await db.AccountsRoznamchaTypes.AsNoTracking()
                .Where(x => x.IsActive && (x.Code == "RECEIPT" || x.Id == LegacyReceiptRoznamchaTypeId))
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);

        if (!categoryId.HasValue || !holdingId.HasValue || !currencyId.HasValue || !receiptTypeId.HasValue)
            throw new InvalidOperationException("Copay tenant configuration is incomplete. Configure category, holding account, USD currency, and receipt type.");

        return new CopayConfig(
            categoryId.Value,
            holdingId.Value,
            clearingId,
            settings?.CopayMerchantAccountId
                ?? await db.AccountsChartAccounts.AsNoTracking()
                    .Where(x => x.TenantId == tenantId && x.Id == LegacyCopayMerchantAccountId && x.IsActive)
                    .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct),
            currencyId.Value,
            receiptTypeId.Value,
            Math.Clamp(settings?.CopayMerchantMatchWindowDays ?? 15, 0, 60),
            Math.Clamp(settings?.CopayBankMatchWindowDays ?? 6, 0, 30));
    }

    private static void ValidateSpreadsheet(IFormFile? file, string label)
    {
        if (file == null || file.Length == 0)
            throw new InvalidOperationException($"Please select a {label} Excel or CSV file.");
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xls" or ".csv"))
            throw new InvalidOperationException("Supported file types are .xlsx, .xls, and .csv.");
    }

    private async Task<CopayImportBatch> StartImportBatchAsync(
        int tenantId, string stage, IFormFile file, CancellationToken ct, bool allowReimportSameFile = false)
    {
        var fileHash = await HashFileAsync(file, ct);
        var existing = await db.CopayImportBatches
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Stage == stage && x.FileHash == fileHash, ct);

        if (existing != null)
        {
            if (!allowReimportSameFile)
        {
            existing.Status = "Duplicate";
                return existing;
            }

            // Legacy Copay allowed uploading the same workbook again; reuse the batch row (unique index).
            existing.FileName = Path.GetFileName(file.FileName);
            existing.Status = "Processing";
            existing.TotalRows = 0;
            existing.ImportedRows = 0;
            existing.DuplicateRows = 0;
            existing.InvalidRows = 0;
            existing.ErrorSummary = null;
            existing.CompletedOnUtc = null;
            existing.CreatedByUserId = current.UserId;
            existing.CreatedOnUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return existing;
        }

        var batch = new CopayImportBatch
        {
            TenantId = tenantId,
            Stage = stage,
            FileName = Path.GetFileName(file.FileName),
            FileHash = fileHash,
            Status = "Processing",
            CreatedByUserId = current.UserId,
            CreatedOnUtc = DateTime.UtcNow
        };
        db.CopayImportBatches.Add(batch);
        await db.SaveChangesAsync(ct);
        return batch;
    }

    private static async Task<string> HashFileAsync(IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash);
    }

    private static string HashText(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    private async Task<string> SaveUploadAsync(int tenantId, IFormFile file, CancellationToken ct)
    {
        var safeName = Path.GetFileName(file.FileName);
        var extension = Path.GetExtension(safeName).ToLowerInvariant();
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".xlsx", ".xls", ".csv", ".pdf", ".png", ".jpg", ".jpeg" };
        if (!allowed.Contains(extension)) throw new InvalidOperationException("Unsupported Copay attachment type.");
        if (file.Length > 20 * 1024 * 1024) throw new InvalidOperationException("Copay attachment cannot exceed 20 MB.");
        var webRoot = environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");
        var folder = Path.Combine(webRoot, "uploads", "accounts", tenantId.ToString(CultureInfo.InvariantCulture), "copay");
        Directory.CreateDirectory(folder);
        var storedName = $"{Guid.NewGuid():N}{extension}";
        var fullPath = Path.Combine(folder, storedName);
        await using var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await file.CopyToAsync(output, ct);
        return Path.Combine("uploads", "accounts", tenantId.ToString(CultureInfo.InvariantCulture), "copay", storedName).Replace('\\', '/');
    }

    private static CopayImportRow NewImportRow(CopayImportBatch batch, int tenantId, int rowNumber,
        string fingerprint, string result, string? message, RoznamchaEntry? entry = null, CopayStatement? statement = null) => new()
    {
        TenantId = tenantId,
        ImportBatchId = batch.Id,
        SourceRowNumber = rowNumber,
        Fingerprint = fingerprint,
        Result = result,
        Message = message,
        RoznamchaEntry = entry,
        CopayStatement = statement
    };

    private static void AddImportError(List<CopayImportRow> rows, CopayImportBatch batch, int tenantId,
        int sourceRow, string fingerprint, string message, List<string> errors)
    {
        batch.InvalidRows++;
        if (errors.Count < 100) errors.Add($"Row {sourceRow}: {message}");
        rows.Add(NewImportRow(batch, tenantId, sourceRow, HashText(fingerprint), "Invalid", message));
    }

    private static void CompleteBatch(CopayImportBatch batch, IReadOnlyCollection<string> errors)
    {
        batch.Status = errors.Count == 0 ? "Completed" : batch.ImportedRows > 0 ? "CompletedWithErrors" : "Failed";
        batch.CompletedOnUtc = DateTime.UtcNow;
        batch.ErrorSummary = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors.Take(20));
    }

    private static CopayImportResultDto ToImportResult(CopayImportBatch batch, List<string>? errors = null) => new()
    {
        BatchId = batch.Id,
        TotalRows = batch.TotalRows,
        ImportedRows = batch.ImportedRows,
        DuplicateRows = batch.DuplicateRows,
        InvalidRows = batch.InvalidRows,
        Errors = errors ?? (batch.Status == "Duplicate" ? ["This exact file was already imported."] : [])
    };

    private async Task<string> ResolveTenantPrefixAsync(int tenantId, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking()
            .Where(x => x.Id == tenantId)
            .Select(x => new { x.TenantCode, x.TenantName })
            .FirstOrDefaultAsync(ct);

        if (!string.IsNullOrWhiteSpace(tenant?.TenantCode))
            return Regex.Replace(tenant.TenantCode.Trim().ToUpperInvariant(), @"[^A-Z0-9]", "");

        var name = tenant?.TenantName?.Trim();
        if (!string.IsNullOrWhiteSpace(name))
        {
            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var initials = string.Concat(words.Select(w => char.ToUpperInvariant(w[0])));
            return initials.Length >= 2 ? initials : name[..Math.Min(3, name.Length)].ToUpperInvariant();
        }

        return "CO";
    }

    private async Task<int> GetMaxStatementSequenceAsync(int tenantId, string prefix, CancellationToken ct)
    {
        var pattern = $"{prefix}-CO-";
        var refs = await db.CopayStatements.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Ref != null && x.Ref.StartsWith(pattern))
            .Select(x => x.Ref!)
            .ToListAsync(ct);

        var max = 0;
        foreach (var r in refs)
        {
            var numPart = r[pattern.Length..];
            if (int.TryParse(numPart, out var num) && num > max)
                max = num;
        }
        return max;
    }

    private async Task<int> GetMaxImsReceiptSequenceAsync(int tenantId, string prefix, CancellationToken ct)
    {
        var pattern = $"{prefix}CR-";
        var refs = await db.RoznamchaEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Ref != null && x.Ref.StartsWith(pattern))
            .Select(x => x.Ref!)
            .ToListAsync(ct);

        var max = 0;
        foreach (var r in refs)
        {
            var numPart = r[pattern.Length..];
            if (int.TryParse(numPart, out var num) && num > max)
                max = num;
        }
        return max;
    }

    private async Task<int> GetMaxBatchSequenceAsync(int tenantId, string prefix, CancellationToken ct)
    {
        var pattern = $"{prefix}-CO-BATCH-";
        var refs = await db.RoznamchaEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Ref != null && x.Ref.StartsWith(pattern))
            .Select(x => x.Ref!)
            .ToListAsync(ct);

        var max = 0;
        foreach (var r in refs)
        {
            var numPart = r[pattern.Length..];
            if (int.TryParse(numPart, out var num) && num > max)
                max = num;
        }
        return max;
    }
}
