using Accounts.Data;
using Accounts.DTOs;
using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Accounts.Services.Services;

public sealed class SaleRoznamchaDailySaleService(
    ApplicationDbContext db,
    ICurrentUserService current) : ISaleRoznamchaDailySaleService
{
    public async Task<IReadOnlyList<SaleRoznamchaDailySaleRow>> ListAsync(
        int? companyId,
        int? platformId,
        int? productCategoryId,
        CancellationToken ct = default) =>
        await SpListQuery.ExecAsync<SaleRoznamchaDailySaleRow>(
            db,
            "EXEC dbo.usp_SaleRoznamcha_DailySaleList @TenantId, @CompanyId, @PlatformId, @ProductCategoryId",
            ct,
            SpListQuery.TenantId(current.TenantId),
            SpListQuery.IntNullable("@CompanyId", companyId),
            SpListQuery.IntNullable("@PlatformId", platformId),
            SpListQuery.IntNullable("@ProductCategoryId", productCategoryId));

    public async Task<IReadOnlyList<SaleRoznamchaSaleStatusRow>> StatusesAsync(CancellationToken ct = default) =>
        await db.SaleRoznamchaSaleStatuses.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new SaleRoznamchaSaleStatusRow
            {
                Id = x.Id,
                Code = x.Code,
                Name = x.Name,
                ColorCode = x.ColorCode,
                InventoryEffect = x.InventoryEffect,
            })
            .ToListAsync(ct);

    public async Task<SaleRoznamchaDailySaleLookups> LookupsAsync(CancellationToken ct = default) =>
        new()
        {
            TransactionTypes = await db.AccountsTransTypes.AsNoTracking()
                .Where(x => x.IsActive)
                .OrderBy(x => x.Name)
                .Select(x => new SaleRoznamchaLookupRow { Id = x.Id, Code = x.Code, Name = x.Name })
                .ToListAsync(ct),
            PaidStatuses = await db.SaleRoznamchaPaidStatuses.AsNoTracking()
                .Where(x => x.IsActive)
                .OrderBy(x => x.Name)
                .Select(x => new SaleRoznamchaLookupRow { Id = x.Id, Code = x.Code, Name = x.Name, ColorCode = x.ColorCode })
                .ToListAsync(ct),
            Accounts = await db.AccountsChartAccounts.AsNoTracking()
                .Where(x => x.IsActive)
                .OrderBy(x => x.AccountName)
                .Select(x => new SaleRoznamchaAccountLookupRow
                {
                    Id = x.Id,
                    Code = x.AccountCode ?? x.AccountNumber,
                    Name = x.AccountName,
                })
                .ToListAsync(ct),
            ChargeLabels = await db.SaleRoznamchaChargeLabels.AsNoTracking()
                .Where(x => x.IsActive)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.Name)
                .Select(x => new SaleRoznamchaLookupRow { Id = x.Id, Code = x.Code, Name = x.Name })
                .ToListAsync(ct),
            TransactionDateLabels = await db.SaleRoznamchaTransactionDateLabels.AsNoTracking()
                .Where(x => x.IsActive)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.Name)
                .Select(x => new SaleRoznamchaLookupRow { Id = x.Id, Code = x.Code, Name = x.Name })
                .ToListAsync(ct),
            Locations = await db.SaleRoznamchaLocations.AsNoTracking()
                .Where(x => x.IsActive)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.Name)
                .Select(x => new SaleRoznamchaLookupRow { Id = x.Id, Code = x.Code, Name = x.Name })
                .ToListAsync(ct),
            Currencies = await db.AccountsCurrencies.AsNoTracking()
                .Where(x => x.IsActive)
                .OrderBy(x => x.Code).ThenBy(x => x.Id)
                .Select(x => new SaleRoznamchaCurrencyRow
                {
                    Id = x.Id,
                    Code = x.Code,
                    Name = x.Name,
                    IsDefault = false,
                })
                .ToListAsync(ct),
            PayChargeEffects = await db.SaleRoznamchaAmountEffects.AsNoTracking()
                .Where(x => x.IsActive)
                .OrderByDescending(x => x.Multiplier).ThenBy(x => x.Name)
                .Select(x => new SaleRoznamchaAmountEffectRow
                {
                    Id = x.Id,
                    Code = x.Code,
                    Name = x.Name,
                    Multiplier = x.Multiplier,
                })
                .ToListAsync(ct),
        };

    public async Task<SaleRoznamchaDailySaleRow> CreateAsync(
        CreateSaleRoznamchaDailySaleRequest request,
        CancellationToken ct = default)
    {
        if (request.Quantity <= 0)
            throw new InvalidOperationException("Quantity must be greater than zero.");

        var saleStatusId = request.StockReceiptId is > 0
            && !await HasInventoryReducingStatusAsync(request.SaleStatusId, ct)
            ? await ResolveSaleStatusIdAsync(0, ct)
            : await ResolveSaleStatusIdAsync(request.SaleStatusId, ct);
        var saleCurrencyId = await ResolveSaleCurrencyIdAsync(request.SaleCurrencyId, request.ProductId, ct);
        var payChargeEffect = await ResolvePayChargeEffectAsync(request.PayChargeEffectId, ct);
        if (request.UnitSalePrice <= 0)
            throw new InvalidOperationException("Unit Sale Price must be greater than zero.");

        var monetaryValues = new[]
        {
            request.UnitSalePrice, request.PayCharges, request.DeliveryFee,
            request.OtherAmount, request.PromotionAmount, request.RtoChargeAmount,
        };
        var charges = request.Charges.Where(x => x.ChargeLabelId > 0).ToList();
        var transactionDates = request.TransactionDates.Where(x => x.DateLabelId > 0 && x.Value != default).ToList();
        if (monetaryValues.Skip(1).Any(value => value < 0) || charges.Any(x => x.Amount < 0))
            throw new InvalidOperationException("Amounts cannot be negative.");

        var hierarchyValid = await (
            from product in db.SaleRoznamchaProducts.AsNoTracking()
            join productCategory in db.SaleRoznamchaProductCategories.AsNoTracking()
                on product.ProductCategoryId equals productCategory.Id
            join platform in db.SaleRoznamchaPlatforms.AsNoTracking()
                on productCategory.PlatformId equals platform.Id
            join company in db.SaleRoznamchaCompanies.AsNoTracking()
                on platform.CompanyId equals company.Id
            where product.Id == request.ProductId && !product.IsDeleted && product.IsActive &&
                  platform.Id == request.PlatformId
            select product.Id).AnyAsync(ct);
        if (!hierarchyValid)
            throw new InvalidOperationException("Selected product does not belong to the selected platform.");

        try
        {
            var created = await SpListQuery.ExecAsync<SaleRoznamchaCreatedId>(
                db,
                "EXEC dbo.usp_SaleRoznamcha_DailySaleCreate @TenantId, @ProductId, @SaleStatusId, @Quantity, @MarketplaceCompanyId, @OrderId, @UnitSalePrice, @SaleCurrencyId, @PayChargeEffectId, @PayCharges, @DeliveryFee, @OtherAmount, @PromotionAmount, @RtoChargeAmount, @TransactionTypeId, @PaidStatusId, @ToAccountId, @InterProReference, @OrderReference, @SaleDate, @Description, @ChargesJson, @TransactionDatesJson, @UserId, @StockReceiptId",
                ct,
                SpListQuery.TenantId(current.TenantId),
                SpListQuery.BigInt("@ProductId", request.ProductId),
                SpListQuery.Int("@SaleStatusId", saleStatusId),
                SpListQuery.Decimal("@Quantity", request.Quantity),
                SpListQuery.NVarChar("@MarketplaceCompanyId", Clean(request.MarketplaceCompanyId, 100)),
                SpListQuery.NVarChar("@OrderId", Clean(request.OrderId, 100)),
                SpListQuery.Decimal("@UnitSalePrice", request.UnitSalePrice),
                SpListQuery.Int("@SaleCurrencyId", saleCurrencyId),
                SpListQuery.Int("@PayChargeEffectId", payChargeEffect.Id),
                SpListQuery.Decimal("@PayCharges", request.PayCharges),
                SpListQuery.Decimal("@DeliveryFee", request.DeliveryFee),
                SpListQuery.Decimal("@OtherAmount", request.OtherAmount),
                SpListQuery.Decimal("@PromotionAmount", request.PromotionAmount),
                SpListQuery.Decimal("@RtoChargeAmount", request.RtoChargeAmount),
                SpListQuery.IntNullable("@TransactionTypeId", request.TransactionTypeId),
                SpListQuery.IntNullable("@PaidStatusId", request.PaidStatusId),
                SpListQuery.IntNullable("@ToAccountId", request.ToAccountId),
                SpListQuery.NVarChar("@InterProReference", Clean(request.InterProReference, 100)),
                SpListQuery.NVarChar("@OrderReference", Clean(request.OrderReference, 100)),
                SpListQuery.DateNullable("@SaleDate", request.SaleDate),
                SpListQuery.NVarChar("@Description", Clean(request.Description, 2000)),
                SpListQuery.NVarChar("@ChargesJson", JsonSerializer.Serialize(charges)),
                SpListQuery.NVarChar("@TransactionDatesJson", JsonSerializer.Serialize(transactionDates)),
                SpListQuery.NVarChar("@UserId", current.UserId),
                SpListQuery.BigIntNullable("@StockReceiptId", request.StockReceiptId));
            var id = created.SingleOrDefault()?.Id
                ?? throw new InvalidOperationException("Daily sale could not be created.");
            return (await ListAsync(null, null, null, ct)).First(x => x.Id == id);
        }
        catch (SqlException ex) when (ex.Number is 51000 or 51001)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    public async Task<IReadOnlyList<SaleRoznamchaInvoiceRow>> ListInvoicesAsync(
        int? companyId, int? platformId, int? productCategoryId,
        CancellationToken ct = default)
    {
        var invoices = await db.SaleRoznamchaInvoices.AsNoTracking()
            .Include(x => x.SaleStatus).Include(x => x.SaleCurrency).Include(x => x.PayChargeEffect)
            .Include(x => x.Lines).ThenInclude(x => x.Product).ThenInclude(x => x.ProductCategory)
                .ThenInclude(x => x.Platform).ThenInclude(x => x.Company)
            .Include(x => x.Lines).ThenInclude(x => x.UnitCostCurrency)
            .Include(x => x.Lines).ThenInclude(x => x.StockAllocations).ThenInclude(x => x.StockReceipt)
            .Include(x => x.Charges).ThenInclude(x => x.ChargeLabel)
            .Include(x => x.TransactionDates).ThenInclude(x => x.DateLabel)
            .Where(invoice => invoice.Lines.Any(line =>
                (!companyId.HasValue || line.Product.ProductCategory.Platform.CompanyId == companyId) &&
                (!platformId.HasValue || line.Product.ProductCategory.PlatformId == platformId) &&
                (!productCategoryId.HasValue || line.Product.ProductCategoryId == productCategoryId)))
            .OrderByDescending(x => x.CreatedOnUtc).ThenByDescending(x => x.Id)
            .AsSplitQuery()
            .ToListAsync(ct);
        var names = await LoadInvoiceLookupNamesAsync(invoices, ct);
        return invoices
            .Select(x => MapInvoice(x, names.TransactionTypes, names.PaidStatuses, names.Accounts))
            .ToList();
    }

    public async Task<SaleRoznamchaInvoiceRow> GetInvoiceAsync(long id, CancellationToken ct = default)
    {
        var invoice = await db.SaleRoznamchaInvoices.AsNoTracking()
            .Include(x => x.SaleStatus).Include(x => x.SaleCurrency).Include(x => x.PayChargeEffect)
            .Include(x => x.Lines).ThenInclude(x => x.Product).ThenInclude(x => x.ProductCategory)
                .ThenInclude(x => x.Platform).ThenInclude(x => x.Company)
            .Include(x => x.Lines).ThenInclude(x => x.UnitCostCurrency)
            .Include(x => x.Lines).ThenInclude(x => x.StockAllocations).ThenInclude(x => x.StockReceipt)
            .Include(x => x.Charges).ThenInclude(x => x.ChargeLabel)
            .Include(x => x.TransactionDates).ThenInclude(x => x.DateLabel)
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Invoice was not found.");
        var names = await LoadInvoiceLookupNamesAsync([invoice], ct);
        return MapInvoice(invoice, names.TransactionTypes, names.PaidStatuses, names.Accounts);
    }

    private static SaleRoznamchaInvoiceRow MapInvoice(
        SaleRoznamchaInvoice invoice,
        IReadOnlyDictionary<int, string> transactionTypes,
        IReadOnlyDictionary<int, string> paidStatuses,
        IReadOnlyDictionary<int, string> accounts)
    {
        var items = invoice.Lines.OrderBy(x => x.Id).Select(line =>
        {
            var allocation = line.StockAllocations.OrderBy(x => x.Id).FirstOrDefault();
            var receipt = allocation?.StockReceipt;
            var lotNumber = receipt?.LotNumber;
            if (string.IsNullOrWhiteSpace(lotNumber))
                lotNumber = receipt?.Reference;
            return new SaleRoznamchaInvoiceLineRow
            {
                Id = line.Id, ProductId = line.ProductId, ProductCode = line.Product.ProductCode,
                ProductName = line.Product.Name, CompanyId = line.Product.ProductCategory.Platform.CompanyId,
                CompanyName = line.Product.ProductCategory.Platform.Company.Name,
                PlatformId = line.Product.ProductCategory.PlatformId, PlatformName = line.Product.ProductCategory.Platform.Name,
                ProductCategoryId = line.Product.ProductCategoryId,
                ProductCategoryName = line.Product.ProductCategory.Name,
                Quantity = line.Quantity, UnitSalePrice = line.UnitSalePrice, LineTotal = line.BaseSaleAmount,
                PurchaseUnitCost = line.UnitCost, PurchaseCurrencyCode = line.UnitCostCurrency?.Code,
                StockReceiptId = allocation?.StockReceiptId,
                LotNumber = string.IsNullOrWhiteSpace(lotNumber) ? null : lotNumber.Trim(),
                PurchasedDate = receipt?.PurchasedDate,
            };
        }).ToList();

        var transactionDates = invoice.TransactionDates.OrderBy(x => x.Value).ThenBy(x => x.Id)
            .Select(x => new SaleRoznamchaInvoiceTransactionDateRow
            {
                Id = x.Id, DateLabelId = x.DateLabelId, Label = x.DateLabel.Name,
                Code = x.DateLabel.Code, Value = x.Value,
            }).ToList();

        return new SaleRoznamchaInvoiceRow
        {
            Id = invoice.Id, RowKey = $"sale:{invoice.Id}", SourceType = "DAILY_SALE",
            IsPaymentRoznamcha = false, ReceiptNumber = invoice.ReceiptNumber, OrderId = invoice.OrderId,
            SaleStatusId = invoice.SaleStatusId, StatusName = invoice.SaleStatus.Name,
            SaleCurrencyId = invoice.SaleCurrencyId, SaleCurrencyCode = invoice.SaleCurrency.Code,
            PayChargeEffectId = invoice.PayChargeEffectId, PayChargeEffectName = invoice.PayChargeEffect.Name,
            PayCharges = invoice.PayCharges, DeliveryFee = invoice.DeliveryFee, OtherAmount = invoice.OtherAmount,
            PromotionAmount = invoice.PromotionAmount, RtoChargeAmount = invoice.RtoChargeAmount,
            TaxAmount = invoice.TaxAmount, FeeAmount = invoice.FeeAmount,
            DiscountAmount = invoice.DiscountAmount, ShippingAmount = invoice.ShippingAmount,
            ChargesAmount = invoice.ChargesAmount,
            ItemsSubtotal = invoice.ItemsSubtotal, TotalAdditions = invoice.TotalAdditions,
            TotalDeductions = invoice.TotalDeductions, NetTotal = invoice.NetTotal,
            TransactionTypeId = invoice.TransactionTypeId,
            TransactionTypeName = LookupName(transactionTypes, invoice.TransactionTypeId),
            PaidStatusId = invoice.PaidStatusId,
            PaidStatusName = LookupName(paidStatuses, invoice.PaidStatusId),
            ToAccountId = invoice.ToAccountId,
            ToAccountName = LookupName(accounts, invoice.ToAccountId),
            Location = invoice.Location, LocationFrom = invoice.LocationFrom, PaymentId = invoice.PaymentId,
            BuyerName = invoice.BuyerName, BuyerTelephone = invoice.BuyerTelephone,
            BuyerEmail = invoice.BuyerEmail, BuyerAddress = invoice.BuyerAddress,
            BuyerCity = invoice.BuyerCity, BuyerState = invoice.BuyerState,
            BuyerZip = invoice.BuyerZip, BuyerCountry = invoice.BuyerCountry,
            InterProReference = invoice.InterProReference, OrderReference = invoice.OrderReference,
            SaleDate = invoice.SaleDate,
            OrderDate = ResolveLifecycleDate(invoice.TransactionDates, "ORDERDATE"),
            SoldDate = ResolveLifecycleDate(invoice.TransactionDates, "SOLDDATE"),
            TransactionDate = ResolveLifecycleDate(invoice.TransactionDates, "TRANSACTIONDATE"),
            ProcessDate = ResolveLifecycleDate(invoice.TransactionDates, "PROCESSDATE"),
            PaymentDate = ResolveLifecycleDate(invoice.TransactionDates, "PAYMENTDATE"),
            Description = invoice.Description,
            TotalQuantity = items.Sum(x => x.Quantity), ItemCount = items.Count,
            ProductSummary = string.Join(", ", items.Select(x => $"{x.ProductCode} - {x.ProductName}")),
            LotNumberSummary = string.Join(", ", items
                .Select(x => x.LotNumber)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } lots
                ? lots
                : null,
            CreatedOnUtc = invoice.CreatedOnUtc, UpdatedOnUtc = invoice.UpdatedOnUtc, Items = items,
            Charges = invoice.Charges.OrderBy(x => x.Id).Select(x => new SaleRoznamchaInvoiceChargeRow
                { Id = x.Id, ChargeLabelId = x.ChargeLabelId, Label = x.ChargeLabel.Name, Amount = x.Amount }).ToList(),
            TransactionDates = transactionDates,
        };
    }

    private static DateOnly? ResolveLifecycleDate(
        IEnumerable<SaleRoznamchaInvoiceTransactionDate> dates,
        string semanticName) => dates
        .Where(x => NormalizeDateSemantic(x.DateLabel.Code) == semanticName ||
                    NormalizeDateSemantic(x.DateLabel.Name) == semanticName)
        .OrderByDescending(x => x.Value)
        .ThenByDescending(x => x.Id)
        .Select(x => (DateOnly?)x.Value)
        .FirstOrDefault();

    private static string NormalizeDateSemantic(string? value) =>
        new((value ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private async Task<(
        IReadOnlyDictionary<int, string> TransactionTypes,
        IReadOnlyDictionary<int, string> PaidStatuses,
        IReadOnlyDictionary<int, string> Accounts)> LoadInvoiceLookupNamesAsync(
            IReadOnlyCollection<SaleRoznamchaInvoice> invoices, CancellationToken ct)
    {
        var transactionTypeIds = invoices.Where(x => x.TransactionTypeId.HasValue).Select(x => x.TransactionTypeId!.Value).Distinct().ToList();
        var paidStatusIds = invoices.Where(x => x.PaidStatusId.HasValue).Select(x => x.PaidStatusId!.Value).Distinct().ToList();
        var accountIds = invoices.Where(x => x.ToAccountId.HasValue).Select(x => x.ToAccountId!.Value).Distinct().ToList();
        var transactionTypes = await db.AccountsTransTypes.AsNoTracking().Where(x => transactionTypeIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var paidStatuses = await db.SaleRoznamchaPaidStatuses.AsNoTracking().Where(x => paidStatusIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var accounts = await db.AccountsChartAccounts.AsNoTracking().Where(x => accountIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.AccountName, ct);
        return (transactionTypes, paidStatuses, accounts);
    }

    private static string? LookupName(IReadOnlyDictionary<int, string> names, int? id)
        => id.HasValue && names.TryGetValue(id.Value, out var name) ? name : null;

    public async Task<SaleRoznamchaInvoiceRow> CreateInvoiceAsync(
        SaveSaleRoznamchaInvoiceRequest request, CancellationToken ct = default)
    {
        ValidateInvoiceItems(request.Items);
        var invoiceCharges = request.Charges.Where(x => x.ChargeLabelId > 0).ToList();
        var invoiceDates = request.TransactionDates.Where(x => x.DateLabelId > 0 && x.Value != default).ToList();
        if (invoiceCharges.Count > 0 || invoiceDates.Count > 0)
            await ValidateInvoiceChildrenAsync(invoiceCharges, invoiceDates, ct);

        var saleStatusId = await ResolveSaleStatusIdForInvoiceAsync(request.SaleStatusId, request.Items, ct);
        var saleCurrencyId = await ResolveSaleCurrencyIdForInvoiceAsync(request.SaleCurrencyId, request.Items, ct);
        var effect = await ResolvePayChargeEffectAsync(request.PayChargeEffectId, ct);

        var strategy = db.Database.CreateExecutionStrategy();
        var invoiceId = await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var invoice = new SaleRoznamchaInvoice
            {
                TenantId = current.TenantId, ReceiptNumber = $"PENDING-{Guid.NewGuid():N}",
                OrderId = Clean(request.OrderId, 100), SaleStatusId = saleStatusId,
                SaleCurrencyId = saleCurrencyId, PayChargeEffectId = effect.Id,
                PayCharges = request.PayCharges, DeliveryFee = request.DeliveryFee,
                OtherAmount = request.OtherAmount, PromotionAmount = request.PromotionAmount,
                RtoChargeAmount = request.RtoChargeAmount, TransactionTypeId = request.TransactionTypeId,
                PaidStatusId = request.PaidStatusId, ToAccountId = request.ToAccountId,
                TaxAmount = request.TaxAmount, FeeAmount = request.FeeAmount,
                DiscountAmount = request.DiscountAmount, ShippingAmount = request.ShippingAmount,
                ChargesAmount = request.ChargesAmount,
                Location = Clean(request.Location, 200), LocationFrom = Clean(request.LocationFrom, 200),
                PaymentId = Clean(request.PaymentId, 100), BuyerName = Clean(request.BuyerName, 200),
                BuyerTelephone = Clean(request.BuyerTelephone, 50), BuyerEmail = Clean(request.BuyerEmail, 254),
                BuyerAddress = Clean(request.BuyerAddress, 500), BuyerCity = Clean(request.BuyerCity, 100),
                BuyerState = Clean(request.BuyerState, 100), BuyerZip = Clean(request.BuyerZip, 30),
                BuyerCountry = Clean(request.BuyerCountry, 100),
                InterProReference = Clean(request.InterProReference, 100), OrderReference = Clean(request.OrderReference, 100),
                SaleDate = request.SaleDate, Description = Clean(request.Description, 2000),
                CreatedByUserId = current.UserId, CreatedOnUtc = DateTime.UtcNow,
            };
            db.SaleRoznamchaInvoices.Add(invoice);
            await db.SaveChangesAsync(ct);
            invoice.ReceiptNumber = $"SR-{invoice.Id:00000000}";

            decimal subtotal = 0;
            foreach (var item in request.Items)
            {
                var unitSalePrice = ResolveUnitSalePrice(item);
                var line = await CreateAsync(new CreateSaleRoznamchaDailySaleRequest
                {
                    PlatformId = item.PlatformId, ProductId = item.ProductId,
                    StockReceiptId = item.StockReceiptId,
                    SaleStatusId = saleStatusId, Quantity = item.Quantity,
                    OrderId = request.OrderId, UnitSalePrice = unitSalePrice,
                    SaleCurrencyId = saleCurrencyId, PayChargeEffectId = effect.Id,
                    PayCharges = request.PayCharges, DeliveryFee = request.DeliveryFee,
                    OtherAmount = request.OtherAmount, PromotionAmount = request.PromotionAmount,
                    RtoChargeAmount = request.RtoChargeAmount,
                    TransactionTypeId = request.TransactionTypeId, PaidStatusId = request.PaidStatusId,
                    ToAccountId = request.ToAccountId, InterProReference = request.InterProReference,
                    OrderReference = request.OrderReference, SaleDate = request.SaleDate,
                    Description = request.Description,
                    Charges = invoiceCharges, TransactionDates = invoiceDates,
                }, ct);
                await db.SaleRoznamchaDailySales.Where(x => x.Id == line.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.InvoiceId, invoice.Id), ct);
                subtotal += Math.Round(item.Quantity * unitSalePrice, 2, MidpointRounding.AwayFromZero);
            }

            ApplyInvoiceAmounts(invoice, subtotal, effect.Multiplier, request.PayCharges, request.DeliveryFee,
                request.OtherAmount, request.PromotionAmount, request.RtoChargeAmount,
                request.Charges.Sum(x => x.Amount), request.TaxAmount, request.FeeAmount,
                request.DiscountAmount, request.ShippingAmount, request.ChargesAmount);
            AddInvoiceChildren(invoice, invoiceCharges, invoiceDates);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return invoice.Id;
        });
        return await GetInvoiceAsync(invoiceId, ct);
    }

    public async Task<SaleRoznamchaInvoiceRow> UpdateInvoiceAsync(
        long id, UpdateSaleRoznamchaInvoiceRequest request, CancellationToken ct = default)
    {
        var invoiceCharges = request.Charges.Where(x => x.ChargeLabelId > 0).ToList();
        var invoiceDates = request.TransactionDates.Where(x => x.DateLabelId > 0 && x.Value != default).ToList();
        if (invoiceCharges.Count > 0 || invoiceDates.Count > 0)
            await ValidateInvoiceChildrenAsync(invoiceCharges, invoiceDates, ct);
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var invoice = await db.SaleRoznamchaInvoices
                .Include(x => x.Charges).Include(x => x.TransactionDates)
                .SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new KeyNotFoundException("Invoice was not found.");
            var effect = await ResolvePayChargeEffectAsync(
                request.PayChargeEffectId > 0 ? request.PayChargeEffectId : invoice.PayChargeEffectId, ct);

            invoice.OrderId = Clean(request.OrderId, 100); invoice.PayChargeEffectId = effect.Id;
            invoice.PayCharges = request.PayCharges; invoice.DeliveryFee = request.DeliveryFee;
            invoice.OtherAmount = request.OtherAmount; invoice.PromotionAmount = request.PromotionAmount;
            invoice.RtoChargeAmount = request.RtoChargeAmount; invoice.TransactionTypeId = request.TransactionTypeId;
            invoice.TaxAmount = request.TaxAmount; invoice.FeeAmount = request.FeeAmount;
            invoice.DiscountAmount = request.DiscountAmount; invoice.ShippingAmount = request.ShippingAmount;
            invoice.ChargesAmount = request.ChargesAmount;
            invoice.PaidStatusId = request.PaidStatusId; invoice.ToAccountId = request.ToAccountId;
            invoice.Location = Clean(request.Location, 200); invoice.LocationFrom = Clean(request.LocationFrom, 200);
            invoice.PaymentId = Clean(request.PaymentId, 100); invoice.BuyerName = Clean(request.BuyerName, 200);
            invoice.BuyerTelephone = Clean(request.BuyerTelephone, 50); invoice.BuyerEmail = Clean(request.BuyerEmail, 254);
            invoice.BuyerAddress = Clean(request.BuyerAddress, 500); invoice.BuyerCity = Clean(request.BuyerCity, 100);
            invoice.BuyerState = Clean(request.BuyerState, 100); invoice.BuyerZip = Clean(request.BuyerZip, 30);
            invoice.BuyerCountry = Clean(request.BuyerCountry, 100);
            invoice.InterProReference = Clean(request.InterProReference, 100);
            invoice.OrderReference = Clean(request.OrderReference, 100); invoice.SaleDate = request.SaleDate;
            var description = Clean(request.Description, 2000);
            invoice.Description = description; invoice.UpdatedByUserId = current.UserId;
            invoice.UpdatedOnUtc = DateTime.UtcNow;
            await db.SaleRoznamchaDailySales.Where(x => x.InvoiceId == invoice.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Description, description), ct);
            db.SaleRoznamchaInvoiceCharges.RemoveRange(invoice.Charges);
            db.SaleRoznamchaInvoiceTransactionDates.RemoveRange(invoice.TransactionDates);
            ApplyInvoiceAmounts(invoice, invoice.ItemsSubtotal, effect.Multiplier, request.PayCharges,
                request.DeliveryFee, request.OtherAmount, request.PromotionAmount, request.RtoChargeAmount,
                request.Charges.Sum(x => x.Amount), request.TaxAmount, request.FeeAmount,
                request.DiscountAmount, request.ShippingAmount, request.ChargesAmount);
            AddInvoiceChildren(invoice, invoiceCharges, invoiceDates);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });
        return await GetInvoiceAsync(id, ct);
    }

    private static void ValidateInvoiceItems(IReadOnlyList<SaleRoznamchaInvoiceLineRequest> items)
    {
        if (items.Count == 0)
            throw new InvalidOperationException("Add at least one product to the invoice.");
        if (items.Any(x => x.ProductId <= 0 || x.PlatformId <= 0 || x.Quantity <= 0 || ResolveUnitSalePrice(x) <= 0))
            throw new InvalidOperationException("Every product line requires a valid product, quantity and Total Sale Amount.");
    }

    private async Task ValidateInvoiceChildrenAsync(
        IReadOnlyList<CreateSaleRoznamchaChargeRequest> charges,
        IReadOnlyList<CreateSaleRoznamchaTransactionDateRequest> dates,
        CancellationToken ct)
    {
        var chargeIds = charges.Select(x => x.ChargeLabelId).Distinct().ToList();
        var dateLabelIds = dates.Select(x => x.DateLabelId).Distinct().ToList();
        if (chargeIds.Count > 0 && await db.SaleRoznamchaChargeLabels.AsNoTracking()
                .CountAsync(x => chargeIds.Contains(x.Id) && x.IsActive, ct) != chargeIds.Count)
            throw new InvalidOperationException("One or more charge types are invalid or inactive.");
        if (dateLabelIds.Count > 0 && await db.SaleRoznamchaTransactionDateLabels.AsNoTracking()
                .CountAsync(x => dateLabelIds.Contains(x.Id) && x.IsActive, ct) != dateLabelIds.Count)
            throw new InvalidOperationException("One or more transaction date types are invalid or inactive.");
    }

    private static void ApplyInvoiceAmounts(
        SaleRoznamchaInvoice invoice, decimal subtotal, short payMultiplier, decimal payCharges,
        decimal deliveryFee, decimal otherAmount, decimal promotionAmount, decimal rtoChargeAmount,
        decimal dynamicCharges, decimal taxAmount, decimal feeAmount, decimal discountAmount,
        decimal shippingAmount, decimal chargesAmount)
    {
        invoice.ItemsSubtotal = Math.Round(subtotal, 2, MidpointRounding.AwayFromZero);
        invoice.TotalAdditions = Math.Round(deliveryFee + otherAmount + dynamicCharges + taxAmount + feeAmount +
            shippingAmount + chargesAmount + (payMultiplier == 1 ? payCharges : 0), 2, MidpointRounding.AwayFromZero);
        invoice.TotalDeductions = Math.Round(promotionAmount + rtoChargeAmount + discountAmount +
            (payMultiplier == -1 ? payCharges : 0), 2, MidpointRounding.AwayFromZero);
        invoice.NetTotal = invoice.ItemsSubtotal + invoice.TotalAdditions - invoice.TotalDeductions;
    }

    private void AddInvoiceChildren(
        SaleRoznamchaInvoice invoice, IReadOnlyList<CreateSaleRoznamchaChargeRequest> charges,
        IReadOnlyList<CreateSaleRoznamchaTransactionDateRequest> dates)
    {
        foreach (var charge in charges) invoice.Charges.Add(new SaleRoznamchaInvoiceCharge
            { TenantId = current.TenantId, ChargeLabelId = charge.ChargeLabelId, Amount = charge.Amount });
        foreach (var date in dates) invoice.TransactionDates.Add(new SaleRoznamchaInvoiceTransactionDate
            { TenantId = current.TenantId, DateLabelId = date.DateLabelId, Value = date.Value });
    }

    private static string? Clean(string? value, int maxLength)
    {
        var cleaned = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (cleaned?.Length > maxLength)
            throw new InvalidOperationException($"Text cannot exceed {maxLength} characters.");
        return cleaned;
    }

    private static decimal ResolveUnitSalePrice(SaleRoznamchaInvoiceLineRequest item)
    {
        if (!item.TotalSaleAmount.HasValue) return item.UnitSalePrice;
        if (item.Quantity <= 0)
            throw new InvalidOperationException("Sold quantity must be greater than zero.");

        var total = item.TotalSaleAmount.Value;
        if (total <= 0 || total > 9999999999999999.99m || decimal.Round(total, 2) != total)
            throw new InvalidOperationException("Total Sale Amount is outside the supported range or has more than two decimal places.");

        return decimal.Round(total / item.Quantity, 2, MidpointRounding.AwayFromZero);
    }

    private async Task<SaleRoznamchaAmountEffect> ResolvePayChargeEffectAsync(
        int payChargeEffectId, CancellationToken ct)
    {
        if (payChargeEffectId > 0)
        {
            var selected = await db.SaleRoznamchaAmountEffects
                .SingleOrDefaultAsync(x => x.Id == payChargeEffectId && x.IsActive, ct);
            if (selected != null)
                return selected;
        }

        var preferred = await db.SaleRoznamchaAmountEffects
            .Where(x => x.IsActive)
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(x => x.Code == "SELLER_DEDUCTION", ct);
        if (preferred != null)
            return preferred;

        return await EnsureDefaultPayChargeEffectAsync(ct);
    }

    private async Task<SaleRoznamchaAmountEffect> EnsureDefaultPayChargeEffectAsync(CancellationToken ct)
    {
        var existing = await db.SaleRoznamchaAmountEffects
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(x => x.Code == "SELLER_DEDUCTION", ct);
        if (existing != null)
        {
            if (!existing.IsActive)
            {
                existing.IsActive = true;
                await db.SaveChangesAsync(ct);
            }
            return existing;
        }

        var effect = new SaleRoznamchaAmountEffect
        {
            TenantId = current.TenantId,
            Code = "SELLER_DEDUCTION",
            Name = "Seller deduction",
            Multiplier = -1,
            IsActive = true,
        };
        db.SaleRoznamchaAmountEffects.Add(effect);
        await db.SaveChangesAsync(ct);
        return effect;
    }

    private async Task<int> ResolveSaleStatusIdForInvoiceAsync(
        int saleStatusId, IReadOnlyList<SaleRoznamchaInvoiceLineRequest> items, CancellationToken ct)
    {
        var tracksLot = items.Any(x => x.StockReceiptId is > 0);
        if (tracksLot && !await HasInventoryReducingStatusAsync(saleStatusId, ct))
            return await ResolveSaleStatusIdAsync(0, ct);

        return await ResolveSaleStatusIdAsync(saleStatusId, ct);
    }

    private async Task<bool> HasInventoryReducingStatusAsync(int saleStatusId, CancellationToken ct)
    {
        if (saleStatusId <= 0)
            return false;

        return await db.SaleRoznamchaSaleStatuses.AsNoTracking()
            .AnyAsync(x => x.Id == saleStatusId && x.IsActive && x.InventoryEffect < 0, ct);
    }

    private async Task<int> ResolveSaleStatusIdAsync(int saleStatusId, CancellationToken ct)
    {
        if (saleStatusId > 0 &&
            await db.SaleRoznamchaSaleStatuses.AnyAsync(x => x.Id == saleStatusId && x.IsActive, ct))
            return saleStatusId;

        var fallbackId = await db.SaleRoznamchaSaleStatuses
            .Where(x => x.IsActive)
            .OrderByDescending(x => x.InventoryEffect < 0)
            .ThenBy(x => x.Id)
            .Select(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (fallbackId > 0)
            return fallbackId;

        return await EnsureDefaultSaleStatusIdAsync(ct);
    }

    private async Task<int> EnsureDefaultSaleStatusIdAsync(CancellationToken ct)
    {
        var existing = await db.SaleRoznamchaSaleStatuses
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(x => x.Code == "SOLD", ct);
        if (existing != null)
        {
            if (!existing.IsActive)
            {
                existing.IsActive = true;
                await db.SaveChangesAsync(ct);
            }
            return existing.Id;
        }

        var status = new SaleRoznamchaSaleStatus
        {
            TenantId = current.TenantId,
            Code = "SOLD",
            Name = "Sold",
            InventoryEffect = -1,
            IsActive = true,
            CreatedByUserId = current.UserId,
            CreatedOnUtc = DateTime.UtcNow,
        };
        db.SaleRoznamchaSaleStatuses.Add(status);
        await db.SaveChangesAsync(ct);
        return status.Id;
    }

    private async Task<int> ResolveSaleCurrencyIdAsync(int saleCurrencyId, long productId, CancellationToken ct)
    {
        if (saleCurrencyId > 0 &&
            await db.AccountsCurrencies.AsNoTracking().AnyAsync(x => x.Id == saleCurrencyId && x.IsActive, ct))
            return saleCurrencyId;

        var productCurrencyId = await db.SaleRoznamchaProducts.AsNoTracking()
            .Where(x => x.Id == productId)
            .Select(x => x.CurrencyId)
            .FirstOrDefaultAsync(ct);
        if (productCurrencyId is > 0 &&
            await db.AccountsCurrencies.AsNoTracking().AnyAsync(x => x.Id == productCurrencyId && x.IsActive, ct))
            return productCurrencyId.Value;

        var fallback = await db.AccountsCurrencies.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (fallback > 0)
            return fallback;

        throw new InvalidOperationException("No active currency is configured.");
    }

    private async Task<int> ResolveSaleCurrencyIdForInvoiceAsync(
        int saleCurrencyId, IReadOnlyList<SaleRoznamchaInvoiceLineRequest> items, CancellationToken ct)
    {
        if (saleCurrencyId > 0 &&
            await db.AccountsCurrencies.AsNoTracking().AnyAsync(x => x.Id == saleCurrencyId && x.IsActive, ct))
            return saleCurrencyId;

        var firstProductId = items.Select(x => x.ProductId).FirstOrDefault(id => id > 0);
        if (firstProductId > 0)
            return await ResolveSaleCurrencyIdAsync(0, firstProductId, ct);

        throw new InvalidOperationException("Add at least one product to the invoice.");
    }
}
