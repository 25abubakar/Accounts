namespace Accounts.Models.SpListRows;

/// <summary>
/// Projection for dbo.usp_Accounts_PaymentRoz_List — must match SP column aliases exactly.
/// Use only with SqlQueryRaw; enrich to <see cref="PaymentRozListRow"/> after the query.
/// </summary>
public class PaymentRozSpListRow
{
    public long Id { get; set; }
    public Guid? InternalTransferGroupId { get; set; }
    public int? SNo { get; set; }
    public string? Ref { get; set; }
    public string? OldRef { get; set; }
    public string? TypeName { get; set; }
    public string? Project { get; set; }
    public int? ProjectId { get; set; }
    public int? ToCategoryId { get; set; }
    public string? CategoryName { get; set; }
    public int? FromAccountId { get; set; }
    public string? AccountName { get; set; }
    public int? ToAccountId { get; set; }
    public string? FromAccountNumber { get; set; }
    public string? ToCategoryName { get; set; }
    public string? ToAccountName { get; set; }
    public string? ToAccountNumber { get; set; }
    public string? TransTypeName { get; set; }
    public string? TransModeName { get; set; }
    public DateTime? CreatedDate { get; set; }
    public string? BankRef { get; set; }
    public string? InstrumentNo { get; set; }
    public string? Descriptions { get; set; }
    public DateOnly TransDate { get; set; }
    public decimal? Adjustment { get; set; }
    public decimal? Debit { get; set; }
    public decimal? UsdDebit { get; set; }
    public decimal? Qty { get; set; }
    public decimal? Rate { get; set; }
    public string? StatusName { get; set; }
    public int? StatusId { get; set; }
    public int? ProcessStatusId { get; set; }
    public string? StatusColorCode { get; set; }
    public string? StatusFontColor { get; set; }
    public bool IsDeleted { get; set; }
    public bool IsApproved { get; set; }
    public bool IsLocked { get; set; }
    public bool IsManual { get; set; }
    public bool IsSettled { get; set; }
    public string? Attachment { get; set; }
    public string? Image { get; set; }
    public string? LibRef { get; set; }
    public string? Remarks { get; set; }
    public string? LotNumber { get; set; }
    /// <summary>Latest RoznamchaEntryProcessLog.ProcessedOnUtc (unified list SP only).</summary>
    public DateTime? ProcessDate { get; set; }
}

/// <summary>Payment/receipt ROZ grid row returned to API clients (includes post-query enrichments).</summary>
public sealed class PaymentRozListRow : PaymentRozSpListRow
{
    /// <summary>Grid hint for pdf vs image icons (not returned from SP).</summary>
    public string? MediaKind { get; set; }
}