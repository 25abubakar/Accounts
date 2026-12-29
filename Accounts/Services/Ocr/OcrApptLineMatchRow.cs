namespace Accounts.Services.Ocr;

/// <summary>Appointment code row for OCR EMR matching (no vgetApptCodes TenantId/OrgId dependency).</summary>
internal sealed class OcrApptLineMatchRow
{
    public int ApptCodeId { get; init; }
    public int? AppointmentId { get; init; }
    public int? ProcedureCodeId { get; init; }
    public string? ProcedureCode { get; init; }
    public string? PolicyNo { get; init; }
    public DateTime? Dos { get; init; }
    public DateTime? CreatedDate { get; init; }
    public bool? IsUpload { get; init; }
}