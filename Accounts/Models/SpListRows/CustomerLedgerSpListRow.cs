namespace Accounts.Models.SpListRows;

/// <summary>Projection for dbo.usp_Accounts_CustomerLedger_List — mirrors Sp_VgetCustomerLedger columns used by the API.</summary>
public sealed class CustomerLedgerSpListRow
{
    public long EntryId { get; set; }
    public int? SNo { get; set; }
    public string? ReferenceNo { get; set; }
    public string? OldRef { get; set; }
    public string? Type { get; set; }
    public DateOnly TransactionDate { get; set; }
    public string? Category { get; set; }
    public string? FromAcc { get; set; }
    public string? FromAccNo { get; set; }
    public string? ToAcct { get; set; }
    public string? ToAcctNo { get; set; }
    public string? TransType { get; set; }
    public string? TransMode { get; set; }
    public DateOnly? InstrumentDate { get; set; }
    public string? InstrumentNo { get; set; }
    public string? Descriptions { get; set; }
    public string? OtherAccount { get; set; }
    public decimal? Debit { get; set; }
    public decimal? Credit { get; set; }
    public decimal RunningBalance { get; set; }
    public decimal? UsdDebit { get; set; }
    public decimal? UsdCredit { get; set; }
    public decimal UsdRunningBalance { get; set; }
    public bool IsHidden { get; set; }
    public string? Attachment { get; set; }
    public string? Remarks { get; set; }
    public string? StatusName { get; set; }
    public bool IsManual { get; set; }
    public bool IsSettled { get; set; }
    public bool IsDeleted { get; set; }
    public bool IsLedger { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? Rate { get; set; }
    public string? TaxType { get; set; }
    public decimal? TaxRate { get; set; }
    public decimal? TaxAmt { get; set; }
    public decimal? Adjustment { get; set; }
    public DateTime? CreatedDate { get; set; }
    public int? RoznamchaTypeId { get; set; }
    public int? EnterStatusId { get; set; }
    public int? FromAccountId { get; set; }
    public int? ToAccountId { get; set; }
}