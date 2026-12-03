using Application.Contracts;
using Application.Contracts.BackgroundJobs;
using Domain;
using Domain.Shared;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

namespace Application.Services;

class TicketService(
    IBackgroundJobManager backgroundJobManager,
    ITicketEventBroadcaster broadcaster,
    ITicketRepository ticketRepository,
    IUnitOfWork uow,
    IAuditLogManager auditLogManager,
    TimeProvider timeProvider,
    [FromKeyedServices(Constants.AuditLogJsonSerializationOptionsName)] JsonSerializerOptions auditJsonSerializerOptions)
    : BaseService(auditLogManager, timeProvider, auditJsonSerializerOptions), ITicketService
{
    public async Task<IReadOnlyCollection<TicketMessageDto>> AddMessages(
        IReadOnlyCollection<CreateTicketMessageDto> dtos,
        long userId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        if (dtos.Count == 0)
        {
            return [];
        }

        var orderedDtos = dtos
            .OrderBy(x => x.CreatedAt)
            .ToList();

        var ticketIds = dtos
            .Select(d => d.TicketId)
            .Distinct()
            .ToList();

        var idTicketMap = await ticketRepository.GetByIds(
            ticketIds,
            cancellationToken: cancellationToken);

        var now = _timeProvider.GetUtcNow();
        var sender = isAdmin ? TicketMessageSender.Admin : TicketMessageSender.User;
        var createdMessages = new List<(TicketMessage Message, Guid TicketExternalId)>(dtos.Count);
        var latestMessageByTicket = new Dictionary<Guid, TicketMessage>();

        int offsetMs = 0;
        foreach (var dto in orderedDtos)
        {
            var ticket = idTicketMap[dto.TicketId];
            var sequentialTime = now.AddMilliseconds(offsetMs++);

            var message = new TicketMessage(
                dto.Id,
                dto.Content.Trim(),
                sender,
                ticket,
                userId: userId)
            {
                CreatedAt = sequentialTime,
                UpdatedAt = sequentialTime
            };

            ticketRepository.AddMessage(message);
            ticket.UpdatedAt = sequentialTime;

            createdMessages.Add((message, ticket.ExternalId));
            latestMessageByTicket[ticket.ExternalId] = message;
        }

        // Enqueue a single AI job per ticket pointing to the latest message in the batch
        if (!isAdmin)
        {
            foreach (var (ticketExternalId, latestMessage) in latestMessageByTicket)
            {
                backgroundJobManager.Enqueue(
                    new TicketMessageCreated(ticketExternalId, latestMessage.ExternalId),
                    maxRetries: 3,
                    sourceId: latestMessage.ExternalId);
            }
        }

        await uow.SaveChanges(cancellationToken);

        var result = createdMessages
            .Select(t => new TicketMessageDto(
                t.Message.ExternalId,
                t.TicketExternalId,
                t.Message.Content,
                t.Message.Sender,
                t.Message.SourceName,
                UserId: null, // doesn't need to be exposed here
                t.Message.CreatedAt,
                t.Message.UpdatedAt,
                t.Message.IsDeleted))
        .ToList();

        foreach (var messageDto in result)
        {
            await broadcaster.BroadcastMessagePersisted(
                new TicketMessagePersistedEventDto(messageDto),
                cancellationToken);
        }

        return result;
    }

    public async Task<IReadOnlyCollection<TicketDto>> Sync(
        TicketSyncDto input,
        long userId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        if (input.Items.Count == 0) { return []; }

        var conflicts = new List<TicketDto>();

        var ids = input.Items
            .Select(x => x.Id) 
            .ToList();

        var idTicketMap = await ticketRepository.GetByIds(
            ids,
            includes: [nameof(Ticket.User)],
            ignoreQueryFilters: true,
            cancellationToken);

        foreach (var ticketDto in input.Items)
        {
            if (idTicketMap.TryGetValue(ticketDto.Id, out var ticket))
            {
                // Non-admins cannot modify tickets that don't belong to them
                if (!isAdmin && ticket.UserId != userId)
                {
                    // Handle edge cases where a user (e.g., a recently demoted admin) attempts to modify 
                    // an unauthorized ticket. Instead of silently skipping, return the DTO flagged as 
                    // deleted so the client application knows how to process the sync conflict.
                    conflicts.Add(new TicketDto(
                        ticketDto.Id,
                        ticket.User.ExternalId,
                        ticketDto.Description,
                        ticketDto.Priority,
                        ticketDto.Status,
                        ticketDto.Title,
                        ticketDto.CreatedAt,
                        ticketDto.UpdatedAt,
                        ticketDto.ConcurrencyStamp, // Same concurrency stamp
                        IsDeleted: true)); // Mark as deleted
                    continue;
                }

                // Non-admins cannot modify a ticket that is no longer Open
                if (!isAdmin && ticket.Status != TicketStatus.Open)
                {
                    // This forces the client to overwrite the local draft
                    conflicts.Add(new TicketDto(
                        ticket.ExternalId,
                        ticket.User.ExternalId,
                        ticket.Description,
                        ticket.Priority,
                        ticket.Status,
                        ticket.Title,
                        ticket.CreatedAt,
                        ticket.UpdatedAt,
                        ticket.ConcurrencyStamp,
                        ticket.IsDeleted));
                    continue;
                }

                // True client-vs-server collision matching
                if (ticket.ConcurrencyStamp != ticketDto.ConcurrencyStamp
                    && input.Behavior != SyncBehavior.ClientWins)
                {
                    conflicts.Add(new TicketDto(
                        ticket.ExternalId,
                        ticket.User.ExternalId,
                        ticket.Description,
                        ticket.Priority,
                        ticket.Status,
                        ticket.Title,
                        ticket.CreatedAt,
                        ticket.UpdatedAt,
                        ticket.ConcurrencyStamp,
                        ticket.IsDeleted));
                    continue;
                }

                ticket.Description = ticketDto.Description;
                ticket.Title = ticketDto.Title;
                ticket.IsDeleted = ticketDto.IsDeleted;

                // Only admins can change priority and status
                if (isAdmin)
                {
                    ticket.Priority = ticketDto.Priority;
                    ticket.Status = ticketDto.Status;
                }

                ticketRepository.Update(ticket);
            }
            else
            {
                // Row generated completely offline by field worker
                // Priority and status already sanitized to default values for non admins at the API via model mapping extensions
                var newTicket = new Ticket(
                    ticketDto.Id,
                    ticketDto.Description,
                    ticketDto.Priority,
                    ticketDto.Status,
                    ticketDto.Title,
                    userId)
                {
                    IsDeleted = ticketDto.IsDeleted
                };

                ticketRepository.Add(newTicket);
            }
        }

        await uow.SaveChanges(cancellationToken);

        return [.. conflicts];
    }
}

