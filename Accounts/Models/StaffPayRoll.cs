using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Accounts.Models;

/// <summary>Legacy LTAccount monthly payroll register (authoritative employee-month grid).</summary>
[Table("tblStaffPayRoll")]
public sealed class StaffPayRoll : ITenantEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public int TenantId { get; set; }

    [MaxLength(50)]
    public string? LTNO { get; set; }

    public int? ScaleId { get; set; }

    public int? BasicSal { get; set; }

    public int? IncSal { get; set; }

    public int? MaxSal { get; set; }

    public int? Total_Increment { get; set; }

    public int? currentPay { get; set; }

    public int? Pid { get; set; }

    [MaxLength(50)]
    public string? Month { get; set; }

    public int? SalMonth { get; set; }

    public int? Year { get; set; }

    [Column(TypeName = "date")]
    public DateTime? ProcessDate { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Appt { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Med { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Night { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Proficiency { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Tel { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Tpt { get; set; }

    public int? Deduction { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Gross { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? LoanAmt { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Db_CrAmt { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Net { get; set; }

    [MaxLength(500)]
    public string? Remarks { get; set; }

    public bool? isApproved { get; set; }

    [MaxLength(150)]
    public string? VerifiedBy { get; set; }

    [MaxLength(150)]
    public string? RecommendBy { get; set; }

    [MaxLength(150)]
    public string? ApprovedBy { get; set; }

    [MaxLength(150)]
    public string? CreatedBy { get; set; }

    public DateTime? CreatedDate { get; set; }

    [MaxLength(150)]
    public string? UpdatedBy { get; set; }

    public DateTime? UpdatedDate { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Adjust_Amt { get; set; }

    public int? Adjustment { get; set; }

    [MaxLength(80)]
    public string? Scale { get; set; }

    [MaxLength(50)]
    public string? Ref { get; set; }

    public int? PrdAdjustment { get; set; }

    public int? Bonus { get; set; }

    public bool? isPending { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? EOBI { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? Tax { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? TaxAbleIncome { get; set; }

    [MaxLength(1000)]
    public string? PrdRemarks { get; set; }
}
