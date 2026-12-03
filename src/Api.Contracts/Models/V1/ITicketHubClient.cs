using Domain.Shared;

namespace Api.Contracts.Models.V1;

public interface ITicketHubClient
{
    Task ReceiveMessageChunk(TicketMessageChunkEvent chunk);

    Task ReceiveMessagePersisted(TicketMessageSyncItem message);

    Task ReceiveStatusUpdated(TicketStatusUpdatedEvent status);
}

public interface ITicketHubServer
{
    Task Join(Guid ticketId);

    Task Leave(Guid ticketId);
}

public record TicketMessageChunkEvent(
    Guid TicketId,
    Guid MessageId,
    TicketMessageSender Sender,
    string? SourceName,
    string TextDelta,
    bool IsCompleted);

public record TicketStatusUpdatedEvent(
    Guid TicketId,
    TicketStatus Status,
    DateTimeOffset UpdatedAt);