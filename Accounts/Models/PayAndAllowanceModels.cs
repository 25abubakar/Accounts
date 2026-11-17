using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Accounts.Models;

public abstract class PayDefinitionBase : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(30)] public string Code { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    [Required, MaxLength(20)] public string CalculationType { get; set; } = "Fixed";
    [Column(TypeName = "decimal(18,2)")] public decimal Amount { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal Percentage { get; set; }
    public bool IsTaxable { get; set; }
    public bool IsActive { get; set; } = true;
    [MaxLength(500)] public string? Description { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

[Table("PayrollBenefitDefinitions")]
public sealed class PayrollBenefitDefinition : PayDefinitionBase
{
    public bool IsEobiContributory { get; set; }
}

[Table("PayrollBenefitRules")]
public sealed class PayrollBenefitRule : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(30)] public string BenefitReference { get; set; } = string.Empty;
    [Required, MaxLength(50)] public string BenefitsType { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    [MaxLength(120)] public string? Company { get; set; }
    [MaxLength(120)] public string? Entitled { get; set; }
    [MaxLength(50)] public string? Contract { get; set; }
    [MaxLength(30)] public string? Frequency { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? MaximumExpense { get; set; }
    [MaxLength(30)] public string? ServiceStatus { get; set; }
    [MaxLength(500)] public string? Scale { get; set; }
    public DateOnly? Wef { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal? MinimumService { get; set; }
    /// <summary>Optional salary floor (e.g. 50000). 0 = no salary filter. Used with or without Scale CSV.</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal MinimumSalary { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? MaximumPh { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? MinimumPh { get; set; }
    public bool? IsIneligible { get; set; }
    [MaxLength(30)] public string? ShareType { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? CompanyShare { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? StaffShare { get; set; }
    public int? OrganizationId { get; set; }
    [MaxLength(120)] public string? CompanyName { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public ICollection<PayrollBenefitParameter> Parameters { get; set; } = new List<PayrollBenefitParameter>();
    public ICollection<PayrollBenefitRuleOrganization> OrganizationScopes { get; set; } = new List<PayrollBenefitRuleOrganization>();
    public ICollection<PayrollBenefitRuleContract> ContractScopes { get; set; } = new List<PayrollBenefitRuleContract>();
}

[Table("PayrollBenefitRuleOrganizations")]
public sealed class PayrollBenefitRuleOrganization : ITenantEntity
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }
    public int TenantId { get; set; }
    public int BenefitRuleId { get; set; }
    public int OrganizationId { get; set; }
    /// <summary>Company | Entitled | Branch | Department — for form reload.</summary>
    [Required, MaxLength(30)]
    public string ScopeLabel { get; set; } = "Department";
    public PayrollBenefitRule? BenefitRule { get; set; }
}

[Table("PayrollBenefitRuleContracts")]
public sealed class PayrollBenefitRuleContract : ITenantEntity
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }
    public int TenantId { get; set; }
    public int BenefitRuleId { get; set; }
    [Required, MaxLength(50)]
    public string ContractName { get; set; } = string.Empty;
    public PayrollBenefitRule? BenefitRule { get; set; }
}

[Table("PayrollBenefitParameters")]
public sealed class PayrollBenefitParameter : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    public int BenefitRuleId { get; set; }
    [Required, MaxLength(30)] public string Reference { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    public DateOnly? PeriodFrom { get; set; }
    public DateOnly? PeriodTo { get; set; }
    [MaxLength(120)] public string? Entitled { get; set; }
    [MaxLength(30)] public string? Frequency { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? MaximumPh { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? MinimumPh { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal? MinimumService { get; set; }
    [Required, MaxLength(30)] public string AmountType { get; set; } = "PH";
    [MaxLength(30)] public string? PayType { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? Amount { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal? Percentage { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? CompanyShare { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? StaffShare { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public PayrollBenefitRule? BenefitRule { get; set; }
    public PayrollBonusDistribution? BonusDistribution { get; set; }
}

[Table("PayrollBonusDistributions")]
public sealed class PayrollBonusDistribution : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    public int BenefitParameterId { get; set; }
    public int? Month { get; set; }
    /// <summary>First month installments begin (e.g. Oct 1). Current installment # = months from this date.</summary>
    public DateOnly? InstallmentStart { get; set; }
    /// <summary>Optional last month installments remain valid.</summary>
    public DateOnly? InstallmentEnd { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal BasicPercentage { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal ServicePercentage { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal ServiceYears { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal AssessmentPercentage { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal AttendancePercentage { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal LeavePercentage { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal DisciplinePercentage { get; set; }
    public int Installments { get; set; } = 1;
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public PayrollBenefitParameter? BenefitParameter { get; set; }
}

[Table("PayrollBonusDefinitions")]
public sealed class PayrollBonusDefinition : PayDefinitionBase
{
    [Required, MaxLength(20)] public string Frequency { get; set; } = "Monthly";
}

[Table("PayrollBonusRuns")]
public sealed class PayrollBonusRun : ITenantEntity
{
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    public int BenefitRuleId { get; set; }
    [Required, MaxLength(40)] public string RunNumber { get; set; } = string.Empty;
    [Required, MaxLength(30)] public string BenefitReference { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string RuleName { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Month { get; set; }
    [Required, MaxLength(20)] public string Status { get; set; } = "Generated";
    [MaxLength(450)] public string? CreatedByUserId { get; set; }
    [MaxLength(150)] public string? CreatedByName { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    [MaxLength(450)] public string? VerifiedByUserId { get; set; }
    [MaxLength(150)] public string? VerifiedByName { get; set; }
    public DateTime? VerifiedOnUtc { get; set; }
    [MaxLength(450)] public string? ApprovedByUserId { get; set; }
    [MaxLength(150)] public string? ApprovedByName { get; set; }
    public DateTime? ApprovedOnUtc { get; set; }
    public int TotalEmployees { get; set; }
    public int TotalEligibleEmployees { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TotalBonus { get; set; }
    public bool IsInactive { get; set; }
    public DateTime? UpdatedOnUtc { get; set; }
    public PayrollBenefitRule? BenefitRule { get; set; }
    public ICollection<PayrollBonusLine> Lines { get; set; } = new List<PayrollBonusLine>();
}

[Table("PayrollBonusLines")]
public sealed class PayrollBonusLine : ITenantEntity
{
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    public long BonusRunId { get; set; }
    public Guid PersonId { get; set; }
    public Guid? StaffId { get; set; }
    [Required, MaxLength(50)] public string EmployeeNumber { get; set; } = string.Empty;
    [Required, MaxLength(200)] public string FullName { get; set; } = string.Empty;
    [MaxLength(150)] public string? Designation { get; set; }
    [MaxLength(150)] public string? Department { get; set; }
    public DateOnly? DateOfJoining { get; set; }
    [MaxLength(80)] public string? Scale { get; set; }
    public bool IsValid { get; set; }
    [MaxLength(500)] public string? ValidationMessage { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal BaseSalary { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal BonusAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal BasicBonus { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal AttendanceBonus { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal LeaveBonus { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal DisciplineBonus { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal AssessmentBonus { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal ServiceBonus { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal ServiceYears { get; set; }
    public int Month { get; set; }
    public int Year { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TotalBonus { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal BasicPercent { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal ServicePercent { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal AttendancePercent { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal AssessmentPercent { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal LeavePercent { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal DisciplinePercent { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal InstallmentAmount { get; set; }
    /// <summary>Total planned installments (e.g. 2 → 500+500 of 1000).</summary>
    public int Installment { get; set; } = 1;
    /// <summary>1-based installment sequence for this run month (Oct start + Nov run → 2).</summary>
    public int CurrentInstallmentNo { get; set; }
    /// <summary>How many installments have already been paid via finalized payroll.</summary>
    public int PaidInstallmentCount { get; set; }
    public bool IsApproved { get; set; }
    public bool IsPaid { get; set; }
    public DateTime? PaidOnUtc { get; set; }
    public bool IsInactive { get; set; }
    [MaxLength(500)] public string? Remarks { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public PayrollBonusRun? BonusRun { get; set; }
}

/// <summary>Legacy tblPrdAdjustment — recurring payroll deduction/credit by date range.</summary>
[Table("PayrollPeriodAdjustments")]
public sealed class PayrollPeriodAdjustment : ITenantEntity
{
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    public int? OrganizationId { get; set; }
    public Guid PersonId { get; set; }
    public Guid? StaffId { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Amount { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    [MaxLength(1000)] public string? Remarks { get; set; }
    public bool IsActive { get; set; } = true;
    [MaxLength(450)] public string? CreatedByUserId { get; set; }
    [MaxLength(150)] public string? CreatedByName { get; set; }
    [MaxLength(450)] public string? UpdatedByUserId { get; set; }
    [MaxLength(150)] public string? UpdatedByName { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

/// <summary>Legacy tblStaffHourlyPay — contract hourly workers per payroll month.</summary>
[Table("PayrollHourlyPays")]
public sealed class PayrollHourlyPay : ITenantEntity
{
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    public int? OrganizationId { get; set; }
    public Guid PersonId { get; set; }
    public Guid? StaffId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public int WorkMinutes { get; set; }
    [Column(TypeName = "decimal(18,4)")] public decimal RatePerMinute { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TotalPay { get; set; }
    [MaxLength(500)] public string? Remarks { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

/// <summary>Legacy tblStaffManualDed — one-off monthly payroll adjustments.</summary>
[Table("PayrollMonthlyAdjustments")]
public sealed class PayrollMonthlyAdjustment : ITenantEntity
{
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    public int? OrganizationId { get; set; }
    public Guid PersonId { get; set; }
    public Guid? StaffId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal AdjustmentAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal LoanAmount { get; set; }
    [MaxLength(500)] public string? Remarks { get; set; }
    public bool IsApproved { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

[Table("PayrollRuns")]
public sealed class PayrollRun : ITenantEntity
{
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    /// <summary>Optional company/org scope for this run (legacy @OrganizationId filter).</summary>
    public int? OrganizationId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    [Required, MaxLength(40)] public string RunNumber { get; set; } = string.Empty;
    public DateOnly PayDate { get; set; }
    [Required, MaxLength(20)] public string Status { get; set; } = "Draft";
    [MaxLength(1000)] public string? Notes { get; set; }
    [MaxLength(450)] public string? CreatedByUserId { get; set; }
    [MaxLength(150)] public string? CreatedByName { get; set; }
    [MaxLength(450)] public string? VerifiedByUserId { get; set; }
    [MaxLength(150)] public string? VerifiedByName { get; set; }
    public DateTime? VerifiedOnUtc { get; set; }
    [MaxLength(450)] public string? ApprovedByUserId { get; set; }
    [MaxLength(150)] public string? ApprovedByName { get; set; }
    public DateTime? ApprovedOnUtc { get; set; }
    [MaxLength(450)] public string? PaidByUserId { get; set; }
    [MaxLength(150)] public string? PaidByName { get; set; }
    public DateTime? PaidOnUtc { get; set; }
    [MaxLength(40)] public string? RoznamchaBatchReference { get; set; }
    public DateTime? RoznamchaPostedOnUtc { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public ICollection<PayrollLine> Lines { get; set; } = new List<PayrollLine>();
}

[Table("PayrollLines")]
public sealed class PayrollLine : ITenantEntity
{
    /// <summary>Lossless legacy payroll source, including blank cells and signed adjustments.</summary>
    public string? SourceSnapshotJson { get; set; }
    /// <summary>Display the imported source until an explicit payroll recalculation replaces it.</summary>
    public bool UseSourceSnapshot { get; set; }
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    public int? OrganizationId { get; set; }
    public long PayrollRunId { get; set; }
    public Guid PersonId { get; set; }
    public Guid? StaffId { get; set; }
    [Required, MaxLength(50)] public string EmployeeNumber { get; set; } = string.Empty;
    [Required, MaxLength(200)] public string FullName { get; set; } = string.Empty;
    [MaxLength(150)] public string? Designation { get; set; }
    [MaxLength(150)] public string? Department { get; set; }
    public DateOnly? DateOfJoining { get; set; }
    public DateOnly? ScaleDate { get; set; }
    [MaxLength(80)] public string? Scale { get; set; }
    [MaxLength(50)] public string? ContractType { get; set; }
    public int? ContractId { get; set; }
    public int Month { get; set; }
    public int Year { get; set; }
    /// <summary>Scale / HR basic (display). Pay basis uses CurrentPay priority into BasicSalary.</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal ScaleBasicSalary { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal IncrementSalary { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal MaxSalary { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal CurrentPay { get; set; }
    /// <summary>Legacy Total_Increment monetary amount. The property name is retained for schema compatibility.</summary>
    public int ScaleIncrementCount { get; set; }
    /// <summary>Payroll pay basis (CurrentPay → Basic → Scale Current → Scale Basic).</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal BasicSalary { get; set; }
    /// <summary>Legacy Adjust_Amt from PayrollMonthlyAdjustments (approved).</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal MonthlyAdjustmentAmount { get; set; }
    /// <summary>Legacy LoanAmt snapshot for the month.</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal LoanAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal GeneralAllowanceAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal ApptAllowanceAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal ShiftAllowanceAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal MedicalAllowanceAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal NightAllowanceAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TelephoneAllowanceAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TransportAllowanceAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal AllowanceAmount { get; set; }
    /// <summary>Copied from PersonHrProfiles.SalaryAdjustment at generate time.</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal SalaryAdjustment { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? PeriodAdjustmentAmount { get; set; }
    [MaxLength(1000)] public string? PeriodAdjustmentRemarks { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal AssessmentAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal EmployerBenefitAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal StaffBenefitDeduction { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal BonusAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal OvertimeAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal AttendanceDeduction { get; set; }
    public bool IsAttendanceDeductionActive { get; set; } = true;
    [Column(TypeName = "decimal(18,2)")] public decimal AttendanceAdjustment { get; set; }
    public bool IsAttendanceAdjustmentApproved { get; set; }
    [MaxLength(255)] public string? AttendanceAdjustmentRemarks { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TaxableIncome { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TaxAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal EmployeeEobiAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal EmployerEobiAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal OtherDeduction { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal GrossPay { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TotalDeduction { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal NetPay { get; set; }
    public bool IsPending { get; set; }
    public int PendingReviewDays { get; set; }
    public bool IsApproved { get; set; }
    public bool IsPaid { get; set; }
    public DateTime? PaidOnUtc { get; set; }
    [MaxLength(500)] public string? Remarks { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public PayrollRun? PayrollRun { get; set; }
}

/// <summary>Immutable audit history for payroll register values and workflow transitions.</summary>
[Table("tblStaffPayRollLogs")]
public sealed class StaffPayRollLog : ITenantEntity
{
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    public int? StaffPayRollId { get; set; }
    public long? PayrollRunId { get; set; }
    public long? PayrollLineId { get; set; }
    [MaxLength(50)] public string? LTNO { get; set; }
    public int? SalMonth { get; set; }
    public int? Year { get; set; }
    [Required, MaxLength(50)] public string Action { get; set; } = string.Empty;
    [MaxLength(1000)] public string? ChangedFields { get; set; }
    public string? OldValuesJson { get; set; }
    public string? NewValuesJson { get; set; }
    [MaxLength(1000)] public string? Reason { get; set; }
    [MaxLength(450)] public string? ChangedByUserId { get; set; }
    [MaxLength(150)] public string? ChangedByName { get; set; }
    public DateTime ChangedOnUtc { get; set; } = DateTime.UtcNow;
}

[Table("EobiSettings")]
public sealed class EobiSetting : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal EmployeeRatePercentage { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal EmployerRatePercentage { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal MinimumWage { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal MaximumContributionBase { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

[Table("PayrollTaxSlabs")]
public sealed class PayrollTaxSlab : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(20)] public string TaxYear { get; set; } = string.Empty;
    /// <summary>Display name from legacy Tax Rules (e.g. Slab 1).</summary>
    [Required, MaxLength(80)] public string SlabName { get; set; } = string.Empty;
    [Column(TypeName = "decimal(18,2)")] public decimal FromAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? ToAmount { get; set; }
    /// <summary>PlatformTypes.RateTypes name (e.g. Percentage).</summary>
    [MaxLength(80)] public string? RateType { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? FixedTaxAmount { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal RatePercentage { get; set; }
    /// <summary>Optional total tax display field from legacy Tax Rules grid.</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal? TotTax { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

/// <summary>Staff annual/period tax calculation rows (legacy Staff Tax / Cal Tax).</summary>
[Table("PayrollStaffTaxes")]
public sealed class PayrollStaffTax : ITenantEntity
{
    [Key] public long Id { get; set; }
    /// <summary>Repeated legacy Id from the Staff Tax register; not the tax-row key or HR staff key.</summary>
    public long? LegacyStaffTaxId { get; set; }
    public int TenantId { get; set; }
    public Guid PersonId { get; set; }
    public Guid StaffId { get; set; }
    [MaxLength(50)] public string? StaffNumber { get; set; }
    [Required, MaxLength(80)] public string TaxRef { get; set; } = string.Empty;
    [Required, MaxLength(200)] public string FullName { get; set; } = string.Empty;
    [MaxLength(200)] public string? Department { get; set; }
    [MaxLength(200)] public string? Designation { get; set; }
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    [MaxLength(30)] public string Frequency { get; set; } = "Monthly";
    [Column(TypeName = "decimal(18,2)")] public decimal MonthlyPay { get; set; }
    public int TotMonth { get; set; } = 12;
    [Column(TypeName = "decimal(18,2)")] public decimal IncomePay { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal ExtraAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TaxableIncome { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TaxAmount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? TaxAdjustment { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal NetTax { get; set; }
    public int PayMonth { get; set; } = 12;
    [Column(TypeName = "decimal(18,2)")] public decimal MonthlyTaxAmt { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal MonthlyNetTax { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal DedPercentage { get; set; } = 100;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

/// <summary>
/// Tenant Staff Tax eligibility only.
/// <c>MinTaxAmt</c> = minimum monthly salary to include a person on Staff Tax list / Staff ID dropdown.
/// Does not add, subtract, or floor tax — slabs alone calculate tax.
/// </summary>
[Table("PayrollTaxParameters")]
public sealed class PayrollTaxParameter : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    /// <summary>Minimum monthly pay required to appear on Staff Tax (legacy column name MinTaxAmt).</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal MinTaxAmt { get; set; }
    [Column(TypeName = "decimal(9,4)")] public decimal DedPercentage { get; set; } = 100;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

[Table("EobiEligibilities")]
public sealed class EobiEligibility : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    public Guid PersonId { get; set; }
    [MaxLength(50)] public string? EobiNumber { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool IsEligible { get; set; } = true;
    [MaxLength(500)] public string? Remarks { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public Person? Person { get; set; }
}

/// <summary>Staff monthly EOBI contribution rows (legacy StaffMonthlyEOBI / vgetStaffMonthlyEOBI).</summary>
[Table("StaffMonthlyEobis")]
public sealed class StaffMonthlyEobi : ITenantEntity
{
    [Key] public long Id { get; set; }
    public int TenantId { get; set; }
    public Guid PersonId { get; set; }
    public Guid StaffId { get; set; }
    [MaxLength(50)] public string? StaffNumber { get; set; }
    [Required, MaxLength(200)] public string FullName { get; set; } = string.Empty;
    [MaxLength(200)] public string? Department { get; set; }
    [MaxLength(200)] public string? Designation { get; set; }
    public DateOnly? DateOfJoining { get; set; }
    [MaxLength(80)] public string? EobiRef { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal SalaryBase { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal CompanyShare { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal StaffShare { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal TotalAmount { get; set; }
    public int Month { get; set; }
    public int Year { get; set; }
    [MaxLength(500)] public string? Remarks { get; set; }
    public bool IsApproved { get; set; }
    public bool IsPaid { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

[Table("PayScaleRuleRegistrations")]
public sealed class PayScaleRuleRegistration : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(30)] public string RuleType { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    public DateTime DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

/// <summary>
/// Tenant payroll grid cell styles (legacy Current/Gross/Net/change highlights).
/// Category ColumnHighlight = fixed column background; ChangeHighlight = value changed vs previous month.
/// </summary>
[Table("PayrollGridStyleRules")]
public sealed class PayrollGridStyleRule : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    /// <summary>ColumnHighlight | ChangeHighlight</summary>
    [Required, MaxLength(40)] public string Category { get; set; } = "ColumnHighlight";
    /// <summary>FE dataField e.g. currentPay, grossPay, netPay; or * for any-change yellow.</summary>
    [Required, MaxLength(80)] public string ColumnKey { get; set; } = string.Empty;
    [Required, MaxLength(80)] public string Caption { get; set; } = string.Empty;
    [Required, MaxLength(20)] public string BackgroundColor { get; set; } = "#FFFFFF";
    [Required, MaxLength(20)] public string FontColor { get; set; } = "#0F172A";
    public int DisplayOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

[Table("PayScaleAllowances")]
public sealed class PayScaleAllowance : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(30)] public string AllowanceReference { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    public int? SalaryScaleId { get; set; }
    public int AllowanceTypeId { get; set; }
    public int? DesignationId { get; set; }
    public int? ShiftLookupValueId { get; set; }
    [MaxLength(50)] public string? ContractType { get; set; }
    [MaxLength(50)] public string? FrequencyType { get; set; }
    [MaxLength(50)] public string? RateType { get; set; }
    [MaxLength(50)] public string? PayType { get; set; }
    [Column(TypeName = "decimal(18,4)")] public decimal PayValue { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? CalculatedValue { get; set; }
    [Required, MaxLength(20)] public string AllowanceCategory { get; set; } = "GENERAL";
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public SalaryScale? SalaryScale { get; set; }
    public AllowanceType? AllowanceType { get; set; }
    public Designation? Designation { get; set; }
    public AppLookupValue? ShiftLookupValue { get; set; }
}

[Table("PayScaleTadas")]
public sealed class PayScaleTada : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(100)] public string TadaReference { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    public int SalaryScaleId { get; set; }
    public int TadaTypeId { get; set; }
    [MaxLength(50)] public string? ContractType { get; set; }
    [MaxLength(50)] public string? FrequencyType { get; set; }
    [MaxLength(50)] public string? RateType { get; set; }
    [Column(TypeName = "decimal(18,4)")] public decimal PayValue { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal CalculatedValue { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public SalaryScale? SalaryScale { get; set; }
    public TadaType? TadaType { get; set; }
}

[Table("PayScaleLeaves")]
public sealed class PayScaleLeave : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(100)] public string LeaveReference { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    public int SalaryScaleId { get; set; }
    public int LeaveTypeId { get; set; }
    [MaxLength(50)] public string? ContractType { get; set; }
    [MaxLength(50)] public string? FrequencyType { get; set; }
    [MaxLength(50)] public string? RateType { get; set; }
    [Column(TypeName = "decimal(18,4)")] public decimal TotalLeave { get; set; }
    [MaxLength(50)] public string? ApplicableType { get; set; }
    [Column(TypeName = "decimal(18,4)")] public decimal ApplicableAfter { get; set; }
    [MaxLength(50)] public string? ValueType { get; set; }
    [MaxLength(50)] public string? Type { get; set; }
    [Column(TypeName = "decimal(18,4)")] public decimal ApplicableValue { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public SalaryScale? SalaryScale { get; set; }
    public LeaveType? LeaveType { get; set; }
}

[Table("PayRules")]
public sealed class PayRule : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(30)] public string Code { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    [MaxLength(50)] public string RuleType { get; set; } = "Standard";
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    [Required, MaxLength(20)] public string WorkingDaysBasis { get; set; } = "Scheduled";
    public int FixedWorkingDays { get; set; }
    [Column(TypeName = "decimal(6,2)")] public decimal WorkingHoursPerDay { get; set; } = 9;
    [Column(TypeName = "decimal(6,2)")] public decimal OvertimeMultiplier { get; set; } = 1.5m;
    [Required, MaxLength(20)] public string RoundingMode { get; set; } = "Nearest";
    public bool IsActive { get; set; } = true;
    [MaxLength(500)] public string? Description { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
}

[Table("SalaryPackages")]
public sealed class SalaryPackage : ITenantEntity
{
    [Key] public int Id { get; set; }
    public int TenantId { get; set; }
    [Required, MaxLength(30)] public string Code { get; set; } = string.Empty;
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    public int SalaryScaleId { get; set; }
    public int PayRuleId { get; set; }
    [MaxLength(100)] public string? AllowanceReference { get; set; }
    [MaxLength(100)] public string? TadaReference { get; set; }
    [MaxLength(100)] public string? LeaveReference { get; set; }
    public bool IsActive { get; set; } = true;
    [MaxLength(500)] public string? Description { get; set; }
    public DateTime CreatedOnUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedOnUtc { get; set; }
    public SalaryScale? SalaryScale { get; set; }
    public PayRule? PayRule { get; set; }
}
