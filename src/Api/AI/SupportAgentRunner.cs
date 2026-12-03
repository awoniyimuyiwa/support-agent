using Api.AI.Models;
using Application.Contracts;
using Domain.Shared;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using System.Text;
using System.Text.Json;

namespace Api.AI;

public class SupportAgentRunner(
    ITicketEventBroadcaster broadcaster,
    [FromKeyedServices(Constants.TriageAgentName)] AIAgent triageAgent,
    [FromKeyedServices(Constants.SupportAgentName)] AIAgent supportAgent,
    [FromKeyedServices(Constants.QAAgentName)] AIAgent qaAgent) : ISupportAgentRunner
{
    private const int MaxQaAttempts = 3;

    public async Task<SupportAgentExecutionResultDto> GenerateReply(
        SupportAgentExecutionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var replyMessageId = Guid.NewGuid();
        var traces = new List<SupportAgentTraceEntryDto>();
        var finalReply = string.Empty;

        var triageExecutor = new TriageExecutor(
            triageAgent, 
            broadcaster,
            traces);

        var supportExecutor = new SupportExecutor(
            supportAgent, 
            broadcaster, 
            request, 
            traces);

        var qaExecutor = new QaExecutor(
            qaAgent, 
            broadcaster, 
            request, 
            traces, 
            MaxQaAttempts);

        var workflow = new WorkflowBuilder(triageExecutor)
            .AddEdge(triageExecutor, supportExecutor)
            .AddEdge(supportExecutor, qaExecutor)
            .AddEdge<QaOutcome>(
                source: qaExecutor,
                target: supportExecutor,
                condition: outcome => outcome is not null && !outcome.IsApproved && outcome.Attempt < MaxQaAttempts)
            .WithOutputFrom(qaExecutor)
            .Build();

        await using var run = await InProcessExecution.OpenStreamingAsync(
            workflow,
            cancellationToken: cancellationToken);

        await run.TrySendMessageAsync(request);

        await foreach (var evt in run.WatchStreamAsync(cancellationToken))
        {
            if (evt is WorkflowOutputEvent output
                && output.Data is QaOutcome finalOutcome)
            {
                finalReply = finalOutcome.FinalReply;
            }
        }

        if (!string.IsNullOrWhiteSpace(finalReply))
        {
            await broadcaster.BroadcastMessageChunk(
                new TicketMessageChunkEventDto(
                    request.TicketId,
                    replyMessageId,
                    TicketMessageSender.Assistant,
                    Constants.SupportAgentName,
                    finalReply,
                    IsCompleted: true),
                cancellationToken);
        }

        return new SupportAgentExecutionResultDto(
            replyMessageId,
            finalReply,
            Constants.SupportAgentName,
            traces);
    }

    public record TriageOutcome(string TriageSummary);

    public record SupportDraft(
        int Attempt, 
        string TriageSummary, 
        string ProposedReply, 
        IReadOnlyList<string> RetrievedContext);

    public sealed record QaOutcome(
        int Attempt, 
        bool IsApproved, 
        string TriageSummary, 
        string Feedback, 
        string FinalReply);

    private class TriageExecutor(
        AIAgent agent,
        ITicketEventBroadcaster broadcaster,
        List<SupportAgentTraceEntryDto> traces) : Executor<SupportAgentExecutionRequestDto, TriageOutcome>("TriageExecutor")
    {
        public override async ValueTask<TriageOutcome> HandleAsync(
            SupportAgentExecutionRequestDto input,
            IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            var prompt = $"""
                Classify this support ticket into one of the active document categories and assign it using AssignTicketCategory.
                Ticket ExternalId: {input.TicketId}
                Title: {input.TicketTitle}
                Description: {input.TicketDescription}
                """;

            var response = await agent.RunAsync(
                prompt,
                options: CreateRunOptions(Constants.TriageAgentId, input),
                cancellationToken: cancellationToken);

            await RecordMessageToolTraces(
                response.Messages, 
                traces, 
                broadcaster, 
                input.TicketId, 
                cancellationToken);

            var summary = response.Text ?? "Triage completed.";
            traces.Add(new SupportAgentTraceEntryDto(
                TicketMessageSender.InternalAgent,
                Constants.TriageAgentName,
                summary));

            await broadcaster.BroadcastMessageChunk(
                new TicketMessageChunkEventDto(
                    input.TicketId,
                    Guid.NewGuid(),
                    TicketMessageSender.InternalAgent,
                    Constants.TriageAgentName,
                    summary,
                    IsCompleted: true),
                cancellationToken);

            return new TriageOutcome(summary);
        }
    }

    private class SupportExecutor(
        AIAgent agent,
        ITicketEventBroadcaster broadcaster,
        SupportAgentExecutionRequestDto request,
        List<SupportAgentTraceEntryDto> traces) : Executor<object, SupportDraft>("SupportExecutor")
    {
        public override async ValueTask<SupportDraft> HandleAsync(
            object input,
            IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            var (attempt, triageSummary, qaFeedback) = input switch
            {
                TriageOutcome triage => (1, triage.TriageSummary, null),
                QaOutcome retry => (retry.Attempt + 1, retry.TriageSummary, retry.Feedback),
                _ => throw new InvalidOperationException($"Unexpected input type {input.GetType().Name}")
            };

            var messages = new List<ChatMessage>
            {
                new(ChatRole.User, $"""
                    Ticket ExternalId: {request.TicketId}
                    Title: {request.TicketTitle}
                    Description: {request.TicketDescription}
                    Triage Summary: {triageSummary}
                    """)
            };

            foreach (var msg in request.ConversationHistory)
            {
                var role = msg.Sender == TicketMessageSender.Assistant
                    ? ChatRole.Assistant
                    : ChatRole.User;
                messages.Add(new ChatMessage(role, msg.Content));
            }

            if (!string.IsNullOrWhiteSpace(qaFeedback))
            {
                messages.Add(new ChatMessage(ChatRole.User, $"""
                    [INTERNAL QA REVISION REQUIRED - Attempt {attempt} of {MaxQaAttempts}]
                    Your previous draft failed QA verification for the following reason:
                    {qaFeedback}
                    Please generate an improved, accurate response addressing all QA feedback.
                    """));
            }

            var draftStreamId = Guid.NewGuid();
            var draftBuilder = new StringBuilder();
            var callNamesById = new Dictionary<string, string>();
            var retrievedContext = new List<string>();
            var agentLabel = $"{Constants.SupportAgentName} (Attempt {attempt})";

            await foreach (var update in agent.RunStreamingAsync(
                messages,
                options: CreateRunOptions(Constants.SupportAgentId, request),
                cancellationToken: cancellationToken))
            {
                if (!string.IsNullOrWhiteSpace(update.Text))
                {
                    draftBuilder.Append(update.Text);

                    // Stream unverified drafts as InternalAgent so admins see live progress while customers wait for QA approval
                    await broadcaster.BroadcastMessageChunk(
                        new TicketMessageChunkEventDto(
                            request.TicketId,
                            draftStreamId,
                            TicketMessageSender.InternalAgent,
                            agentLabel,
                            update.Text,
                            IsCompleted: false),
                        cancellationToken);
                }

                await RecordStreamingToolContents(
                    update.Contents,
                    callNamesById,
                    retrievedContext,
                    traces,
                    broadcaster,
                    request.TicketId,
                    cancellationToken);
            }

            if (draftBuilder.Length > 0)
            {
                await broadcaster.BroadcastMessageChunk(
                    new TicketMessageChunkEventDto(
                        request.TicketId,
                        draftStreamId,
                        TicketMessageSender.InternalAgent,
                        agentLabel,
                        string.Empty,
                        IsCompleted: true),
                    cancellationToken);
            }

            var proposedReply = draftBuilder.ToString().Trim();
            traces.Add(new SupportAgentTraceEntryDto(
                TicketMessageSender.InternalAgent,
                agentLabel,
                proposedReply));

            return new SupportDraft(
                attempt, 
                triageSummary, 
                proposedReply, 
                retrievedContext);
        }
    }

    private class QaExecutor(
        AIAgent agent,
        ITicketEventBroadcaster broadcaster,
        SupportAgentExecutionRequestDto request,
        List<SupportAgentTraceEntryDto> traces,
        int maxAttempts) : Executor<SupportDraft, QaOutcome>("QaExecutor")
    {
        public override async ValueTask<QaOutcome> HandleAsync(
            SupportDraft draft,
            IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            var kbContextText = draft.RetrievedContext.Count > 0
                ? string.Join("\n---\n", draft.RetrievedContext)
                : "(No knowledge base tool results were retrieved)";

            var qaPrompt = $"""
                Verify the Support Agent's proposed response (Attempt {draft.Attempt}/{maxAttempts}).
                Ticket Title: {request.TicketTitle}
                Ticket Description: {request.TicketDescription}
                Triage Summary: {draft.TriageSummary}
                Retrieved Knowledge Base / Tool Facts:
                {kbContextText}

                Proposed Response:
                {draft.ProposedReply}
                """;

            var response = await agent.RunAsync<QaVerificationResult>(
                qaPrompt,
                options: CreateRunOptions(Constants.QAAgentId, request),
                cancellationToken: cancellationToken);

            var verdict = response.Result ?? new QaVerificationResult(true, "Auto-approved fallback.", null);
            var traceText = verdict.IsApproved
                ? $"QA Approved (Attempt {draft.Attempt}/{maxAttempts}): {verdict.Feedback}"
                : $"QA Rejected (Attempt {draft.Attempt}/{maxAttempts}): {verdict.Feedback}";

            traces.Add(new SupportAgentTraceEntryDto(
                TicketMessageSender.InternalAgent,
                Constants.QAAgentName,
                traceText));

            await broadcaster.BroadcastMessageChunk(
                new TicketMessageChunkEventDto(
                    request.TicketId,
                    Guid.NewGuid(),
                    TicketMessageSender.InternalAgent,
                    Constants.QAAgentName,
                    traceText,
                    IsCompleted: true),
                cancellationToken);

            if (verdict.IsApproved)
            {
                return new QaOutcome(
                    draft.Attempt, 
                    true, 
                    draft.TriageSummary, 
                    verdict.Feedback, 
                    draft.ProposedReply);
            }

            if (draft.Attempt >= maxAttempts)
            {
                var safeFallback = !string.IsNullOrWhiteSpace(verdict.RevisedReply)
                    ? verdict.RevisedReply.Trim()
                    : "Thank you for your patience. I have escalated your ticket to a human support specialist who will review the details and follow up shortly.";

                return new QaOutcome(
                    draft.Attempt, 
                    false, 
                    draft.TriageSummary, 
                    verdict.Feedback, 
                    safeFallback);
            }

            return new QaOutcome(
                draft.Attempt, 
                false, 
                draft.TriageSummary, 
                verdict.Feedback,
                draft.ProposedReply);
        }
    }

    private static ChatClientAgentRunOptions CreateRunOptions(
        string agentId, 
        SupportAgentExecutionRequestDto request) =>
        new(new ChatOptions
        {
            AdditionalProperties = new()
            {
                ["AgentId"] = agentId,
                [Constants.SupportAgentRequestContextKey] = new RequestContext(
                    request.UserId,
                    request.TenantId,
                    request.Roles)
            }
        });

    private static async Task RecordMessageToolTraces(
        IEnumerable<ChatMessage> messages,
        List<SupportAgentTraceEntryDto> traces,
        ITicketEventBroadcaster broadcaster,
        Guid ticketId,
        CancellationToken cancellationToken)
    {
        var callNamesById = new Dictionary<string, string>();

        foreach (var msg in messages)
        {
            await RecordStreamingToolContents(
                msg.Contents,
                callNamesById,
                retrievedContext: null,
                traces,
                broadcaster,
                ticketId,
                cancellationToken);
        }
    }

    private static async Task RecordStreamingToolContents(
        IEnumerable<AIContent> contents,
        Dictionary<string, string> callNamesById,
        List<string>? retrievedContext,
        List<SupportAgentTraceEntryDto> traces,
        ITicketEventBroadcaster broadcaster,
        Guid ticketId,
        CancellationToken cancellationToken)
    {
        foreach (var call in contents.OfType<FunctionCallContent>())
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
                    ticketId,
                    Guid.NewGuid(),
                    TicketMessageSender.InternalTool,
                    call.Name,
                    content,
                    IsCompleted: true),
                cancellationToken);
        }

        foreach (var result in contents.OfType<FunctionResultContent>())
        {
            var toolName = !string.IsNullOrWhiteSpace(result.CallId) 
                && callNamesById.TryGetValue(result.CallId, out var name)
                ? name
                : result.CallId ?? Constants.SupportAgentName;

            var resultText = $"{result.Result}";
            retrievedContext?.Add($"[{toolName}]: {resultText}");

            var content = $"Tool Result: {resultText}";
            traces.Add(new SupportAgentTraceEntryDto(
                TicketMessageSender.InternalTool,
                toolName,
                content));

            await broadcaster.BroadcastMessageChunk(
                new TicketMessageChunkEventDto(
                    ticketId,
                    Guid.NewGuid(),
                    TicketMessageSender.InternalTool,
                    toolName,
                    content,
                    IsCompleted: true),
                cancellationToken);
        }
    }
}