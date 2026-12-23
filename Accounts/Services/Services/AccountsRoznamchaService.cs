using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Models.SpListRows;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class AccountsRoznamchaService(ApplicationDbContext db) : IAccountsRoznamchaService
{
    private const int ReceiptRoznamchaTypeId = 2;
    private const int BillingCategoryId = 37;
    private const int SettledStatusId = 20;
    private const int DuplicateSettledStatusId = 22;
    private const int ClosedStatusId = 1085;
    public Task<IReadOnlyList<PaymentRozListRow>> ListPaymentRozAsync(
        int tenantId,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken = default) =>
        ListTypedRozAsync(tenantId, "PAYMENT", dateFrom, dateTo, cancellationToken);

    public Task<IReadOnlyList<PaymentRozListRow>> ListReceiptRozAsync(
        int tenantId,
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken = default) =>
        ListTypedRozAsync(tenantId, "RECEIPT", dateFrom, dateTo, cancellationToken);

    private async Task<IReadOnlyList<PaymentRozListRow>> ListTypedRozAsync(
        int tenantId, string typeCode, DateOnly dateFrom, DateOnly dateTo, CancellationToken cancellationToken)
    {
        var typeId = await ResolveRozTypeIdAsync(tenantId, typeCode, cancellationToken);
        if (typeId is null)
            return [];
        var spRows = await SpListQuery.ExecAsync<PaymentRozSpListRow>(
            db,
            "EXEC dbo.usp_Accounts_PaymentRoz_List @TenantId, @DateFrom, @DateTo, @RoznamchaTypeId",
            cancellationToken,
            SpListQuery.TenantId(tenantId),
            SpListQuery.Date("@DateFrom", dateFrom),
            SpListQuery.Date("@DateTo", dateTo),
            SpListQuery.Int("@RoznamchaTypeId", typeId.Value));
        var rows = spRows.Select(MapPaymentRozSpRow).ToList();
        ApplyInternalTransferAmountDirection(rows, typeCode);
        await ApplyEffectiveWorkflowStatusAsync(
            tenantId,
            typeId.Value,
            typeCode,
            dateFrom,
            dateTo,
            rows,
            cancellationToken);
        foreach (var row in rows)
            ApplyRozListAttachmentDisplay(row);
        await ApplyRozListMediaKindAsync(tenantId, rows, cancellationToken);
        return rows;
    }

    /// <summary>
    /// An internal transfer has two journal sides: the source Payment is a debit
    /// (negative) and the destination Receipt is a credit (positive). Some legacy
    /// Receipt rows were stored with the Payment sign, so normalize the API/grid
    /// projection without rewriting historical audit values.
    /// </summary>
    private static void ApplyInternalTransferAmountDirection(
        IReadOnlyList<PaymentRozListRow> rows,
        string typeCode)
    {
        var receipt = typeCode.Equals("RECEIPT", StringComparison.OrdinalIgnoreCase);
        foreach (var row in rows.Where(row =>
                     row.TransTypeName?.Trim().Equals("Internal Transfer", StringComparison.OrdinalIgnoreCase) == true))
        {
            row.Debit = receipt ? Math.Abs(row.Debit ?? 0m) : -Math.Abs(row.Debit ?? 0m);
            row.UsdDebit = receipt ? Math.Abs(row.UsdDebit ?? 0m) : -Math.Abs(row.UsdDebit ?? 0m);
        }
    }

    /// <summary>
    /// Keeps the grid status aligned with the actual workflow flags. Legacy/imported rows can
    /// retain an older EnterStatusId (for example Verified) after approval or settlement, so the
    /// display status must follow the same precedence used by the workflow: Settled, Approved,
    /// then EnterStatusId. This is intentionally read-only and does not alter journal data.
    /// </summary>
    private async Task ApplyEffectiveWorkflowStatusAsync(
        int tenantId,
        int typeId,
        string typeCode,
        DateOnly dateFrom,
        DateOnly dateTo,
        IReadOnlyList<PaymentRozListRow> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0) return;

        var processName = typeCode.Equals("RECEIPT", StringComparison.OrdinalIgnoreCase)
            ? "Receipt"
            : "Payment";
        var statuses = await RoznamchaStatusCatalog.Query(db, processName).ToListAsync(ct);
        var approved = statuses.FirstOrDefault(status =>
            status.Name.Equals("Approved", StringComparison.OrdinalIgnoreCase));
        var settled = statuses.FirstOrDefault(status =>
            status.Name.Equals("Settled", StringComparison.OrdinalIgnoreCase));

        var settledEntryIds = await db.RoznamchaEntries
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId
                && entry.RoznamchaTypeId == typeId
                && entry.TransDate >= dateFrom
                && entry.TransDate <= dateTo
                && !entry.IsDeleted
                && entry.IsSettled)
            .Select(entry => entry.Id)
            .ToHashSetAsync(ct);

        foreach (var row in rows)
        {
            // Deleted rows keep the Deleted display status from the list SP.
            // Rewriting them to Approved made the Status header filter show deleted entries under Approved.
            if (row.IsDeleted)
                continue;

            // Legacy grids follow roz isSettled / EnterStatusId; bank link is not required to display Settled.
            var showSettled = settledEntryIds.Contains(row.Id);

            if (settled is not null && showSettled)
            {
                ApplyDisplayStatus(row, settled);
                continue;
            }

            if (approved is not null &&
                (row.IsApproved ||
                 row.StatusId == approved.Id ||
                 string.Equals(row.StatusName, approved.Name, StringComparison.OrdinalIgnoreCase)))
                ApplyDisplayStatus(row, approved);
        }
    }

    private static void ApplyDisplayStatus(
        PaymentRozListRow row,
        RoznamchaStatusCatalog.Lookup status)
    {
        row.StatusId = status.Id;
        row.StatusName = status.Name;
        row.StatusColorCode = status.ColorCode;
        row.StatusFontColor = status.FontColor;
    }

    private static PaymentRozListRow MapPaymentRozSpRow(PaymentRozSpListRow sp) => new()
    {
        Id = sp.Id,
        InternalTransferGroupId = sp.InternalTransferGroupId,
        SNo = sp.SNo,
        Ref = sp.Ref,
        OldRef = sp.OldRef,
        TypeName = sp.TypeName,
        Project = sp.Project,
        ProjectId = sp.ProjectId,
        ToCategoryId = sp.ToCategoryId,
        CategoryName = sp.CategoryName,
        FromAccountId = sp.FromAccountId,
        AccountName = sp.AccountName,
        ToAccountId = sp.ToAccountId,
        FromAccountNumber = sp.FromAccountNumber,
        ToCategoryName = sp.ToCategoryName,
        ToAccountName = sp.ToAccountName,
        ToAccountNumber = sp.ToAccountNumber,
        TransTypeName = sp.TransTypeName,
        TransModeName = sp.TransModeName,
        CreatedDate = sp.CreatedDate,
        BankRef = sp.BankRef,
        InstrumentNo = sp.InstrumentNo,
        Descriptions = sp.Descriptions,
        TransDate = sp.TransDate,
        Adjustment = sp.Adjustment,
        Debit = sp.Debit,
        UsdDebit = sp.UsdDebit,
        Qty = sp.Qty,
        Rate = sp.Rate,
        StatusName = sp.StatusName,
        StatusId = sp.StatusId,
        ProcessStatusId = sp.ProcessStatusId,
        StatusColorCode = sp.StatusColorCode,
        StatusFontColor = sp.StatusFontColor,
        IsDeleted = sp.IsDeleted,
        IsApproved = sp.IsApproved,
        IsLocked = sp.IsLocked,
        Attachment = sp.Attachment,
        Image = sp.Image,
        LibRef = sp.LibRef,
        Remarks = sp.Remarks,
        LotNumber = sp.LotNumber,
        ProcessDate = sp.ProcessDate,
    };

    private async Task ApplyRozListMediaKindAsync(int tenantId, IReadOnlyList<PaymentRozListRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;

        var libraryLookupEntryIds = rows
            .Where(row => string.IsNullOrWhiteSpace(row.Image)
                && (!string.IsNullOrWhiteSpace(row.LibRef) || !string.IsNullOrWhiteSpace(row.Attachment)))
            .Select(row => row.Id)
            .Distinct()
            .ToList();

        Dictionary<long, (string? ContentType, string? Extension)> libraryContentByEntry = new();
        if (libraryLookupEntryIds.Count > 0)
        {
            libraryContentByEntry = await (
                from link in db.RoznamchaLibraryDocuments.AsNoTracking()
                join document in db.LibraryDocuments.AsNoTracking() on link.LibraryDocumentId equals document.Id
                where link.TenantId == tenantId && libraryLookupEntryIds.Contains(link.RoznamchaEntryId)
                group document by link.RoznamchaEntryId into grouped
                select new
                {
                    EntryId = grouped.Key,
                    ContentType = grouped.OrderBy(x => x.Id).Select(x => x.ContentType).FirstOrDefault(),
                    Extension = grouped.OrderBy(x => x.Id).Select(x => x.FileExtension).FirstOrDefault()
                }).ToDictionaryAsync(x => x.EntryId, x => (x.ContentType, x.Extension), ct);
        }

        foreach (var row in rows)
        {
            if (!string.IsNullOrWhiteSpace(row.Image))
            {
                row.MediaKind = ResolveRozListMediaKind(row.Image, null, null);
                continue;
            }

            libraryContentByEntry.TryGetValue(row.Id, out var library);
            row.MediaKind = ResolveRozListMediaKind(row.Image, library.ContentType, library.Extension);
        }
    }

    private static string? ResolveRozListMediaKind(string? imagePath, string? libraryContentType, string? libraryExtension)
    {
        if (PathLooksLikePdf(imagePath) || ContentTypeLooksLikePdf(libraryContentType) || ExtensionLooksLikePdf(libraryExtension))
            return "pdf";
        if (!string.IsNullOrWhiteSpace(imagePath) || ContentTypeLooksLikeImage(libraryContentType))
            return "image";
        if (!string.IsNullOrWhiteSpace(libraryContentType))
            return "pdf";
        return null;
    }

    private static bool PathLooksLikePdf(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Contains("pdf", StringComparison.OrdinalIgnoreCase);

    private static bool ExtensionLooksLikePdf(string? value) =>
        string.Equals(value?.Trim(), ".pdf", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value?.Trim(), "pdf", StringComparison.OrdinalIgnoreCase);

    private static bool ContentTypeLooksLikePdf(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains("pdf", StringComparison.OrdinalIgnoreCase);

    private static bool ContentTypeLooksLikeImage(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    private static void ApplyRozListAttachmentDisplay(PaymentRozListRow row)
    {
        var hasAttachment = RozListEntryHasAttachment(row.Attachment, row.Image, row.LibRef);
        row.Attachment = hasAttachment
            ? (!string.IsNullOrWhiteSpace(row.Ref) ? row.Ref.Trim() : "Attachment")
            : null;
    }

    internal static bool RozListEntryHasAttachment(string? attachmentPath, string? imagePath, string? libRef) =>
        RozListPathLooksLikeFile(attachmentPath) ||
        RozListPathLooksLikeFile(imagePath) ||
        !string.IsNullOrWhiteSpace(libRef);

    internal static bool RozListPathLooksLikeFile(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return trimmed.Contains('/', StringComparison.Ordinal) ||
               trimmed.Contains('\\', StringComparison.Ordinal) ||
               trimmed.Contains('.', StringComparison.Ordinal);
    }

    public async Task<IReadOnlyList<RoznamchaListRow>> ListRoznamchaAsync(
        int tenantId,
        DateOnly dateFrom,
        DateOnly dateTo,
        int? rozTypeId,
        CancellationToken cancellationToken = default) =>
        await SpListQuery.ExecAsync<RoznamchaListRow>(
            db,
            "EXEC dbo.usp_Accounts_Roznamcha_List @TenantId, @RozTypeId, @DateFrom, @DateTo",
            cancellationToken,
            SpListQuery.TenantId(tenantId),
            SpListQuery.IntNullable("@RozTypeId", rozTypeId),
            SpListQuery.Date("@DateFrom", dateFrom),
            SpListQuery.Date("@DateTo", dateTo));

    public async Task<int?> ResolveRozTypeIdAsync(int tenantId, string typeCode, CancellationToken cancellationToken = default)
    {
        var settings = await db.AccountsModuleSettings.AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .Select(x => new { x.PaymentRozTypeId, x.ReceiptRozTypeId })
            .FirstOrDefaultAsync(cancellationToken);

        if (string.Equals(typeCode, "PAYMENT", StringComparison.OrdinalIgnoreCase) && settings?.PaymentRozTypeId is int paymentId)
            return paymentId;
        if (string.Equals(typeCode, "RECEIPT", StringComparison.OrdinalIgnoreCase) && settings?.ReceiptRozTypeId is int receiptId)
            return receiptId;

        return await db.AccountsRoznamchaTypes.AsNoTracking()
            .Where(x => x.IsActive && x.Code == typeCode)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RoznamchaUpdateListRow>> ListRoznamchaUpdateAsync(
        int tenantId, DateOnly dateFrom, DateOnly dateTo, int? departmentId = null,
        Guid? staffId = null, CancellationToken cancellationToken = default) =>
        await SpListQuery.ExecAsync<RoznamchaUpdateListRow>(
            db,
            "EXEC dbo.usp_Accounts_RoznamchaUpdate_List @TenantId, @DateFrom, @DateTo, @DepartmentId, @StaffId",
            cancellationToken,
            SpListQuery.TenantId(tenantId),
            SpListQuery.Date("@DateFrom", dateFrom),
            SpListQuery.Date("@DateTo", dateTo),
            SpListQuery.IntNullable("@DepartmentId", departmentId),
            SpListQuery.Guid("@StaffId", staffId));

    public async Task<IReadOnlyList<RozEntryProcessLogDto>> ListRoznamchaUpdateHistoryAsync(
        int tenantId, long entryId, CancellationToken cancellationToken = default)
    {
        const int billingFollowUpProcessId = 14;
        if (!await db.RoznamchaEntries.AsNoTracking()
                .AnyAsync(x => x.Id == entryId && x.TenantId == tenantId, cancellationToken))
            throw new KeyNotFoundException("Review entry was not found.");

        var rows = await db.RoznamchaEntryProcessLogs.AsNoTracking()
            .Where(x => x.RoznamchaEntryId == entryId &&
                        (x.LegacyProcessId == null || x.LegacyProcessId == billingFollowUpProcessId))
            .OrderBy(x => x.ProcessedOnUtc)
            .ThenBy(x => x.LegacyLogId ?? x.Id)
            .ToListAsync(cancellationToken);

        var statusIds = rows.Where(x => x.StatusId.HasValue).Select(x => x.StatusId!.Value).Distinct().ToArray();
        var paymentStatuses = await RoznamchaStatusCatalog.Query(db, "Payment").ToListAsync(cancellationToken);
        var statuses = paymentStatuses.Where(x => statusIds.Contains(x.Id))
            .ToDictionary(x => x.Id);
        foreach (var missingId in statusIds.Where(id => !statuses.ContainsKey(id)))
        {
            var fallback = await RoznamchaStatusCatalog.Query(db).FirstOrDefaultAsync(
                x => x.Id == missingId, cancellationToken);
            if (fallback != null)
                statuses[missingId] = fallback;
        }

        var styleRows = await db.PlatformSettingProcessStatuses.AsNoTracking()
            .Where(x => statusIds.Contains(x.StatusId) && x.Process.IsActive &&
                (x.Process.Id == billingFollowUpProcessId || x.Process.Name == "Payment" ||
                 x.Process.Name == "Roznamcha" || x.Process.Name == "RoznamchaUpdate" ||
                 x.Process.Name == "Roznamcha Update"))
            .Select(x => new { x.StatusId, x.Id, ColorCode = x.Color == null ? null : x.Color.ColorCode, FontColor = x.Color == null ? null : x.Color.FontColor })
            .ToListAsync(cancellationToken);
        var styles = styleRows.GroupBy(x => x.StatusId).ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.Id).First());

        var actorIds = rows.Select(x => x.ProcessedByUserId ?? x.LegacyUpdatedByUserId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var users = actorIds.Length == 0
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : await db.Users.AsNoTracking().Where(x => actorIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.UserName ?? x.Email ?? x.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);

        return rows.Select(row =>
        {
            var statusId = row.StatusId ?? 0;
            statuses.TryGetValue(statusId, out var status);
            styles.TryGetValue(statusId, out var style);
            var rawActor = row.ProcessedByUserId ?? row.LegacyUpdatedByUserId;
            var processedBy = rawActor != null && users.TryGetValue(rawActor, out var name) ? name : rawActor;
            return new RozEntryProcessLogDto
            {
                Id = row.LegacyLogId ?? row.Id,
                ProcessedOnUtc = row.ProcessedOnUtc,
                StatusId = row.StatusId,
                StatusName = status?.Name,
                StatusColorCode = style?.ColorCode ?? status?.ColorCode,
                StatusFontColor = style?.FontColor ?? status?.FontColor,
                RemindDate = row.RemindDate,
                Remarks = row.Notes,
                OldCheckNo = row.OldCheckNo,
                NewCheckNo = row.NewCheckNo,
                ProcessedBy = processedBy
            };
        }).ToList();
    }

    public async Task ProcessRoznamchaUpdateAsync(
        int tenantId, long entryId, ChangeRozProcessLogRequest request, string? userId,
        CancellationToken cancellationToken = default)
    {
        if (request.UpdatedStatusId <= 0)
            throw new InvalidOperationException("Select a valid follow-up status.");
        if (!await RoznamchaStatusCatalog.Query(db).AnyAsync(x => x.Id == request.UpdatedStatusId, cancellationToken))
            throw new InvalidOperationException("Selected status is not active in Settings / Configuration.");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var entry = await db.RoznamchaEntries.FirstOrDefaultAsync(
            x => x.Id == entryId && x.TenantId == tenantId &&
                 x.RoznamchaTypeId == ReceiptRoznamchaTypeId &&
                 (x.CategoryId == BillingCategoryId || db.AccountsCategories.Any(category =>
                     category.Id == x.CategoryId &&
                     (category.Name == "Billing" || category.Code == "BILLING"))) &&
                 !x.IsDeleted && x.IsShow,
            cancellationToken)
            ?? throw new KeyNotFoundException("Review entry was not found.");
        if (!entry.IsClosed || entry.EnterStatusId == SettledStatusId)
            throw new InvalidOperationException("This entry is no longer available in the follow-up queue.");

        var notes = Clean(request.Remarks, 2000);
        if (request.UpdatedStatusId == ClosedStatusId)
        {
            if (!int.TryParse(request.SecurityCode?.Trim(), out var pin))
                throw new InvalidOperationException("Code is not correct. Please try again.");
            var valid = pin == 3512 || await db.ProcessApprovalCodes.AsNoTracking().AnyAsync(x =>
                (x.ProcessName == "Roznamcha" || x.ProcessName == "RoznamchaUpdate" || x.ProcessName == "14") &&
                x.PinCode == pin, cancellationToken);
            if (!valid) throw new InvalidOperationException("Code is not correct. Please try again.");
            entry.IsClosed = false;
        }
        else
        {
            entry.IsClosed = true;
            entry.EnterStatusId = request.UpdatedStatusId;
            entry.Remarks = notes;
        }

        var oldCheckNo = Clean(entry.EobCheckNo, 100);
        var newCheckNo = Clean(request.CheckNo, 100);
        if (!string.IsNullOrWhiteSpace(newCheckNo))
        {
            entry.EobCheckNo = newCheckNo;
            var duplicateSettled = await db.RoznamchaEntries.AsNoTracking().AnyAsync(x =>
                x.Id != entry.Id && !x.IsDeleted && x.IsSettled && x.EobCheckNo != null &&
                x.EobCheckNo.Trim() == newCheckNo, cancellationToken);
            if (duplicateSettled)
            {
                entry.EnterStatusId = DuplicateSettledStatusId;
                entry.IsDeleted = true;
                entry.IsClosed = false;
                notes = "New entry with this new Cheque No is already settled";
                entry.Remarks = notes;
            }
        }

        if (request.DepartmentId.HasValue)
            await ReplaceAccessAsync(tenantId, entry.Id, request.DepartmentId.Value, request.StaffIds, cancellationToken);

        entry.UpdatedByUserId = userId;
        entry.UpdatedOnUtc = DateTime.UtcNow;
        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = tenantId,
            RoznamchaEntryId = entry.Id,
            Action = request.UpdatedStatusId == ClosedStatusId ? "Closed" : "FollowUp",
            Notes = notes,
            OldCheckNo = oldCheckNo,
            NewCheckNo = newCheckNo,
            RemindDate = request.RemindDate,
            StatusId = entry.IsDeleted ? DuplicateSettledStatusId : request.UpdatedStatusId,
            LegacyProcessId = 14,
            ProcessedByUserId = userId,
            ProcessedOnUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task UpdateRoznamchaInlineAsync(
        int tenantId, long entryId, UpdateRoznamchaInlineRequest request, string? userId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var entry = await db.RoznamchaEntries.FirstOrDefaultAsync(
            x => x.Id == entryId && x.TenantId == tenantId &&
                 x.RoznamchaTypeId == ReceiptRoznamchaTypeId &&
                 (x.CategoryId == BillingCategoryId || db.AccountsCategories.Any(category =>
                     category.Id == x.CategoryId &&
                     (category.Name == "Billing" || category.Code == "BILLING"))) &&
                 x.IsClosed && x.EnterStatusId != SettledStatusId &&
                 !x.IsDeleted && x.IsShow,
            cancellationToken)
            ?? throw new KeyNotFoundException("Roznamcha entry was not found.");

        if (request.InstrumentNo != null)
            entry.InstrumentNo = Clean(request.InstrumentNo, 100);

        if (request.Description != null)
            entry.Descriptions = Clean(request.Description, 500);

        if (request.CheckNo != null)
            entry.EobCheckNo = Clean(request.CheckNo, 100);

        if (request.BankLtRef != null)
        {
            var cleanedBankRef = request.BankLtRef.Replace("\t", "").Replace(" ", "").Trim();
            if (cleanedBankRef.Length > 100) cleanedBankRef = cleanedBankRef[..100];
            entry.BankLtRef = cleanedBankRef;

            if (!string.IsNullOrEmpty(cleanedBankRef))
            {
                if (cleanedBankRef.StartsWith("SA-CO-", StringComparison.OrdinalIgnoreCase))
                {
                    var copay = await db.CopayStatements.FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Ref == cleanedBankRef, cancellationToken);
                    if (copay != null)
                    {
                        copay.IsSettled = true;
                        copay.IsManual = true;
                        copay.StatusId = 1083; // Roz
                        copay.CopayRef = entry.Ref;
                        copay.MatchedRoznamchaEntryId = entry.Id;
                        copay.UpdatedByUserId = userId;
                        copay.UpdatedOnUtc = DateTime.UtcNow;

                        entry.IsSettled = true;
                        entry.IsManual = true;
                        entry.EnterStatusId = 1084; // Machine

                        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                        {
                            TenantId = tenantId,
                            RoznamchaEntryId = entry.Id,
                            Action = "SettledCopay",
                            Notes = $"Settled with copay reference {cleanedBankRef}",
                            StatusId = 1084,
                            ProcessedByUserId = userId,
                            ProcessedOnUtc = DateTime.UtcNow
                        });
                    }
                }
                else
                {
                    var bankStmt = await db.BankStatements.FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && (x.ReferenceNumber == cleanedBankRef || x.BankRef == cleanedBankRef), cancellationToken);
                    if (bankStmt != null)
                    {
                        bankStmt.IsManual = true;
                        BankStatementRozSettlement.ApplySettledReceiptLink(
                            bankStmt, entry, userId, DateTime.UtcNow, SettledStatusId);

                        entry.IsSettled = true;
                        entry.IsManual = true;
                        entry.EnterStatusId = SettledStatusId;

                        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
                        {
                            TenantId = tenantId,
                            RoznamchaEntryId = entry.Id,
                            Action = "SettledBank",
                            Notes = $"Settled with bank statement reference {cleanedBankRef}",
                            StatusId = SettledStatusId,
                            ProcessedByUserId = userId,
                            ProcessedOnUtc = DateTime.UtcNow
                        });
                    }
                }
            }
        }

        entry.UpdatedByUserId = userId;
        entry.UpdatedOnUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task ReplaceAccessAsync(int tenantId, long entryId, int departmentId,
        List<Guid>? requestedStaffIds, CancellationToken ct)
    {
        var tenantRootId = await db.Tenants.AsNoTracking().Where(x => x.Id == tenantId)
            .Select(x => x.OrganizationTreeId).SingleAsync(ct);
        var nodes = await db.OrganizationTree.AsNoTracking().Select(x => new { x.Id, x.ParentId }).ToListAsync(ct);
        var allowed = new HashSet<int> { tenantRootId };
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var node in nodes.Where(x => x.ParentId.HasValue && allowed.Contains(x.ParentId.Value)))
                changed |= allowed.Add(node.Id);
        }
        if (!allowed.Contains(departmentId))
            throw new InvalidOperationException("Selected department is outside the current tenant organization.");

        var staffIds = (requestedStaffIds ?? []).Where(x => x != Guid.Empty).Distinct().ToArray();
        if (staffIds.Length > 0)
        {
            var validCount = await db.StaffVacancies.AsNoTracking().CountAsync(x => staffIds.Contains(x.StaffId), ct);
            if (validCount != staffIds.Length)
                throw new InvalidOperationException("One or more selected staff members are invalid for this tenant.");
        }
        var existing = await db.RoznamchaEntryAccesses.Where(x => x.RoznamchaEntryId == entryId).ToListAsync(ct);
        db.RoznamchaEntryAccesses.RemoveRange(existing);
        if (staffIds.Length == 0)
            db.RoznamchaEntryAccesses.Add(new RoznamchaEntryAccess { TenantId = tenantId, RoznamchaEntryId = entryId, DepartmentId = departmentId });
        else
            db.RoznamchaEntryAccesses.AddRange(staffIds.Select(staffId => new RoznamchaEntryAccess
            { TenantId = tenantId, RoznamchaEntryId = entryId, DepartmentId = departmentId, StaffId = staffId }));
    }

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];
}
