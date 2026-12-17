using Accounts.DTOs;

namespace Accounts.Services.Interfaces;

public interface IBillingServicesWorkflowService
{
    Task<IReadOnlyList<BillingCodeStatusLogRowDto>> ListCodeStatusLogsAsync(
        int tenantId,
        int apptCodeId,
        int? paymentId,
        int? claimId,
        CancellationToken ct = default);

    Task<BillingServiceActionResultDto> AddReProcessCodeLogAsync(
        int tenantId,
        BillingCodeWorkflowRequest request,
        string? userName,
        CancellationToken ct = default);

    Task<BillingServiceActionResultDto> AddCallProcessCodeLogAsync(
        int tenantId,
        BillingCodeWorkflowRequest request,
        string? userName,
        CancellationToken ct = default);

    Task<BillingServiceActionResultDto> AddClosedCodeLogAsync(
        int tenantId,
        BillingCodeWorkflowRequest request,
        string? userName,
        CancellationToken ct = default);

    Task<BillingServiceActionResultDto> AddClearedCodeLogAsync(
        int tenantId,
        BillingClearedWorkflowRequest request,
        string? userName,
        CancellationToken ct = default);

    Task<BillingServiceActionResultDto> AddManualPaymentAsync(
        int tenantId,
        BillingManualPaymentRequest request,
        string? userName,
        CancellationToken ct = default);

    Task<BillingServiceActionResultDto> MarkClaimArAsync(
        int tenantId,
        IReadOnlyList<int> claimIds,
        bool isAr,
        CancellationToken ct = default);
}
