using Accounts.DTOs;

namespace Accounts.Services.Interfaces;

public interface ISaleRoznamchaInventoryService
{
    Task<IReadOnlyList<SaleRoznamchaCurrencyRow>> ListCurrenciesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<SaleRoznamchaAccountLookupRow>> ListAccountsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<SaleRoznamchaInventoryRow>> ListAsync(
        int? companyId,
        int? platformId,
        int? productCategoryId,
        bool activeOnly,
        CancellationToken ct = default);

    Task<IReadOnlyList<SaleRoznamchaInventoryPurchaseRow>> ListPurchasesAsync(
        int? companyId,
        int? platformId,
        int? productCategoryId,
        bool eMarketingOnly = true,
        CancellationToken ct = default);

    Task<IReadOnlyList<SaleRoznamchaDailySaleLotRow>> ListAvailableLotsForDailySaleAsync(
        CancellationToken ct = default);

    Task<SaleRoznamchaInventoryRow> SaveProductAsync(
        long? id,
        SaveSaleRoznamchaProductRequest request,
        CancellationToken ct = default);

    Task<SaleRoznamchaInventoryRow> AddStockAsync(
        long id,
        AddSaleRoznamchaStockRequest request,
        CancellationToken ct = default);

    Task<string> PreviewLotNumberAsync(
        long productId,
        int platformId,
        int productCategoryId,
        DateOnly purchasedDate,
        CancellationToken ct = default);

    /// <summary>
    /// Product-aware lot prefix (platform / category / product / year) from Payment (ROZ) chart
    /// accounts: department parent + product child under Amazon (H).
    /// </summary>
    Task<string> PreviewLotNumberForChartAccountAsync(
        int productChartAccountId,
        int? departmentChartAccountId,
        DateOnly purchasedDate,
        CancellationToken ct = default);

    Task<(long ProductId, int PlatformId, int ProductCategoryId)> ResolveCatalogFromChartAccountAsync(
        int productChartAccountId,
        int? departmentChartAccountId,
        CancellationToken ct = default);

    Task<long> ResolveProductIdInCategoryAsync(
        int productChartAccountId,
        int productCategoryId,
        int platformId,
        CancellationToken ct = default);

    Task ValidatePlatformCategoryMappingAsync(int platformId, int productCategoryId, CancellationToken ct = default);

    Task ValidatePlatformProductSelectionAsync(
        long productId,
        int platformId,
        int productCategoryId,
        CancellationToken ct = default);

    Task<SaleRoznamchaPurchaseImportResult> ImportPurchasesAsync(
        IFormFile excelFile,
        CancellationToken ct = default);

    Task<string> UploadPurchaseAttachmentAsync(
        long purchaseId,
        IFormFile file,
        CancellationToken ct = default);

    Task<SaleRoznamchaPurchaseAttachmentContent> GetPurchaseAttachmentAsync(
        long purchaseId,
        CancellationToken ct = default);

    Task DeleteProductAsync(long id, CancellationToken ct = default);
}
