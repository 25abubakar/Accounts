using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Models;

// An optional PIN requirement belongs to the action, not to its current staff list.
[PrimaryKey(nameof(TenantId), nameof(ProcessCode), nameof(ActionCode))]
public sealed class WorkflowPinPolicy : ITenantEntity
{
    public int TenantId { get; set; }
    [MaxLength(50)] public string ProcessCode { get; set; } = "";
    [MaxLength(30)] public string ActionCode { get; set; } = "";
    public bool Required { get; set; }
    [MaxLength(450)] public string UpdatedByUserId { get; set; } = "";
    [ConcurrencyCheck] public DateTime UpdatedOnUtc { get; set; }
}
