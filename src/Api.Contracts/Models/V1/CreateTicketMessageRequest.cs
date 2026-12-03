using Api.Contracts.Attributes;
using System.ComponentModel.DataAnnotations;

namespace Api.Contracts.Models.V1;

public record CreateTicketMessageRequest(
   [Required]
   [UniqueMax(maxLength: Constants.MaxLengthOfList, UniquePropertyName = nameof(CreateTicketMessageRequestItem.Id))] 
   List<CreateTicketMessageRequestItem> Items)
{
    public List<CreateTicketMessageRequestItem> Items { get; init; } = Items ?? [];
}

public record CreateTicketMessageRequestItem(
    [RequiredNotDefault] Guid Id,
    [RequiredNotDefault] Guid TicketId,
    [Required, MaxLength(Domain.Shared.Constants.MessageMaxLength)] string Content,
    [RequiredNotDefault] DateTimeOffset CreatedAt);
