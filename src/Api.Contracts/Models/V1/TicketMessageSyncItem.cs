using Domain.Shared;

namespace Api.Contracts.Models.V1;

public record TicketMessageSyncItem(
    Guid Id,
    Guid TicketId,
    string Content,
    TicketMessageSender Sender,
    string? SourceName,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool IsDeleted) : ISyncableModel;