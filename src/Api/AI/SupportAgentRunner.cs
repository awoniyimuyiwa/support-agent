using Application.Contracts;
using Domain.Shared;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Text.Json;

namespace Api.AI;

public class SupportAgentRunner(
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

        var response = await supportAgent.RunAsync(
            messages, 
            options: runOptions,
            cancellationToken: cancellationToken);

        var traces = new List<SupportAgentTraceEntryDto>();
        foreach (var msg in response.Messages)
        {
            foreach (var call in msg.Contents.OfType<FunctionCallContent>())
            {
                traces.Add(new SupportAgentTraceEntryDto(
                    TicketMessageSender.InternalTool,
                    call.Name,
                    $"Tool Call: {call.Name}({JsonSerializer.Serialize(call.Arguments)})"));
            }

            foreach (var result in msg.Contents.OfType<FunctionResultContent>())
            {
                traces.Add(new SupportAgentTraceEntryDto(
                    TicketMessageSender.InternalTool,
                    result.CallId,
                    $"Tool Result: {result.Result}"));
            }
        }

        return new SupportAgentExecutionResultDto(
            response.Text ?? string.Empty,
            Constants.SupportAgentName,
            traces);
    }
}
