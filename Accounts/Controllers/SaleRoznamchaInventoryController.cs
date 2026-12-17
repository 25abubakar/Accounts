using Accounts.DTOs;
using Accounts.Idempotency;
using Accounts.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Accounts.Controllers;

[ApiController]
[Authorize]
[Produces("application/json")]
[Route("api/sale-roznamcha/inventory")]
public sealed class SaleRoznamchaInventoryController(
    ISaleRoznamchaInventoryService service,
    ISaleRoznamchaMasterService masters,
    ISaleRoznamchaAccessService access) : ControllerBase
{
    private const string RoutePath = "/sale-roznamcha/inventory";

    [HttpGet("purchases")]
    public async Task<IActionResult> ListPurchases(
        [FromQuery] int? companyId,
        [FromQuery] int? platformId,
        [FromQuery] int? productCategoryId,
        [FromQuery] bool eMarketingOnly = true,
        CancellationToken ct = default)
    {
        var denied = await Guard("VIEW", ct); if (denied != null) return denied;
        return Ok(ApiResponse<IReadOnlyList<SaleRoznamchaInventoryPurchaseRow>>.Ok(
            await service.ListPurchasesAsync(companyId, platformId, productCategoryId, eMarketingOnly, ct)));
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? companyId,
        [FromQuery] int? platformId,
        [FromQuery] int? productCategoryId,
        [FromQuery] bool activeOnly = false,
        CancellationToken ct = default)
    {
        var denied = await Guard("VIEW", ct); if (denied != null) return denied;
        return Ok(ApiResponse<IReadOnlyList<SaleRoznamchaInventoryRow>>.Ok(
            await service.ListAsync(companyId, platformId, productCategoryId, activeOnly, ct)));
    }

    [HttpGet("hierarchy")]
    public async Task<IActionResult> Hierarchy(CancellationToken ct)
    {
        var denied = await Guard("VIEW", ct); if (denied != null) return denied;
        return Ok(ApiResponse<IReadOnlyList<SaleRoznamchaMasterRow>>.Ok(
            await masters.ListAsync(null, null, true, ct)));
    }

    [HttpGet("currencies")]
    public async Task<IActionResult> Currencies(CancellationToken ct)
    {
        var denied = await Guard("VIEW", ct); if (denied != null) return denied;
        return Ok(ApiResponse<IReadOnlyList<SaleRoznamchaCurrencyRow>>.Ok(
            await service.ListCurrenciesAsync(ct)));
    }

    [HttpGet("accounts")]
    public async Task<IActionResult> Accounts(CancellationToken ct)
    {
        var denied = await Guard("VIEW", ct); if (denied != null) return denied;
        return Ok(ApiResponse<IReadOnlyList<SaleRoznamchaAccountLookupRow>>.Ok(
            await service.ListAccountsAsync(ct)));
    }

    [HttpPost("{id:long}/stock")]
    [Idempotent]
    public async Task<IActionResult> AddStock(long id, AddSaleRoznamchaStockRequest request, CancellationToken ct)
    {
        var denied = await Guard("ADD", ct); if (denied != null) return denied;
        return await Run(async () => ApiResponse<SaleRoznamchaInventoryRow>.Ok(
            await service.AddStockAsync(id, request, ct), "Inventory purchase added successfully."));
    }

    [HttpGet("next-lot-number")]
    public async Task<IActionResult> NextLotNumber(
        [FromQuery] long productId,
        [FromQuery] int platformId,
        [FromQuery] int productCategoryId,
        [FromQuery] DateOnly purchasedDate,
        CancellationToken ct)
    {
        var denied = await Guard("ADD", ct); if (denied != null) return denied;
        return await Run(async () => ApiResponse<string>.Ok(
            await service.PreviewLotNumberAsync(productId, platformId, productCategoryId, purchasedDate, ct)));
    }

    private static async Task<IActionResult> Run<T>(Func<Task<ApiResponse<T>>> action)
    {
        try { return new OkObjectResult(await action()); }
        catch (KeyNotFoundException ex) { return new NotFoundObjectResult(ApiResponse<object?>.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return new BadRequestObjectResult(ApiResponse<object?>.Fail(ex.Message)); }
    }

    private async Task<IActionResult?> Guard(string action, CancellationToken ct)
        => await access.CanAsync(User, RoutePath, action, ct) ? null : Forbid();
}
