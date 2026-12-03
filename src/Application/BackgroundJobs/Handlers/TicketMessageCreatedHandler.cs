using Application.Contracts;
using Application.Contracts.BackgroundJobs;
using Domain;
using Domain.Shared;
using Domain.Shared.BackgroundJobs;
using Microsoft.Extensions.Logging;

namespace Application.BackgroundJobs.Handlers;

[BackgroundJobHandler(BackgroundJobType.TicketMessageCreated)]
class TicketMessageCreatedHandler(
    ITicketEventBroadcaster broadcaster,
    ILogger<TicketMessageCreatedHandler> logger,
    ISupportAgentRunner supportAgentRunner,
    ITicketRepository ticketRepository,
    TimeProvider timeProvider,
    IUnitOfWork unitOfWork) : BackgroundJobHandler<TicketMessageCreated>
{
    protected override async Task Handle(
        Guid id,
        TicketMessageCreated data,
        CancellationToken cancellationToken = default)
    {
        // Short-lived DB read: load ticket + check if a newer user message already superseded this job
        var ticketDto = await ticketRepository.Get(
            t => t.ExternalId == data.TicketId && !t.IsDeleted,
            cancellationToken);

        if (ticketDto is null)
        {
            logger.LogWarning("Ticket {TicketId} not found for message {MessageId}.", data.TicketId, data.MessageId);
            return;
        }

        // Skip AI auto-reply if a human admin already closed or escalated the ticket
        if (ticketDto.Status is TicketStatus.Closed or TicketStatus.Escalated)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Skipping AI reply for Ticket {TicketId} because status is {Status}.", data.TicketId, ticketDto.Status);
            }
            return;
        }

        var latestUserMessageId = await ticketRepository.GetLatestUserMessageId(
            ticketDto.Id,
            cancellationToken);

        if (latestUserMessageId is not null && latestUserMessageId != data.MessageId)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation(
                    "Skipping stale AI job for message {MessageId} on Ticket {TicketId}; newer message {LatestMessageId} will handle the burst.",
                    data.MessageId,
                    data.TicketId,
                    latestUserMessageId);
            }
            return;
        }

        var recentMessages = await ticketRepository.GetRecentMessages(
            ticketDto.Id,
            limit: 10,
            cancellationToken);

        var history = recentMessages
            .Select(m => new SupportAgentMessageInputDto(m.Sender, m.Content))
            .ToList();

        // Slow AI I/O (no DB connection held open during inference)
        var executionResult = await supportAgentRunner.GenerateReply(
            new SupportAgentExecutionRequestDto(
                ticketDto.Id,
                TicketTitle: ticketDto.Title,
                TicketDescription: ticketDto.Description,
                ConversationHistory: history,
                UserId: ticketDto.CreatedByUserId.ToString(),
                TenantId: string.Empty,
                Roles: []),
            cancellationToken);

        // Re-check before writing: discard stale reply if user sent another message while handler was running
        var currentLatestUserMessageId = await ticketRepository.GetLatestUserMessageId(
            ticketDto.Id,
            cancellationToken);

        if (currentLatestUserMessageId is not null && currentLatestUserMessageId != data.MessageId)
        {
            return;
        }

        // Short-lived DB write: persist internal tool/agent traces + final Assistant reply
        var ticket = await ticketRepository.Find(
            t => t.ExternalId == data.TicketId,
            forUpdate: true,
            cancellationToken: cancellationToken);

        if (ticket is null) { return; }

        var now = timeProvider.GetUtcNow();
        int offsetMs = 0;
        var persistedMessages = new List<TicketMessageDto>();

        foreach (var trace in executionResult.InternalTraces)
        {
            var traceTime = now.AddMilliseconds(offsetMs++);
            var traceMessage = new TicketMessage(
                Guid.NewGuid(),
                trace.Content,
                trace.Sender,
                ticket,
                sourceName: trace.SourceName)
            {
                CreatedAt = traceTime,
                UpdatedAt = traceTime
            };

            ticketRepository.AddMessage(traceMessage);
            persistedMessages.Add(new TicketMessageDto(
                traceMessage.ExternalId,
                ticket.ExternalId,
                traceMessage.Content,
                traceMessage.Sender,
                traceMessage.SourceName,
                UserId: null,
                traceMessage.CreatedAt,
                traceMessage.UpdatedAt,
                traceMessage.IsDeleted)); 
        }

        if (!string.IsNullOrWhiteSpace(executionResult.FinalReply))
        {
            var replyTime = now.AddMilliseconds(offsetMs++);
            var replyMessage = new TicketMessage(
                executionResult.ReplyMessageId,
                executionResult.FinalReply.Trim(),
                TicketMessageSender.Assistant,
                ticket,
                sourceName: executionResult.SourceName)
            {
                CreatedAt = replyTime,
                UpdatedAt = replyTime
            };

            ticketRepository.AddMessage(replyMessage);
            persistedMessages.Add(new TicketMessageDto(
                replyMessage.ExternalId,
                ticket.ExternalId,
                replyMessage.Content,
                replyMessage.Sender,
                replyMessage.SourceName,
                UserId: null,
                replyMessage.CreatedAt,
                replyMessage.UpdatedAt,
                replyMessage.IsDeleted));
        }

        if (offsetMs > 0)
        {
            ticket.UpdatedAt = now.AddMilliseconds(offsetMs);
            await unitOfWork.SaveChanges(cancellationToken);

            foreach (var persisted in persistedMessages)
            {
                await broadcaster.BroadcastMessagePersisted(
                    new TicketMessagePersistedEventDto(persisted),
                    cancellationToken);
            }
        }
    }
}
