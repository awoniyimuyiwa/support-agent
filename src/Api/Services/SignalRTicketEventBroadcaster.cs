using Api.Contracts.Models.V1;
using Api.Extensions;
using Api.Hubs;
using Application.Contracts;
using Domain.Shared;
using Microsoft.AspNetCore.SignalR;

namespace Api.Services;

public class SignalRTicketEventBroadcaster(
    IHubContext<TicketHub, ITicketHubClient> hubContext) : ITicketEventBroadcaster
{
    private static bool IsCustomerVisible(TicketMessageSender sender) =>
        sender is TicketMessageSender.User
            or TicketMessageSender.Assistant
            or TicketMessageSender.Admin;

    public async Task BroadcastMessageChunk(
        TicketMessageChunkEventDto chunk,
        CancellationToken cancellationToken = default)
    {
        var groups = IsCustomerVisible(chunk.Sender)
            ? [TicketHub.UserGroup(chunk.TicketId), TicketHub.AdminGroup(chunk.TicketId)]
            : new[] { TicketHub.AdminGroup(chunk.TicketId) };

        await hubContext.Clients
            .Groups(groups) 
            .ReceiveMessageChunk(new TicketMessageChunkEvent(
                chunk.TicketId,
                chunk.MessageId,
                chunk.Sender,
                chunk.SourceName,
                chunk.TextDelta,
                chunk.IsCompleted));
    }

    public async Task BroadcastMessagePersisted(
        TicketMessagePersistedEventDto messageEvent,
        CancellationToken cancellationToken = default)
    {
        var model = messageEvent.Message.Model;
        var groups = IsCustomerVisible(model.Sender)
            ? [TicketHub.UserGroup(model.TicketId), TicketHub.AdminGroup(model.TicketId)]
            : new[] { TicketHub.AdminGroup(model.TicketId) };

        await hubContext.Clients
            .Groups(groups)
            .ReceiveMessagePersisted(model);
    }

    public async Task BroadcastTicketStatusUpdated(
        TicketStatusUpdatedEventDto statusEvent,
        CancellationToken cancellationToken = default)
    {
        var payload = new TicketStatusUpdatedEvent(
            statusEvent.TicketId,
            statusEvent.Status,
            statusEvent.UpdatedAt);

        await hubContext.Clients
            .Groups(
                TicketHub.UserGroup(statusEvent.TicketId),
                TicketHub.AdminGroup(statusEvent.TicketId),
                TicketHub.AllAdminsGroup)
            .ReceiveStatusUpdated(payload);
    }
}
