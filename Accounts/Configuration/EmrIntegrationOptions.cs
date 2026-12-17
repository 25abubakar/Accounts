namespace Accounts.Configuration;

/// <summary>Read-only EMR SQL integration (legacy vgetPTAppointments parity).</summary>
public sealed class EmrIntegrationOptions
{
    public const string SectionName = "Emr";

    /// <summary>EMR practice id used in vgetPTAppointments (legacy default 55).</summary>
    public int PracticeId { get; set; } = 55;

    /// <summary>When the client omits dates, sync from (today - N days) through today.</summary>
    public int DefaultLookbackDays { get; set; } = 3;

    /// <summary>Primary insurance row filter on vgetpatientInsurance (legacy InsuranceTypeId = 1).</summary>
    public int PrimaryInsuranceTypeId { get; set; } = 1;
}