using AgentGovernance;
using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;
using System.Security;
using System.Text.Json;

namespace Api.AI;

public class CustomDelegatingChatClient(
    IChatClient chatClient,
    GovernanceKernel governanceKernel) : DelegatingChatClient(chatClient)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        EnforceGovernance(messages, options);
        return await base.GetResponseAsync(messages, options, cancellationToken);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        EnforceGovernance(messages, options);

        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            yield return update;
        }
    }

    private void EnforceGovernance(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        if (options?.AdditionalProperties == null
            || !options.AdditionalProperties.TryGetValue("AgentId", out var aId)
            || string.IsNullOrWhiteSpace(aId?.ToString()))
        {
            throw new ArgumentException("Governance Violation: Any execution via CustomDelegatingChatClient must define a non-empty 'AgentId' in ChatOptions.AdditionalProperties.");
        }

        string agentId = aId.ToString()!;
        string operationName = options.AdditionalProperties.TryGetValue("ToolName", out var tName) && !string.IsNullOrWhiteSpace(tName?.ToString())
            ? tName.ToString()!
            : "ChatCompletion";

        // Inspect all trailing User or Tool messages since the last Assistant/System turn
        // so parallel tool results are all scanned without re-evaluating prior history turns.
        var latestTurnMessages = messages
            .Reverse()
            .TakeWhile(m => m.Role == ChatRole.User || m.Role == ChatRole.Tool)
            .Reverse();

        foreach (var message in latestTurnMessages)
        {
            if (message.Role == ChatRole.User && !string.IsNullOrWhiteSpace(message.Text))
            {
                EvaluatePayload(agentId, operationName, message.Text);
            }
            else if (message.Role == ChatRole.Tool)
            {
                foreach (var toolResult in message.Contents.OfType<FunctionResultContent>())
                {
                    if (toolResult.Result is null)
                    {
                        continue;
                    }

                    string payload = toolResult.Result is string s
                        ? s
                        : JsonSerializer.Serialize(toolResult.Result);

                    if (!string.IsNullOrWhiteSpace(payload))
                    {
                        EvaluatePayload(agentId, operationName, payload);
                    }
                }
            }
        }
    }

    private void EvaluatePayload(string agentId, string operationName, string payload)
    {
        var governanceResult = governanceKernel.EvaluateToolCall(
            agentId: agentId,
            toolName: operationName,
            args: new Dictionary<string, object> { ["input"] = payload });

        if (!governanceResult.Allowed)
        {
            throw new SecurityException($"Agent Governance Blocked Execution. Reason: {governanceResult.Reason}");
        }
    }
}
