using Domain.Shared;

namespace Application.Contracts;

public interface ISupportAgentRunner
{
    Task<SupportAgentExecutionResultDto> GenerateReply(
        SupportAgentExecutionRequestDto request,
        CancellationToken cancellationToken = default);
}

public record SupportAgentMessageInputDto(
    TicketMessageSender Sender,
    string Content);

public record SupportAgentExecutionRequestDto(
    Guid TicketId,
    string TicketTitle,
    string TicketDescription,
    IReadOnlyList<SupportAgentMessageInputDto> ConversationHistory,
    string UserId,
    string TenantId,
    IReadOnlyList<string> Roles);

public record SupportAgentExecutionResultDto(
    Guid ReplyMessageId,
    string FinalReply,
    string SourceName,
    IReadOnlyList<SupportAgentTraceEntryDto> InternalTraces);

public record SupportAgentTraceEntryDto(
    TicketMessageSender Sender,
    string SourceName,
    string Content);