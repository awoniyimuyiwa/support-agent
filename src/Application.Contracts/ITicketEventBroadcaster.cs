using Domain;
using Domain.Shared;

namespace Application.Contracts;

public interface ITicketEventBroadcaster
{
    Task BroadcastMessageChunk(
        TicketMessageChunkEventDto chunk,
        CancellationToken cancellationToken = default);

    Task BroadcastMessagePersisted(
        TicketMessagePersistedEventDto messageEvent,
        CancellationToken cancellationToken = default);

    Task BroadcastTicketStatusUpdated(
        TicketStatusUpdatedEventDto statusEvent,
        CancellationToken cancellationToken = default);
}

public record TicketMessageChunkEventDto(
    Guid TicketId,
    Guid MessageId,
    TicketMessageSender Sender,
    string? SourceName,
    string TextDelta,
    bool IsCompleted);

public record TicketMessagePersistedEventDto(
    TicketMessageDto Message);

public record TicketStatusUpdatedEventDto(
    Guid TicketId,
    TicketStatus Status,
    DateTimeOffset UpdatedAt);

