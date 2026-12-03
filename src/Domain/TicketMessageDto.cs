using Domain.Shared;

namespace Domain;

public record TicketMessageDto(
    Guid Id,
    Guid TicketId,
    string Content,
    TicketMessageSender Sender,
    string? SourceName,
    long? UserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool IsDeleted = false);

public record InternalTicketMessageDto(
    long InternalId,
    Guid ExternalId,
    Guid TicketExternalId,
    string Content,
    TicketMessageSender Sender,
    string? SourceName,
    long? UserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool IsDeleted = false) : TicketMessageDto(
        Id: ExternalId,
        TicketId: TicketExternalId,
        Content,
        Sender,
        SourceName,
        UserId,
        CreatedAt,
        UpdatedAt,
        IsDeleted), IHasInternalCursor, IHasInternalDeltaCursor;
