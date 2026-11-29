using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;

namespace Web.Client.Models;

public class DocumentModel
{
    [Required]
    [StringLength(Domain.Shared.Constants.StringMaxLength)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [Display(Name = "Category")]
    public Guid? CategoryId { get; set; }

    public string? ConcurrencyStamp { get; set; }

    public string? LocalConcurrencyStamp { get; set; }
}