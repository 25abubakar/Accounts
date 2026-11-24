using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Accounts.Models;

/// <summary>Read-only legacy row for resolving /Photos paths (dbo.tblDocuments).</summary>
[Table("tblDocuments")]
public sealed class LegacyTblDocument
{
    [Key]
    public int Id { get; set; }
    [Column("Doc_Ref")]
    [MaxLength(100)]
    public string? DocRef { get; set; }
    [MaxLength(500)]
    public string? DocPath { get; set; }
    [MaxLength(250)]
    public string? AttachmentName { get; set; }
}