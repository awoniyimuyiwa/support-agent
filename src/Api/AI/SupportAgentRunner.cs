using Application.Contracts;
using Domain.Shared;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Text;
using System.Text.Json;

namespace Api.AI;

public class SupportAgentRunner(
    ITicketEventBroadcaster broadcaster,
    [FromKeyedServices(Constants.SupportAgentName)] AIAgent supportAgent) : ISupportAgentRunner
{
    public async Task<SupportAgentExecutionResultDto> GenerateReply(
        SupportAgentExecutionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, $"""
                Ticket ExternalId: {request.TicketId}
                Title: {request.TicketTitle}
                Description: {request.TicketDescription}
                """)
        };

        foreach (var msg in request.ConversationHistory)
        {
            var role = msg.Sender == TicketMessageSender.Assistant
                ? ChatRole.Assistant
                : ChatRole.User;
            messages.Add(new ChatMessage(role, msg.Content));
        }

        var runOptions = new ChatClientAgentRunOptions(new ChatOptions
        {
            AdditionalProperties = new()
            {
                ["AgentId"] = Constants.SupportAgentId,
                [Constants.SupportAgentRequestContextKey] = new RequestContext(
                    request.UserId,
                    request.TenantId,
                    request.Roles)
            }
        });

        var replyMessageId = Guid.NewGuid();
        var fullTextBuilder = new StringBuilder();
        var traces = new List<SupportAgentTraceEntryDto>();
        var callNamesById = new Dictionary<string, string>();

        await foreach (var update in supportAgent.RunStreamingAsync(
            messages,
            options: runOptions,
            cancellationToken: cancellationToken))
        {
            if (!string.IsNullOrWhiteSpace(update.Text))
            {
                fullTextBuilder.Append(update.Text);

                await broadcaster.BroadcastMessageChunk(
                    new TicketMessageChunkEventDto(
                        request.TicketId,
                        replyMessageId,
                        TicketMessageSender.Assistant,
                        Constants.SupportAgentName,
                        update.Text,
                        false),
                    cancellationToken);
            }

            foreach (var call in update.Contents.OfType<FunctionCallContent>())
            {
                if (!string.IsNullOrWhiteSpace(call.CallId))
                {
                    callNamesById[call.CallId] = call.Name;
                }

                var content = $"Tool Call: {call.Name}({JsonSerializer.Serialize(call.Arguments)})";
                traces.Add(new SupportAgentTraceEntryDto(
                    TicketMessageSender.InternalTool,
                    call.Name,
                    content));

                await broadcaster.BroadcastMessageChunk(
                    new TicketMessageChunkEventDto(
                        request.TicketId,
                        Guid.NewGuid(),
                        TicketMessageSender.InternalTool,
                        call.Name,
                        content,
                        IsCompleted: true),
                    cancellationToken); 
            }

            foreach (var result in update.Contents.OfType<FunctionResultContent>())
            {
                var toolName = !string.IsNullOrEmpty(result.CallId) && callNamesById.TryGetValue(result.CallId, out var name)
                    ? name
                    : result.CallId ?? Constants.SupportAgentName;

                var content = $"Tool Result: {result.Result}";
                traces.Add(new SupportAgentTraceEntryDto(
                    TicketMessageSender.InternalTool,
                    toolName,
                    content));

                await broadcaster.BroadcastMessageChunk(
                    new TicketMessageChunkEventDto(
                        request.TicketId,
                        Guid.NewGuid(),
                        TicketMessageSender.InternalTool,
                        toolName,
                        content,
                        IsCompleted: true),
                    cancellationToken);
            }
        }

        if (fullTextBuilder.Length > 0)
        {
            await broadcaster.BroadcastMessageChunk(
                new TicketMessageChunkEventDto(
                    request.TicketId,
                    replyMessageId,
                    TicketMessageSender.Assistant,
                    Constants.SupportAgentName,
                    string.Empty,
                    IsCompleted: true),
                cancellationToken);
        }

        return new SupportAgentExecutionResultDto(
            replyMessageId,
            fullTextBuilder.ToString(),
            Constants.SupportAgentName,
            traces);
    }
}
