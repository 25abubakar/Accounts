using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Services.Services;

public sealed class AccountCategoryService(ApplicationDbContext db, ICurrentUserService current) : IAccountCategoryService
{
    public async Task<IReadOnlyList<AccountCategoryTypeDto>> ListTypesAsync(CancellationToken ct = default) =>
        await db.AccountsCategoryTypes.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new AccountCategoryTypeDto { Id = x.Id, CategoryType = x.Name, IsActive = x.IsActive })
            .ToListAsync(ct);

    public async Task<AccountCategoryTypeDto> SaveTypeAsync(int? id, SaveAccountCategoryTypeRequest request, CancellationToken ct = default)
    {
        var name = Required(request.CategoryType, "Category type", 120);
        var duplicate = await db.AccountsCategoryTypes.AsNoTracking()
            .AnyAsync(x => x.Name == name && (!id.HasValue || x.Id != id.Value), ct);
        if (duplicate) throw new InvalidOperationException("Category type already exists.");

        AccountsCategoryType row;
        if (id.HasValue)
        {
            row = await db.AccountsCategoryTypes.FirstOrDefaultAsync(x => x.Id == id.Value, ct)
                ?? throw new KeyNotFoundException("Category type was not found.");
            row.Name = name;
            row.IsActive = request.IsActive;
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        else
        {
            row = new AccountsCategoryType
            {
                Name = name,
                IsActive = request.IsActive,
                CreatedByUserId = current.UserId
            };
            db.AccountsCategoryTypes.Add(row);
        }
        await db.SaveChangesAsync(ct);
        return new AccountCategoryTypeDto { Id = row.Id, CategoryType = row.Name, IsActive = row.IsActive };
    }

    public async Task DeleteTypeAsync(int id, CancellationToken ct = default)
    {
        var row = await db.AccountsCategoryTypes.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Category type was not found.");
        if (await db.AccountsCategories.AnyAsync(x => x.CategoryTypeId == id, ct))
            throw new InvalidOperationException("Category type cannot be deleted because categories use it.");
        db.AccountsCategoryTypes.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AccountCategoryDto>> ListAsync(CancellationToken ct = default) =>
        await SpListQuery.ExecAsync<AccountCategoryDto>(
            db,
            "EXEC dbo.usp_Accounts_CategoryList @TenantId",
            ct,
            SpListQuery.TenantId(current.TenantId));

    public Task<AccountCategoryDto?> GetAsync(int id, CancellationToken ct = default) =>
        CategoryQuery().FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<AccountCategoryDto> SaveAsync(int? id, SaveAccountCategoryRequest request, CancellationToken ct = default)
    {
        var name = Required(request.Name, "Category name", 120);
        var code = Required(request.Code, "Category code", 40).ToUpperInvariant();
        if (request.BudgetAmount < 0) throw new InvalidOperationException("Budget amount cannot be negative.");
        if (request.CategoryTypeId.HasValue && !await db.AccountsCategoryTypes.AnyAsync(x => x.Id == request.CategoryTypeId && x.IsActive, ct))
            throw new InvalidOperationException("Category type is invalid or inactive.");
        if (await db.AccountsCategories.AsNoTracking().AnyAsync(x => (x.Name == name || x.Code == code) && (!id.HasValue || x.Id != id.Value), ct))
            throw new InvalidOperationException("Category name or code already exists.");

        AccountsCategory row;
        if (id.HasValue)
        {
            row = await db.AccountsCategories.FirstOrDefaultAsync(x => x.Id == id.Value, ct)
                ?? throw new KeyNotFoundException("Account category was not found.");
            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
        }
        else
        {
            row = new AccountsCategory { TenantId = current.TenantId, CreatedByUserId = current.UserId };
            db.AccountsCategories.Add(row);
        }
        row.CategoryTypeId = request.CategoryTypeId;
        row.ReferenceNumber = Clean(request.ReferenceNo, 80);
        row.Name = name;
        row.Number = Clean(request.Number, 80);
        row.Code = code;
        row.BudgetAmount = decimal.Round(request.BudgetAmount, 2);
        if (request.UsedAmount < 0) throw new InvalidOperationException("Used amount cannot be negative.");
        row.UsedAmount = decimal.Round(request.UsedAmount, 2);
        row.BalanceAmount = decimal.Round(row.BudgetAmount - row.UsedAmount, 2);
        row.IsNotInReport = request.IsNotInReport;
        row.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);

        // Legacy-style Ref: LT-Cat-{Id} when not supplied.
        if (string.IsNullOrWhiteSpace(row.ReferenceNumber))
        {
            row.ReferenceNumber = $"LT-Cat-{row.Id}";
            await db.SaveChangesAsync(ct);
        }

        return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Saved category could not be reloaded.");
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var row = await db.AccountsCategories.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Account category was not found.");
        if (await db.AccountsChartAccounts.AnyAsync(x => x.CategoryId == id, ct) ||
            await db.RoznamchaEntries.AnyAsync(x => x.CategoryId == id, ct))
            throw new InvalidOperationException("Category cannot be deleted because accounts or transactions use it.");
        db.AccountsCategories.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    private IQueryable<AccountCategoryDto> CategoryQuery() =>
        from category in db.AccountsCategories.AsNoTracking()
        join type in db.AccountsCategoryTypes.AsNoTracking() on category.CategoryTypeId equals type.Id into typeRows
        from type in typeRows.DefaultIfEmpty()
        select new AccountCategoryDto
        {
            Id = category.Id,
            CategoryTypeId = category.CategoryTypeId,
            CategoryType = type == null ? null : type.Name,
            ReferenceNo = category.ReferenceNumber,
            Name = category.Name,
            Number = category.Number,
            Code = category.Code,
            BudgetAmount = category.BudgetAmount,
            UsedAmount = category.UsedAmount,
            BalanceAmount = category.BalanceAmount,
            IsNotInReport = category.IsNotInReport,
            IsActive = category.IsActive
        };

    private static string Required(string? value, string label, int max)
    {
        var result = value?.Trim();
        if (string.IsNullOrWhiteSpace(result)) throw new InvalidOperationException($"{label} is required.");
        return result.Length <= max ? result : result[..max];
    }

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];
}

public sealed class AccountService(
    ApplicationDbContext db,
    ICurrentUserService current,
    IReferenceGeneratorService references,
    IFileStorageService files) : IAccountService
{
    public Task<IReadOnlyList<AccountDto>> ListAsync(int? categoryId, int? parentId, bool activeOnly, CancellationToken ct = default) =>
        ExecChartListAsync(categoryId, parentId, activeOnly, mainOnly: false, ct);

    public Task<IReadOnlyList<AccountDto>> ListMainAsync(int? categoryId, CancellationToken ct = default) =>
        ExecChartListAsync(categoryId, parentId: null, activeOnly: true, mainOnly: true, ct);

    public Task<AccountDto?> GetAsync(int id, CancellationToken ct = default) =>
        AccountQuery().FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<IReadOnlyList<AccountDto>> ListSubAccountsAsync(int id, CancellationToken ct = default)
    {
        if (!await db.AccountsChartAccounts.AsNoTracking().AnyAsync(x => x.Id == id, ct))
            throw new KeyNotFoundException("Account was not found.");
        return await ExecChartListAsync(categoryId: null, parentId: id, activeOnly: false, mainOnly: false, ct);
    }

    private async Task<IReadOnlyList<AccountDto>> ExecChartListAsync(
        int? categoryId,
        int? parentId,
        bool activeOnly,
        bool mainOnly,
        CancellationToken ct) =>
        await SpListQuery.ExecAsync<AccountDto>(
            db,
            "EXEC dbo.usp_Accounts_ChartAccountList @TenantId, @CategoryId, @ParentId, @ActiveOnly, @MainOnly",
            ct,
            SpListQuery.TenantId(current.TenantId),
            SpListQuery.IntNullable("@CategoryId", categoryId),
            SpListQuery.IntNullable("@ParentId", parentId),
            SpListQuery.Bit("@ActiveOnly", activeOnly),
            SpListQuery.Bit("@MainOnly", mainOnly));

    public async Task<AccountDto> CreateAsync(SaveAccountRequest request, CancellationToken ct = default)
    {
        var name = RequiredName(request.AccountName);
        AccountsChartAccount? parent = null;
        AccountsCategory category;
        if (request.ParentId.HasValue)
        {
            parent = await db.AccountsChartAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.ParentId.Value, ct)
                ?? throw new InvalidOperationException("Parent account was not found.");
            if (!parent.CategoryId.HasValue) throw new InvalidOperationException("Parent account has no category.");
            category = await db.AccountsCategories.AsNoTracking().FirstAsync(x => x.Id == parent.CategoryId.Value, ct);
        }
        else
        {
            if (!request.CategoryId.HasValue) throw new InvalidOperationException("Category is required for a main account.");
            category = await db.AccountsCategories.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.CategoryId.Value && x.IsActive, ct)
                ?? throw new InvalidOperationException("Account category was not found or is inactive.");
        }

        if (await db.AccountsChartAccounts.AsNoTracking().AnyAsync(x => x.AccountName == name && x.ParentId == request.ParentId, ct))
            throw new InvalidOperationException("An account with this name already exists at the selected level.");

        var requestedCode = OptionalIdentifier(request.AccountCode, "Account code", 80);
        var code = requestedCode ?? (parent == null
            ? await references.MainAccountCodeAsync(current.TenantId, category.Code, ct)
            : await references.SubAccountCodeAsync(current.TenantId, parent.Id, parent.AccountCode ?? parent.AccountNumber, ct));
        var requestedAccountNo = OptionalIdentifier(request.AccountNo, "Account number", 50);
        var accountNo = requestedAccountNo ?? await references.AccountNumberAsync(current.TenantId, code, ct);
        if (await db.AccountsChartAccounts.AsNoTracking().AnyAsync(x => x.AccountNumber == accountNo, ct))
            throw new InvalidOperationException("Account number already exists.");
        var row = new AccountsChartAccount
        {
            TenantId = current.TenantId,
            CategoryId = category.Id,
            ParentId = parent?.Id,
            AccountName = name,
            AccountCode = code,
            AccountNumber = accountNo,
            AccountReference = await references.AccountReferenceAsync(current.TenantId, ct),
            CreatedByUserId = current.UserId,
            CreatedOnUtc = DateTime.UtcNow
        };
        ApplyMutable(row, request);
        db.AccountsChartAccounts.Add(row);
        await db.SaveChangesAsync(ct);
        return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Saved account could not be reloaded.");
    }

    public async Task<AccountDto> UpdateAsync(int id, SaveAccountRequest request, CancellationToken ct = default)
    {
        var row = await db.AccountsChartAccounts.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Account was not found.");
        var name = RequiredName(request.AccountName);
        if (await db.AccountsChartAccounts.AsNoTracking().AnyAsync(x => x.Id != id && x.ParentId == row.ParentId && x.AccountName == name, ct))
            throw new InvalidOperationException("An account with this name already exists at the selected level.");
        if (request.AccountNo != null)
        {
            var accountNo = OptionalIdentifier(request.AccountNo, "Account number", 50)
                ?? throw new InvalidOperationException("Account number cannot be blank.");
            // Imported legacy rows can share an account number. Preserve an unchanged
            // legacy value during edit, while still preventing users from introducing
            // a new duplicate through the normal account form.
            if (!string.Equals(row.AccountNumber, accountNo, StringComparison.OrdinalIgnoreCase) &&
                await db.AccountsChartAccounts.AsNoTracking().AnyAsync(x => x.Id != id && x.AccountNumber == accountNo, ct))
                throw new InvalidOperationException("Account number already exists.");
            row.AccountNumber = accountNo;
        }
        if (request.AccountCode != null)
        {
            row.AccountCode = OptionalIdentifier(request.AccountCode, "Account code", 80)
                ?? throw new InvalidOperationException("Account code cannot be blank.");
        }
        row.AccountName = name;
        ApplyMutable(row, request);
        row.UpdatedByUserId = current.UserId;
        row.UpdatedOnUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(row.Id, ct) ?? throw new InvalidOperationException("Updated account could not be reloaded.");
    }

    public async Task<AccountDto> SaveFilesAsync(
        int id,
        IFormFile? photo,
        IFormFile? attachment,
        CancellationToken ct = default)
    {
        if (photo == null && attachment == null)
            throw new InvalidOperationException("Select a photo or attachment to upload.");

        var row = await db.AccountsChartAccounts.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Account was not found.");
        var oldPhoto = row.Photo;
        var oldAttachment = row.Attachment;
        string? newPhoto = null;
        string? newAttachment = null;

        try
        {
            if (photo != null)
            {
                var extension = Path.GetExtension(photo.FileName);
                if (!new[] { ".png", ".jpg", ".jpeg", ".webp" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Photo must be an image file.");
                newPhoto = (await files.SaveAccountsFileAsync(current.TenantId, photo, ct)).StoredPath;
                row.Photo = newPhoto;
            }

            if (attachment != null)
            {
                newAttachment = (await files.SaveAccountsFileAsync(current.TenantId, attachment, ct)).StoredPath;
                row.Attachment = newAttachment;
            }

            row.UpdatedByUserId = current.UserId;
            row.UpdatedOnUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            if (newPhoto != null) await files.DeleteAccountsFileAsync(newPhoto, CancellationToken.None);
            if (newAttachment != null) await files.DeleteAccountsFileAsync(newAttachment, CancellationToken.None);
            throw;
        }

        if (newPhoto != null && oldPhoto != null)
            await files.DeleteAccountsFileAsync(oldPhoto, CancellationToken.None);
        if (newAttachment != null && oldAttachment != null)
            await files.DeleteAccountsFileAsync(oldAttachment, CancellationToken.None);

        return await GetAsync(id, ct) ?? throw new InvalidOperationException("Updated account could not be reloaded.");
    }

    public async Task<(Stream Stream, string ContentType, string FileName)?> OpenFileAsync(
        int id,
        string kind,
        CancellationToken ct = default)
    {
        var row = await db.AccountsChartAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Account was not found.");
        var normalized = kind.Trim().ToLowerInvariant();
        var path = normalized switch
        {
            "photo" => row.Photo,
            "attachment" => row.Attachment,
            _ => throw new InvalidOperationException("File type must be photo or attachment.")
        };
        return string.IsNullOrWhiteSpace(path) ? null : await files.OpenAccountsFileAsync(path, ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var row = await db.AccountsChartAccounts.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Account was not found.");
        if (await db.RoznamchaEntries.AnyAsync(x => x.FromAccountId == id || x.ToAccountId == id, ct))
            throw new InvalidOperationException("Account cannot be deleted because transactions already exist.");
        if (await db.AccountsChartAccounts.AnyAsync(x => x.ParentId == id, ct))
            throw new InvalidOperationException("Account cannot be deleted while it has subaccounts.");
        db.AccountsChartAccounts.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<AccountDto> UpdateBudgetAsync(int id, UpdateAccountBudgetRequest request, CancellationToken ct = default)
    {
        if (request.BudgetAmount < 0 || request.AccountLimit < 0)
            throw new InvalidOperationException("Budget and account limit cannot be negative.");
        var row = await db.AccountsChartAccounts.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Account was not found.");
        row.BudgetAmount = decimal.Round(request.BudgetAmount, 2);
        row.AccountLimit = decimal.Round(request.AccountLimit, 2);
        row.BalanceAmount = row.BudgetAmount - row.UsedAmount;
        row.UpdatedByUserId = current.UserId;
        row.UpdatedOnUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct) ?? throw new InvalidOperationException("Updated account could not be reloaded.");
    }

    public async Task<IReadOnlyList<AccountLedgerDto>> LedgerAsync(int id, DateOnly? from, DateOnly? to, bool hidden, CancellationToken ct = default)
    {
        var account = await db.AccountsChartAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Account was not found.");
        var isHiddenAccount = account.StatusId == 11 || !account.IsActive;

        // Legacy Sp_VgetCustomerLedger: vgetRoznamcha where isSHow IS NULL (grid isSHow = 1 excluded).
        // isLedger rows remain in the result; running balance skips deleted + isLedger.
        // Running balance is computed over full history, then @DateFrom/@DateTo filter is applied.
        var query = db.RoznamchaEntries.AsNoTracking()
            .Where(x => x.FromAccountId == id || x.ToAccountId == id);
        if (hidden)
        {
            if (!isHiddenAccount)
                query = query.Where(x => !x.IsShow);
        }
        else
        {
            // Legacy ledger: isSHow IS NULL. Copay/other use IsShow=0; Payment & Receipt list rows use IsShow=1 (same legacy NULL).
            query = query.Where(x =>
                x.RoznamchaTypeId == 1 || x.RoznamchaTypeId == 2
                    ? x.IsShow
                    : !x.IsShow);
        }

        var typeCodeMap = await db.AccountsRoznamchaTypes.AsNoTracking()
            .ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var typeNameMap = await db.AccountsRoznamchaTypes.AsNoTracking()
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var statusStyles = (await db.PlatformSettingProcessStatuses.AsNoTracking()
            .Select(x => new
            {
                ProcessName = x.Process.Name,
                x.StatusId,
                ColorCode = x.Color == null ? null : x.Color.ColorCode,
                FontColor = x.Color == null ? null : x.Color.FontColor,
            })
            .ToListAsync(ct))
            .ToDictionary(x => (x.ProcessName.ToUpperInvariant(), x.StatusId));

        // Resolve the complete ledger row in one SQL query. Besides removing the
        // previous DbContext concurrency failure, this avoids seven lookup
        // round-trips every time an account name is clicked from Payment (ROZ).
        var rows = await (
            from e in query
            join fromAccountRow in db.AccountsChartAccounts.AsNoTracking()
                on e.FromAccountId equals (int?)fromAccountRow.Id into fromAccounts
            from fromAccount in fromAccounts.DefaultIfEmpty()
            join toAccountRow in db.AccountsChartAccounts.AsNoTracking()
                on e.ToAccountId equals (int?)toAccountRow.Id into toAccounts
            from toAccount in toAccounts.DefaultIfEmpty()
            join categoryRow in db.AccountsCategories.AsNoTracking()
                on e.CategoryId equals (int?)categoryRow.Id into categories
            from category in categories.DefaultIfEmpty()
            join roznamchaTypeRow in db.AccountsRoznamchaTypes.AsNoTracking()
                on e.RoznamchaTypeId equals (int?)roznamchaTypeRow.Id into roznamchaTypes
            from roznamchaType in roznamchaTypes.DefaultIfEmpty()
            join transTypeRow in db.AccountsTransTypes.AsNoTracking()
                on e.TransTypeId equals (int?)transTypeRow.Id into transTypes
            from transType in transTypes.DefaultIfEmpty()
            join transModeRow in db.AccountsTransModes.AsNoTracking()
                on e.TransModeId equals (int?)transModeRow.Id into transModes
            from transMode in transModes.DefaultIfEmpty()
            join taxTypeRow in db.AccountsTaxTypes.AsNoTracking()
                on e.TaxTypeId equals (int?)taxTypeRow.Id into taxTypes
            from taxType in taxTypes.DefaultIfEmpty()
            join statusRow in db.PlatformSettingStatuses.AsNoTracking()
                on e.EnterStatusId equals (int?)statusRow.Id into statuses
            from status in statuses.DefaultIfEmpty()
            orderby e.TransDate, e.Id
            select new
            {
                e.Id,
                e.SNo,
                e.Ref,
                e.OldRef,
                e.TransDate,
                e.FromAccountId,
                e.ToAccountId,
                e.InstrumentDate,
                e.InstrumentNo,
                e.Descriptions,
                e.Amount,
                e.UsdAmount,
                e.Adjustment,
                e.IsShow,
                e.IsLedger,
                e.Attachment,
                e.Remarks,
                e.IsDeleted,
                e.Qty,
                e.Rate,
                e.TaxRate,
                e.TaxAmt,
                e.CreatedOnUtc,
                e.EnterStatusId,
                e.RoznamchaTypeId,
                Type = roznamchaType != null ? roznamchaType.Name : null,
                Category = category != null ? category.Name : null,
                FromAccountName = fromAccount != null ? fromAccount.AccountName : null,
                FromAccountNumber = fromAccount != null ? fromAccount.AccountNumber : null,
                ToAccountName = toAccount != null ? toAccount.AccountName : null,
                ToAccountNumber = toAccount != null ? toAccount.AccountNumber : null,
                TransType = transType != null ? transType.Name : null,
                TransMode = transMode != null ? transMode.Name : null,
                TaxType = taxType != null ? taxType.Name : null,
                StatusName = status != null ? status.Name : null
            }).ToListAsync(ct);

        decimal running = 0;
        decimal usdRunning = 0;
        var allLines = rows.Select(x =>
        {
            var amount = Math.Abs(x.Amount ?? 0);
            var usdAmount = Math.Abs(x.UsdAmount ?? 0);
            // Legacy columns: Credit when this account is To_AcctId, Debit when from_AccId.
            var credit = x.ToAccountId == id ? amount : 0;
            var debit = x.FromAccountId == id ? amount : 0;
            var usdCredit = x.ToAccountId == id ? usdAmount : 0;
            var usdDebit = x.FromAccountId == id ? usdAmount : 0;
            if (!x.IsDeleted && !x.IsLedger)
            {
                running += credit - debit;
                usdRunning += usdCredit - usdDebit;
            }
            string? processName = null;
            if (x.RoznamchaTypeId.HasValue && typeCodeMap.TryGetValue(x.RoznamchaTypeId.Value, out var typeCode))
            {
                var upper = typeCode?.ToUpperInvariant();
                processName = upper is "PAYMENT" or "RECEIPT"
                    ? upper
                    : typeNameMap.GetValueOrDefault(x.RoznamchaTypeId.Value)?.ToUpperInvariant();
            }

            var style = x.EnterStatusId.HasValue && processName != null
                ? statusStyles.GetValueOrDefault((processName, x.EnterStatusId.Value))
                : null;

            return new AccountLedgerDto
            {
                EntryId = x.Id,
                SNo = x.SNo,
                ReferenceNo = x.Ref,
                OldRef = x.OldRef,
                Type = x.Type,
                TransactionDate = x.TransDate,
                Category = x.Category,
                FromAcc = x.FromAccountName,
                FromAccNo = x.FromAccountNumber,
                ToAcct = x.ToAccountName,
                ToAcctNo = x.ToAccountNumber,
                TransType = x.TransType,
                TransMode = x.TransMode,
                InstrumentDate = x.InstrumentDate,
                InstrumentNo = x.InstrumentNo,
                Descriptions = x.Descriptions,
                OtherAccount = x.FromAccountId == id ? x.ToAccountName : x.FromAccountName,
                Debit = debit,
                Credit = credit,
                RunningBalance = running,
                UsdCredit = usdCredit,
                UsdDebit = usdDebit,
                UsdRunningBalance = usdRunning,
                IsHidden = !x.IsShow,
                Attachment = x.Attachment,
                Remarks = x.Remarks,
                StatusName = x.StatusName,
                StatusColorCode = style?.ColorCode,
                StatusFontColor = style?.FontColor,
                IsDeleted = x.IsDeleted,
                Quantity = x.Qty,
                Rate = x.Rate,
                TaxType = x.TaxType,
                TaxRate = x.TaxRate,
                TaxAmt = x.TaxAmt,
                Adjustment = x.Adjustment,
                CreatedDate = x.CreatedOnUtc
            };
        }).ToList();

        IEnumerable<AccountLedgerDto> filtered = allLines;
        if (from.HasValue) filtered = filtered.Where(x => x.TransactionDate >= from.Value);
        if (to.HasValue) filtered = filtered.Where(x => x.TransactionDate <= to.Value);
        return filtered.ToList();
    }

    public async Task<AccountLedgerWorkspaceDto> LedgerWorkspaceAsync(int id, DateOnly? from, DateOnly? to, bool hidden, CancellationToken ct = default)
    {
        // EF Core DbContext does not support concurrent operations. Loading these
        // sequentially is reliable; LedgerAsync itself is now a single joined query.
        var account = await GetAsync(id, ct) ?? throw new KeyNotFoundException("Account was not found.");
        var lines = await LedgerAsync(id, from, to, hidden, ct);
        return new AccountLedgerWorkspaceDto
        {
            Account = account,
            Lines = lines
        };
    }

    public async Task<IReadOnlyList<HiddenCategoryRowDto>> ListHiddenCategoriesAsync(CancellationToken ct = default)
    {
        var categories = await db.AccountsCategories.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.Name)
            .ToListAsync(ct);

        var hiddenAccountsByCat = await db.AccountsChartAccounts.AsNoTracking()
            .Where(a => (a.StatusId == 11 || !a.IsActive) && a.CategoryId.HasValue)
            .GroupBy(a => a.CategoryId!.Value)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.CategoryId, g => g.Count, ct);

        var totalAccountsByCat = await db.AccountsChartAccounts.AsNoTracking()
            .Where(a => a.CategoryId.HasValue)
            .GroupBy(a => a.CategoryId!.Value)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.CategoryId, g => g.Count, ct);

        return categories.Select(c => new HiddenCategoryRowDto
        {
            Id = c.Id,
            CategoryName = c.Name,
            CategoryCode = c.Code,
            HiddenAccountsCount = hiddenAccountsByCat.TryGetValue(c.Id, out var hc) ? hc : 0,
            TotalAccountsCount = totalAccountsByCat.TryGetValue(c.Id, out var tc) ? tc : 0
        }).ToList();
    }

    public async Task<IReadOnlyList<HiddenAccountRowDto>> ListHiddenAccountsAsync(int? categoryId, int? parentAccountId, CancellationToken ct = default)
    {
        var query = db.AccountsChartAccounts.AsNoTracking();

        if (parentAccountId.HasValue)
        {
            query = query.Where(x => x.Id == parentAccountId.Value || x.ParentId == parentAccountId.Value);
        }
        else
        {
            if (categoryId.HasValue)
                query = query.Where(x => x.CategoryId == categoryId.Value);

            query = query.Where(x => x.ParentId == null && (x.StatusId == 11 || !x.IsActive));
        }

        var list = await (
            from a in query
            join c in db.AccountsCategories.AsNoTracking() on a.CategoryId equals c.Id into catRows
            from c in catRows.DefaultIfEmpty()
            orderby a.AccountName
            select new
            {
                Account = a,
                CategoryName = c != null ? c.Name : null,
                SubAccountsCount = db.AccountsChartAccounts.Count(sub => sub.ParentId == a.Id)
            }).ToListAsync(ct);

        return list.Select(x => new HiddenAccountRowDto
        {
            Id = x.Account.Id,
            AccountNumber = x.Account.AccountNumber,
            AccountName = x.Account.AccountName,
            AccountCode = x.Account.AccountCode,
            AccountReference = x.Account.AccountReference,
            CategoryId = x.Account.CategoryId,
            CategoryName = x.CategoryName,
            ParentId = x.Account.ParentId,
            HasSubAccounts = x.SubAccountsCount > 0,
            SubAccountsCount = x.SubAccountsCount,
            BalanceAmount = x.Account.BalanceAmount,
            StatusId = x.Account.StatusId,
            IsActive = x.Account.IsActive
        }).ToList();
    }

    public Task<IReadOnlyList<AccountLedgerDto>> GetHiddenAccountLedgerAsync(int accountId, DateOnly? from, DateOnly? to, CancellationToken ct = default) =>
        LedgerAsync(accountId, from, to, hidden: true, ct);

    public async Task TransferHiddenEntryAsync(HiddenLedgerTransferRequest request, CancellationToken ct = default)
    {
        var entry = await db.RoznamchaEntries.FirstOrDefaultAsync(x => x.Id == request.EntryId && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Roznamcha entry was not found.");

        var targetAccount = await db.AccountsChartAccounts.FirstOrDefaultAsync(x => x.Id == request.TransferAccountId, ct)
            ?? throw new InvalidOperationException("Transfer target account was not found.");

        var side = (request.TransferSide ?? "to").Trim().ToLowerInvariant();
        if (side == "from")
        {
            entry.FromAccountId = request.TransferAccountId;
            if (targetAccount.CategoryId.HasValue)
                entry.CategoryId = targetAccount.CategoryId.Value;
        }
        else if (side == "to")
        {
            entry.ToAccountId = request.TransferAccountId;
        }
        else
        {
            throw new InvalidOperationException("transferSide must be 'from' or 'to'.");
        }

        if (entry.FromAccountId == entry.ToAccountId)
            throw new InvalidOperationException("Cannot transfer both sides of a transaction to the same account.");

        if (request.UnhideEntry)
        {
            entry.IsShow = true; // Parity with Old Software data.isSHow = null
        }

        entry.UpdatedByUserId = current.UserId;
        entry.UpdatedOnUtc = DateTime.UtcNow;

        db.RoznamchaEntryProcessLogs.Add(new RoznamchaEntryProcessLog
        {
            TenantId = entry.TenantId,
            RoznamchaEntryId = entry.Id,
            Action = $"Transferred ({side}) to Acct #{targetAccount.AccountNumber} ({targetAccount.AccountName})" + (request.UnhideEntry ? " & Unhidden" : ""),
            ProcessedByUserId = current.UserId,
            ProcessedOnUtc = DateTime.UtcNow
        });

        await db.SaveChangesAsync(ct);
    }

    public async Task TransferLedgerAsync(LedgerTransferRequest request, CancellationToken ct = default)
    {
        await TransferHiddenEntryAsync(new HiddenLedgerTransferRequest
        {
            EntryId = request.EntryId,
            TransferAccountId = request.TransferAccountId,
            TransferSide = request.TransferSide,
            UnhideEntry = request.IncludeHidden
        }, ct);
    }

    private IQueryable<AccountDto> AccountQuery() =>
        from account in db.AccountsChartAccounts.AsNoTracking()
        join category in db.AccountsCategories.AsNoTracking() on account.CategoryId equals category.Id into categoryRows
        from category in categoryRows.DefaultIfEmpty()
        select new AccountDto
        {
            Id = account.Id,
            CategoryId = account.CategoryId,
            CategoryName = category == null ? null : category.Name,
            ParentId = account.ParentId,
            AccountName = account.AccountName,
            AccountNo = account.AccountNumber,
            AccountCode = account.AccountCode,
            AccountReference = account.AccountReference,
            BankAccountNo = account.BankAccountNumber,
            CnicNtn = account.CnicNtn,
            Address = account.Address,
            FullName = account.FullName,
            Email = account.Email,
            Phone = account.Phone,
            DesignationId = account.DesignationId,
            PersonId = account.PersonId,
            Description = account.Description,
            Photo = account.Photo,
            Attachment = account.Attachment,
            BudgetAmount = account.BudgetAmount,
            UsedAmount = account.UsedAmount,
            BalanceAmount = account.BalanceAmount,
            AccountLimit = account.AccountLimit,
            Credit = account.Credit,
            Debit = account.Debit,
            StatusId = account.StatusId,
            IsStatement = account.IsStatement,
            IsInventory = account.IsInventory,
            IsStaff = account.IsStaff,
            IsActive = account.IsActive
        };

    private static void ApplyMutable(AccountsChartAccount row, SaveAccountRequest request)
    {
        row.BankAccountNumber = Clean(request.BankAccountNo, 100);
        row.CnicNtn = Clean(request.CnicNtn, 100);
        row.Address = Clean(request.Address, 500);
        row.FullName = Clean(request.FullName, 200);
        row.Email = Clean(request.Email, 200);
        row.Phone = Clean(request.Phone, 50);
        row.DesignationId = request.DesignationId;
        row.PersonId = request.PersonId;
        row.Description = Clean(request.Description, 2000);
        // File uploads are handled separately. Preserve an existing attachment when
        // JSON clients omit this optional legacy field during an account edit.
        if (request.Attachment != null)
            row.Attachment = Clean(request.Attachment, 500);
        if (!string.IsNullOrWhiteSpace(request.OldAccountNo))
            row.AccountReference = Clean(request.OldAccountNo, 80);
        row.BudgetAmount = decimal.Round(request.BudgetAmount, 2);
        row.AccountLimit = decimal.Round(request.AccountLimit, 2);
        row.Credit = decimal.Round(request.Credit, 2);
        row.Debit = decimal.Round(request.Debit, 2);
        row.BalanceAmount = row.BudgetAmount - row.UsedAmount;
        row.StatusId = request.StatusId <= 0 ? 11 : request.StatusId;
        row.IsStatement = request.IsStatement;
        row.IsInventory = request.IsInventory;
        row.IsStaff = request.IsStaff;
        row.IsActive = request.IsActive;
    }

    private static string RequiredName(string? value)
    {
        var result = value?.Trim();
        if (string.IsNullOrWhiteSpace(result)) throw new InvalidOperationException("Account name is required.");
        return result.Length <= 200 ? result : result[..200];
    }

    private static string? OptionalIdentifier(string? value, string label, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var result = value.Trim();
        if (result.Length > max)
            throw new InvalidOperationException($"{label} cannot exceed {max} characters.");
        return result;
    }

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];
}
