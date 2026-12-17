using System.Globalization;
using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class PayableReceivableService(
    ApplicationDbContext db,
    ICurrentUserService current,
    IRoznamchaService roznamcha) : IPayableReceivableService
{
    public async Task<IReadOnlyList<RecurringTransactionDto>> ListAsync(string? kind, CancellationToken ct = default)
    {
        var normalized = NormalizeKind(kind, allowAll: true);
        var result = new List<RecurringTransactionDto>();
        if (normalized is "all" or "payable") result.AddRange(await PayableQuery().ToListAsync(ct));
        if (normalized is "all" or "receivable") result.AddRange(await ReceivableQuery().ToListAsync(ct));
        return result.OrderBy(x => x.DueDate).ThenBy(x => x.Id).ToList();
    }

    public Task<RecurringTransactionDto?> GetAsync(int id, string kind, CancellationToken ct = default) =>
        NormalizeKind(kind) == "payable"
            ? PayableQuery().FirstOrDefaultAsync(x => x.Id == id, ct)
            : ReceivableQuery().FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<RecurringTransactionDto> CreateAsync(CreateRecurringTransactionRequest request, CancellationToken ct = default)
    {
        var kind = NormalizeKind(request.Kind);
        await ValidateAsync(request, ct);
        if (kind == "payable")
        {
            var row = new ReminderPayable { TenantId = current.TenantId, CreatedByUserId = current.UserId };
            Apply(row, request);
            db.ReminderPayables.Add(row);
            await db.SaveChangesAsync(ct);
            if (string.IsNullOrWhiteSpace(row.Ref)) { row.Ref = $"PAY-{row.Id}"; await db.SaveChangesAsync(ct); }
            return await GetAsync(row.Id, kind, ct) ?? throw new InvalidOperationException("Saved payable could not be reloaded.");
        }
        else
        {
            var row = new ReminderReceivable { TenantId = current.TenantId, CreatedByUserId = current.UserId };
            Apply(row, request);
            db.ReminderReceivables.Add(row);
            await db.SaveChangesAsync(ct);
            if (string.IsNullOrWhiteSpace(row.Ref)) { row.Ref = $"REC-{row.Id}"; await db.SaveChangesAsync(ct); }
            return await GetAsync(row.Id, kind, ct) ?? throw new InvalidOperationException("Saved receivable could not be reloaded.");
        }
    }

    public async Task<RecurringTransactionDto> UpdateAsync(int id, CreateRecurringTransactionRequest request, CancellationToken ct = default)
    {
        var kind = NormalizeKind(request.Kind);
        await ValidateAsync(request, ct);
        if (kind == "payable")
        {
            var row = await db.ReminderPayables.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new KeyNotFoundException("Payable was not found.");
            Apply(row, request);
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        else
        {
            var row = await db.ReminderReceivables.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new KeyNotFoundException("Receivable was not found.");
            Apply(row, request);
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, kind, ct) ?? throw new InvalidOperationException("Updated recurring entry could not be reloaded.");
    }

    public async Task<RecurringTransactionDto> UpdateStatusAsync(int id, string kind, bool isInactive, CancellationToken ct = default)
    {
        kind = NormalizeKind(kind);
        if (kind == "payable")
        {
            var row = await db.ReminderPayables.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new KeyNotFoundException("Payable was not found.");
            row.IsInactive = isInactive;
            row.IsActive = !isInactive;
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        else
        {
            var row = await db.ReminderReceivables.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new KeyNotFoundException("Receivable was not found.");
            row.IsInactive = isInactive;
            row.IsActive = !isInactive;
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, kind, ct) ?? throw new InvalidOperationException("Updated recurring entry could not be reloaded.");
    }

    public async Task<RecurringTransactionDto> SettleAsync(int id, string kind, SettleRecurringTransactionRequest request, CancellationToken ct = default)
    {
        kind = NormalizeKind(kind);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var currentRow = await GetAsync(id, kind, ct) ?? throw new KeyNotFoundException("Recurring entry was not found.");
        if (currentRow.IsInactive) throw new InvalidOperationException("Inactive recurring entry cannot be settled.");
        if (currentRow.PaidOn.HasValue)
            throw new InvalidOperationException("This recurring entry is already paid. It cannot be posted twice.");
        var amount = request.Amount ?? currentRow.Amount;
        var fromAccountId = request.FromAccountId ?? currentRow.FromAccountId;
        var toAccountId = request.ToAccountId ?? currentRow.ToAccountId;
        var categoryId = request.CategoryId ?? currentRow.CategoryId;
        var toCategoryId = request.ToCategoryId ?? currentRow.ToCategoryId;
        var currencyId = request.CurrencyId ?? currentRow.CurrencyId;
        var transactionTypeId = request.TransactionTypeId ?? currentRow.TransactionTypeId ?? (kind == "payable" ? 1 : 2);
        if (amount <= 0)
            throw new InvalidOperationException("A positive amount is required before settlement.");
        var settledOn = request.PaidOn ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var remarksAtSettle = Clean(request.Remarks, 2000) ?? currentRow.Remarks;
        var libraryDocumentIds = request.LibraryDocumentIds?.Where(x => x > 0).Distinct().ToList() ?? [];
        if (libraryDocumentIds.Count == 0 && !string.IsNullOrWhiteSpace(currentRow.Attachment))
            libraryDocumentIds = await ResolveLibraryIdsFromAttachmentAsync(currentRow.Attachment, ct);
        if (!currentRow.IsNotRoznamcha)
        {
            if (!fromAccountId.HasValue || !toAccountId.HasValue)
                throw new InvalidOperationException("From and To accounts are required before settlement.");
            if (fromAccountId == toAccountId)
                throw new InvalidOperationException("From and To accounts cannot be the same.");
            await roznamcha.CreateAsync(kind == "payable" ? 1 : 2, new SaveRoznamchaEntryRequest
            {
                CategoryId = categoryId,
                FromAccountId = fromAccountId.Value,
                ToAccountId = toAccountId.Value,
                TransactionTypeId = transactionTypeId,
                TransactionModeId = request.TransactionModeId,
                CurrencyId = currencyId,
                Description = string.IsNullOrWhiteSpace(remarksAtSettle)
                    ? $"Recurring {kind}: {currentRow.ReferenceNo}"
                    : remarksAtSettle,
                Amount = amount,
                TransactionDate = settledOn,
                Remarks = remarksAtSettle,
                IsFromLibrary = libraryDocumentIds.Count > 0,
                LibraryDocumentIds = libraryDocumentIds,
                // Legacy reminder settlement posts the voucher to Roznamcha. Bank
                // reconciliation is a separate operation and is the only place
                // that may mark the voucher as bank-settled.
                IsSettled = false
            }, ct);
        }

        if (kind == "payable")
        {
            var row = await db.ReminderPayables.FirstAsync(x => x.Id == id, ct);
            row.CategoryId = categoryId;
            row.FromAccountId = fromAccountId;
            row.ToCategoryId = toCategoryId;
            row.ToAccountId = toAccountId;
            row.TransTypeId = transactionTypeId;
            row.CurrencyId = currencyId;
            row.Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
            row.LastPaidDate = settledOn;
            row.PaidOn = settledOn;
            row.Remarks = remarksAtSettle;
            // Attachments belong on the posted roznamcha voucher, not the reminder row.
            row.Attachment = null;
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        else
        {
            var row = await db.ReminderReceivables.FirstAsync(x => x.Id == id, ct);
            row.CategoryId = categoryId;
            row.FromAccountId = fromAccountId;
            row.ToCategoryId = toCategoryId;
            row.ToAccountId = toAccountId;
            row.TransTypeId = transactionTypeId;
            row.CurrencyId = currencyId;
            row.Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
            row.LastPaidDate = settledOn;
            row.PaidOn = settledOn;
            row.Remarks = remarksAtSettle;
            row.Attachment = null;
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);

        string? generateNextWarning = null;
        int? nextGeneratedCycleId = null;
        var shouldGenerateNext = request.GenerateNext
            || (kind is "payable" or "receivable" && await CanGenerateNextCycleAsync(currentRow, ct));
        if (shouldGenerateNext && currentRow.DueDate.HasValue && currentRow.FrequencyId.HasValue)
        {
            try
            {
                // Snapshot before PaidOn was set; open-cycle queries exclude settled rows.
                var next = await GenerateNextInternalAsync(currentRow, kind, ct, remarksAtSettle, settledOn);
                nextGeneratedCycleId = next.Id;
            }
            catch (InvalidOperationException ex)
            {
                generateNextWarning = ex.Message;
            }
        }

        await transaction.CommitAsync(ct);

        var settled = await GetByIdAsync(id, kind, ct)
            ?? throw new InvalidOperationException("Settled recurring entry could not be reloaded.");
        settled.GenerateNextWarning = generateNextWarning;
        settled.NextGeneratedCycleId = nextGeneratedCycleId;
        return settled;
        });
    }

    public async Task<RecurringTransactionDto> GenerateNextAsync(int id, string kind, CancellationToken ct = default)
    {
        kind = NormalizeKind(kind);
        var source = await GetByIdAsync(id, kind, ct)
            ?? throw new KeyNotFoundException("Recurring entry was not found.");
        return await GenerateNextInternalAsync(source, kind, ct);
    }

    private Task<RecurringTransactionDto?> GetByIdAsync(int id, string kind, CancellationToken ct) =>
        kind == "payable"
            ? PayableQuery(includeOpenOnly: false).FirstOrDefaultAsync(x => x.Id == id, ct)
            : ReceivableQuery(includeOpenOnly: false).FirstOrDefaultAsync(x => x.Id == id, ct);

    private async Task<RecurringTransactionDto> GenerateNextInternalAsync(
        RecurringTransactionDto source,
        string kind,
        CancellationToken ct,
        string? remarksAtSettle = null,
        DateOnly? lastPaidFromSettlement = null)
    {
        var id = source.Id;
        if (!source.DueDate.HasValue) throw new InvalidOperationException("Due date is required to generate the next entry.");
        var months = await ResolveFrequencyMonthsAsync(source, ct);
        var nextDue = source.DueDate.Value.AddMonths(months);
        var asBilled = await IsAsBilledInvoiceTypeAsync(source.InvoiceTypeId, ct);
        var nextAmount = asBilled ? 0m : source.Amount;
        var remarksBasis = !string.IsNullOrWhiteSpace(remarksAtSettle) ? remarksAtSettle : source.Remarks;
        var nextRemarks = RollPeriodText(remarksBasis, source.DueDate.Value, nextDue);

        // A tenant can have several recurring bills with the same accounts and due
        // date (for example Nayatel and Lal Tech internet bills).  Account/date alone
        // does not identify a recurring series.  Include the rolled description so
        // one bill cannot suppress the next cycle of another bill.
        var duplicateExists = kind == "payable"
            ? await db.ReminderPayables.AsNoTracking().AnyAsync(x =>
                x.TenantId == current.TenantId && x.Id != id && x.PaidOn == null &&
                x.DueDate == nextDue &&
                x.FromAccountId == source.FromAccountId && x.ToAccountId == source.ToAccountId &&
                x.FrequencyTypeId == source.FrequencyId && x.Remarks == nextRemarks &&
                (asBilled || x.Amount == nextAmount), ct)
            : await db.ReminderReceivables.AsNoTracking().AnyAsync(x =>
                x.TenantId == current.TenantId && x.Id != id && x.PaidOn == null &&
                x.DueDate == nextDue &&
                x.FromAccountId == source.FromAccountId && x.ToAccountId == source.ToAccountId &&
                x.FrequencyTypeId == source.FrequencyId && x.Remarks == nextRemarks &&
                (asBilled || x.Amount == nextAmount), ct);
        if (duplicateExists)
            throw new InvalidOperationException("The next recurring cycle already exists.");

        var created = await CreateAsync(new CreateRecurringTransactionRequest
        {
            Kind = kind,
            ReferenceNo = null,
            AccountTypeId = source.AccountTypeId,
            TypeId = source.TypeId,
            InvoiceTypeId = source.InvoiceTypeId,
            CategoryId = source.CategoryId,
            FromAccountId = source.FromAccountId,
            ToCategoryId = source.ToCategoryId,
            ToAccountId = source.ToAccountId,
            FrequencyId = source.FrequencyId,
            TransactionTypeId = source.TransactionTypeId ?? (kind == "payable" ? 1 : 2),
            DueDate = nextDue,
            ReminderDays = source.ReminderDays,
            Amount = nextAmount,
            CurrencyId = source.CurrencyId,
            StatusId = source.StatusId,
            LastPaidDate = lastPaidFromSettlement,
            PaidOn = null,
            Attachment = null,
            Remarks = nextRemarks,
            IsNotRoznamcha = source.IsNotRoznamcha
        }, ct);
        return created;
    }

    private async Task<bool> CanGenerateNextCycleAsync(RecurringTransactionDto source, CancellationToken ct)
    {
        if (!source.FrequencyId.HasValue)
            return false;
        try
        {
            _ = await ResolveFrequencyMonthsAsync(source, ct);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private async Task<int> ResolveFrequencyMonthsAsync(RecurringTransactionDto source, CancellationToken ct)
    {
        var frequencyLabel = (source.Frequency ?? string.Empty).Trim().ToUpperInvariant();
        if (source.FrequencyId.HasValue)
        {
            var frequency = await db.FrequencyTypes.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == source.FrequencyId.Value, ct);
            if (frequency != null)
            {
                var code = (frequency.Code ?? frequency.Name ?? string.Empty).Trim().ToUpperInvariant();
                if (code is "ONE_TIME" or "ONE TIME" or "ONETIME")
                    throw new InvalidOperationException("One-time reminders cannot generate the next cycle.");
                if (code is "PM" or "PD" or "MONTHLY" or "PER MONTH")
                    return 1;
                if (code is "PQ" or "QUARTERLY")
                    return 3;
                if (code is "PY" or "YEARLY" or "ANNUALLY" or "PER YEAR")
                    return 12;
                frequencyLabel = code;
            }
        }

        return source.FrequencyId switch
        {
            2 or 12 or 655 => 1,
            9 => 3,
            1 or 10 => 12,
            _ => frequencyLabel switch
            {
                "MONTHLY" or "PER MONTH" or "PM" => 1,
                "QUARTERLY" or "PQ" => 3,
                "YEARLY" or "ANNUALLY" or "PER YEAR" or "PY" => 12,
                _ => throw new InvalidOperationException("Only monthly, quarterly and yearly frequencies can generate the next entry.")
            }
        };
    }

    private async Task<bool> IsAsBilledInvoiceTypeAsync(int? invoiceTypeId, CancellationToken ct)
    {
        if (!invoiceTypeId.HasValue)
            return false;
        if (invoiceTypeId.Value == 2)
            return true;

        var code = await db.AppLookupValues.AsNoTracking()
            .Where(x => x.LookupValueId == invoiceTypeId.Value)
            .Select(x => x.ValueCode)
            .FirstOrDefaultAsync(ct);
        return string.Equals(code, "AS_BILLED", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ValidateAsync(CreateRecurringTransactionRequest request, CancellationToken ct)
    {
        if (request.Amount < 0) throw new InvalidOperationException("Amount cannot be negative.");
        if (request.ReminderDays is < 0 or > 3650) throw new InvalidOperationException("Reminder days must be between 0 and 3650.");
        var ids = new[] { request.FromAccountId, request.ToAccountId }.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        if (ids.Count > 0 && await db.AccountsChartAccounts.AsNoTracking().CountAsync(x => ids.Contains(x.Id) && x.IsActive, ct) != ids.Count)
            throw new InvalidOperationException("One or more selected accounts are invalid or inactive.");
        if (request.FromAccountId.HasValue && request.FromAccountId == request.ToAccountId)
            throw new InvalidOperationException("From and To accounts cannot be the same.");
    }

    private IQueryable<RecurringTransactionDto> PayableQuery(bool includeOpenOnly = true)
    {
        var rows = db.ReminderPayables.AsNoTracking().AsQueryable();
        if (includeOpenOnly)
            rows = rows.Where(row => row.PaidOn == null && row.IsActive && !row.IsInactive);
        return ProjectPayables(rows);
    }

    private IQueryable<RecurringTransactionDto> ReceivableQuery(bool includeOpenOnly = true)
    {
        var rows = db.ReminderReceivables.AsNoTracking().AsQueryable();
        if (includeOpenOnly)
            rows = rows.Where(row => row.PaidOn == null && row.IsActive && !row.IsInactive);
        return ProjectReceivables(rows);
    }

    private IQueryable<RecurringTransactionDto> ProjectPayables(IQueryable<ReminderPayable> rows) =>
        from row in rows
        join frequency in db.FrequencyTypes.AsNoTracking() on row.FrequencyTypeId equals frequency.Id into frequencies
        from frequency in frequencies.DefaultIfEmpty()
        select new RecurringTransactionDto
        {
            Id = row.Id, Kind = "payable", ReferenceNo = row.Ref, AccountTypeId = row.AccountTypeId,
            TypeId = row.ReminderTypeId, InvoiceTypeId = row.InvoiceTypeId, CategoryId = row.CategoryId,
            FromAccountId = row.FromAccountId, ToCategoryId = row.ToCategoryId, ToAccountId = row.ToAccountId,
            FrequencyId = row.FrequencyTypeId, TransactionTypeId = row.TransTypeId, Frequency = frequency == null ? null : frequency.Name,
            DueDate = row.DueDate, LastPaidDate = row.LastPaidDate, PaidOn = row.PaidOn,
            RemindDate = row.RemindDate, ReminderDays = row.RemindDay ?? 0, Amount = row.Amount,
            CurrencyId = row.CurrencyId, StatusId = row.StatusId, Attachment = row.Attachment, Remarks = row.Remarks,
            IsInactive = row.IsInactive || !row.IsActive, IsNotRoznamcha = row.IsNotRoznamcha
        };

    private IQueryable<RecurringTransactionDto> ProjectReceivables(IQueryable<ReminderReceivable> rows) =>
        from row in rows
        join frequency in db.FrequencyTypes.AsNoTracking() on row.FrequencyTypeId equals frequency.Id into frequencies
        from frequency in frequencies.DefaultIfEmpty()
        select new RecurringTransactionDto
        {
            Id = row.Id, Kind = "receivable", ReferenceNo = row.Ref, AccountTypeId = row.AccountTypeId,
            TypeId = row.ReminderTypeId, InvoiceTypeId = row.InvoiceTypeId, CategoryId = row.CategoryId,
            FromAccountId = row.FromAccountId, ToCategoryId = row.ToCategoryId, ToAccountId = row.ToAccountId,
            FrequencyId = row.FrequencyTypeId, TransactionTypeId = row.TransTypeId, Frequency = frequency == null ? null : frequency.Name,
            DueDate = row.DueDate, LastPaidDate = row.LastPaidDate, PaidOn = row.PaidOn,
            RemindDate = row.RemindDate, ReminderDays = row.RemindDay ?? 0, Amount = row.Amount,
            CurrencyId = row.CurrencyId, StatusId = row.StatusId, Attachment = row.Attachment, Remarks = row.Remarks,
            IsInactive = row.IsInactive || !row.IsActive, IsNotRoznamcha = row.IsNotRoznamcha
        };

    private static void Apply(ReminderPayable row, CreateRecurringTransactionRequest request)
    {
        row.Ref = Clean(request.ReferenceNo, 80);
        row.AccountTypeId = request.AccountTypeId;
        row.ReminderTypeId = request.TypeId;
        row.InvoiceTypeId = request.InvoiceTypeId;
        row.CategoryId = request.CategoryId;
        row.FromAccountId = request.FromAccountId;
        row.ToCategoryId = request.ToCategoryId;
        row.ToAccountId = request.ToAccountId;
        row.FrequencyTypeId = request.FrequencyId;
        row.TransTypeId = request.TransactionTypeId ?? 1;
        row.DueDate = request.DueDate;
        row.LastPaidDate = request.LastPaidDate;
        row.PaidOn = request.PaidOn;
        row.RemindDay = request.ReminderDays;
        row.RemindDate = request.DueDate?.AddDays(-request.ReminderDays);
        row.StatusId = request.StatusId;
        row.Amount = decimal.Round(request.Amount, 2);
        row.CurrencyId = request.CurrencyId;
        row.Attachment = Clean(request.Attachment, 500);
        row.Remarks = Clean(request.Remarks, 2000);
        row.IsInactive = request.IsInactive;
        row.IsActive = !request.IsInactive;
        row.IsNotRoznamcha = request.IsNotRoznamcha;
        row.InAlertRoznamcha = !request.IsNotRoznamcha;
    }

    private static void Apply(ReminderReceivable row, CreateRecurringTransactionRequest request)
    {
        row.Ref = Clean(request.ReferenceNo, 80);
        row.AccountTypeId = request.AccountTypeId;
        row.ReminderTypeId = request.TypeId;
        row.InvoiceTypeId = request.InvoiceTypeId;
        row.CategoryId = request.CategoryId;
        row.FromAccountId = request.FromAccountId;
        row.ToCategoryId = request.ToCategoryId;
        row.ToAccountId = request.ToAccountId;
        row.FrequencyTypeId = request.FrequencyId;
        row.TransTypeId = request.TransactionTypeId ?? 2;
        row.DueDate = request.DueDate;
        row.LastPaidDate = request.LastPaidDate;
        row.PaidOn = request.PaidOn;
        row.RemindDay = request.ReminderDays;
        row.RemindDate = request.DueDate?.AddDays(-request.ReminderDays);
        row.StatusId = request.StatusId;
        row.Amount = decimal.Round(request.Amount, 2);
        row.CurrencyId = request.CurrencyId;
        row.Attachment = Clean(request.Attachment, 500);
        row.Remarks = Clean(request.Remarks, 2000);
        row.IsInactive = request.IsInactive;
        row.IsActive = !request.IsInactive;
        row.IsNotRoznamcha = request.IsNotRoznamcha;
        row.AlertRoznamcha = !request.IsNotRoznamcha;
    }

    private static string NormalizeKind(string? kind, bool allowAll = false)
    {
        var value = (kind ?? (allowAll ? "all" : string.Empty)).Trim().ToLowerInvariant();
        if (value is "payable" or "receivable" || allowAll && value == "all") return value;
        throw new InvalidOperationException("Kind must be 'payable' or 'receivable'.");
    }

    private async Task<List<long>> ResolveLibraryIdsFromAttachmentAsync(string attachment, CancellationToken ct)
    {
        var tokens = attachment.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var ids = new List<long>();
        foreach (var token in tokens)
        {
            if (token.StartsWith("Doc-", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(token.AsSpan(4), out var docId) && docId > 0)
            {
                ids.Add(docId);
                continue;
            }

            var id = await db.LibraryDocuments.AsNoTracking()
                .Where(x => x.DocumentReference == token)
                .Select(x => x.Id)
                .FirstOrDefaultAsync(ct);
            if (id > 0) ids.Add(id);
        }

        return ids.Distinct().ToList();
    }

    private async Task<string?> BuildAttachmentFromLibraryIdsAsync(IReadOnlyList<long> libraryDocumentIds, CancellationToken ct)
    {
        if (libraryDocumentIds.Count == 0) return null;
        var refs = await db.LibraryDocuments.AsNoTracking()
            .Where(x => libraryDocumentIds.Contains(x.Id))
            .OrderBy(x => x.Id)
            .Select(x => x.DocumentReference ?? ("Doc-" + x.Id))
            .ToListAsync(ct);
        var combined = string.Join(", ", refs);
        return combined.Length <= 500 ? combined : combined[..500];
    }

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];

    private static string? RollPeriodText(string? value, DateOnly from, DateOnly to)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;

        var monthsToAdvance = ((to.Year - from.Year) * 12) + (to.Month - from.Month);
        if (monthsToAdvance <= 0) monthsToAdvance = 1;

        var rolled = RollLegacyMonthPeriodToken(value, monthsToAdvance);
        if (!string.Equals(rolled, value, StringComparison.Ordinal))
            return rolled;

        return value
            .Replace(from.ToString("MMMM yyyy"), to.ToString("MMMM yyyy"), StringComparison.OrdinalIgnoreCase)
            .Replace(from.ToString("MMM yyyy"), to.ToString("MMM yyyy"), StringComparison.OrdinalIgnoreCase)
            .Replace(from.ToString("MMM-yyyy"), to.ToString("MMM-yyyy"), StringComparison.OrdinalIgnoreCase)
            .Replace(from.ToString("MMM-yy"), to.ToString("MMM-yy"), StringComparison.OrdinalIgnoreCase)
            .Replace(from.ToString("MMM"), to.ToString("MMM"), StringComparison.OrdinalIgnoreCase)
            .Replace(from.ToString("yy"), to.ToString("yy"), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Advances legacy reminder period tokens such as "Oct-2026" / "Nov-26" embedded in remarks.
    /// DueDate may be later than the billed month; rolling must follow the remark text, not DueDate.
    /// </summary>
    private static string RollLegacyMonthPeriodToken(string value, int monthsToAdvance)
    {
        return System.Text.RegularExpressions.Regex.Replace(
            value,
            @"(?<prefix>\b(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[-/])(?<year>\d{2,4})\b",
            match =>
            {
                var monthToken = match.Groups["prefix"].Value.TrimEnd('-', '/');
                if (!TryParseMonthAbbreviation(monthToken, out var month))
                    return match.Value;

                var yearText = match.Groups["year"].Value;
                var year = yearText.Length == 2
                    ? 2000 + int.Parse(yearText, CultureInfo.InvariantCulture)
                    : int.Parse(yearText, CultureInfo.InvariantCulture);

                var periodStart = new DateOnly(year, month, 1).AddMonths(monthsToAdvance);
                var yearOut = yearText.Length == 2
                    ? periodStart.ToString("yy", CultureInfo.InvariantCulture)
                    : periodStart.ToString("yyyy", CultureInfo.InvariantCulture);
                return $"{periodStart:MMM}-{yearOut}";
            },
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static bool TryParseMonthAbbreviation(ReadOnlySpan<char> token, out int month)
    {
        month = 0;
        var key = token.ToString().ToUpperInvariant();
        return key switch
        {
            "JAN" => (month = 1) > 0,
            "FEB" => (month = 2) > 0,
            "MAR" => (month = 3) > 0,
            "APR" => (month = 4) > 0,
            "MAY" => (month = 5) > 0,
            "JUN" => (month = 6) > 0,
            "JUL" => (month = 7) > 0,
            "AUG" => (month = 8) > 0,
            "SEP" => (month = 9) > 0,
            "OCT" => (month = 10) > 0,
            "NOV" => (month = 11) > 0,
            "DEC" => (month = 12) > 0,
            _ => false
        };
    }
}
