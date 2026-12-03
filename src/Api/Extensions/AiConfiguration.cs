using AgentGovernance;
using AgentGovernance.Hypervisor;
using AgentGovernance.Policy;
using AgentGuard.Core.Builders;
using AgentGuard.Core.ChatClient;
using AgentGuard.Pii;
using Api.AI;
using Api.AI.Models;
using Api.AI.Tools;
using Api.Options;
using Api.Services;
using Application.Contracts;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OllamaSharp;

namespace Api.Extensions;

public static class AiConfiguration
{
    extension(WebApplicationBuilder builder)
    {
        public WebApplicationBuilder AddAiServices()
        {
            var aiOptions = builder.Configuration.GetSection(AiOptions.SectionName).Get<AiOptions>()
                ?? throw new InvalidOperationException("Critical Configuration Section 'AiOptions' is missing.");

            // Register isolated keyed Ollama clients (HTTP telemetry, health checks, and connection pools are configured natively by Aspire;
            // GenAI semantic spans are added via .UseOpenTelemetry() on the IChatClient pipelines below).
            builder.AddKeyedOllamaApiClient(aiOptions.ChatModelName);
            builder.AddKeyedOllamaApiClient(aiOptions.EmbeddingModelName);
            if (!string.IsNullOrWhiteSpace(aiOptions.VisionModelName))
            {
                builder.AddKeyedOllamaApiClient(aiOptions.VisionModelName);
            }

            // Governance Kernel
            builder.Services.AddSingleton(_ => new GovernanceKernel(new GovernanceOptions
            {
                PolicyPaths = ["AI/policies/default.yml"],
                ConflictStrategy = ConflictResolutionStrategy.DenyOverrides,
                EnableRings = true,
                EnablePromptInjectionDetection = true,
                EnableCircuitBreaker = true
            }));

            // Embedding Generator
            builder.Services.AddEmbeddingGenerator(sp =>
                sp.GetRequiredKeyedService<OllamaApiClient>(aiOptions.EmbeddingModelName));

            // Tools
            builder.Services.AddScoped<TriageTools>();
            builder.Services.AddScoped<TicketResolutionTools>();

            // Chat Clients & Agents
            builder.Services.AddGuardedChatClient(aiOptions);
            builder.Services.AddVisionChatClient(aiOptions);
            builder.Services.AddIngestionServices();
            builder.Services.AddSupportAgent(aiOptions);

            return builder;
        }
    }

    extension(IServiceCollection services)
    {
        private IServiceCollection AddGuardedChatClient(AiOptions aiOptions)
        {
            services.AddChatClient(sp =>
            {
                IChatClient chatClient = sp.GetRequiredKeyedService<OllamaApiClient>(aiOptions.ChatModelName);
                var governanceKernel = sp.GetRequiredService<GovernanceKernel>();
                var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Api.AI.Governance");

                chatClient = chatClient
                    .AsBuilder()
                    .ConfigureOptions(options =>
                    {
                        // Ensure default generation limits and Ollama's runtime context window (num_ctx) are set.
                        // Without num_ctx, Ollama defaults to 2048/4096 tokens and silently truncates system prompts or RAG chunks;
                        // ContextWindowTokens combines input, output, and configured buffer headroom for tool schemas and formatting overhead.
                        options.MaxOutputTokens ??= aiOptions.MaxOutputTokens;
                        options.AdditionalProperties ??= [];
                        options.AdditionalProperties["num_ctx"] = aiOptions.ContextWindowTokens;
                        options.AdditionalProperties.TryAdd("AgentId", Constants.SupportAgentId);
                        options.AdditionalProperties.TryAdd("ToolName", "ChatCompletion");
                    })
                    .UseLogging()
                    .UseOpenTelemetry()
                    // Innermost: Message-level governance / telemetry
                    .Use(inner => new CustomDelegatingChatClient(inner, governanceKernel))
                    // Middle: Tool-level governance via GovernanceKernel.EvaluateToolCall
                    .UseFunctionInvocation(configure: client =>
                    {
                        client.FunctionInvoker = (context, cancellationToken) =>
                            InvokeWithGovernance(
                                context, 
                                governanceKernel, 
                                logger,
                                cancellationToken);
                    })
                    .Build();

                // Outermost: Entry/exit guardrails (runs after tool execution so PII isn't scrubbed before tool lookup)
                return chatClient.UseAgentGuard(new GuardrailPolicyBuilder()
                    .NormalizeInput()
                    .BlockPromptInjection()
                    .LimitInputTokens(aiOptions.MaxInputTokens)
                    .LimitOutputTokens(aiOptions.MaxOutputTokens)
                    .RedactPii()
                    .Build());
            });

            return services;
        }

        private IServiceCollection AddVisionChatClient(AiOptions aiOptions)
        {
            if (!string.IsNullOrWhiteSpace(aiOptions.VisionModelName))
            {
                services.AddKeyedChatClient(Constants.VisionChatClientName, sp =>
                {
                    IChatClient visionClient = sp.GetRequiredKeyedService<OllamaApiClient>(aiOptions.VisionModelName);
                    return visionClient
                        .AsBuilder()
                        .UseLogging()
                        .UseOpenTelemetry()
                        .Build();
                });
            }

            return services;
        }

        private IServiceCollection AddIngestionServices()
        {
            services.AddSingleton<IEmbeddingService, EmbeddingService>();
            services.AddSingleton<IImageDescriber, ImageDescriber>();
            services.AddSingleton<IDocumentMarkdownConverter, DocumentMarkdownConverter>();
            services.AddSingleton<IMarkdownChunker, MarkdownChunker>();

            return services;
        }

        private IServiceCollection AddSupportAgent(AiOptions aiOptions)
        {
            services.AddScoped<ISupportAgentRunner, SupportAgentRunner>();

            services.AddKeyedScoped<AIAgent>(Constants.TriageAgentName, (sp, _) =>
            {
                var chatClient = sp.GetRequiredService<IChatClient>();
                var tools = sp.GetRequiredService<TriageTools>();

                IList<AITool> agentTools = [
                    AIFunctionFactory.Create(tools.GetDocumentCategories, name: nameof(tools.GetDocumentCategories)),
                    AIFunctionFactory.Create(tools.AssignTicketCategory, name: nameof(tools.AssignTicketCategory))
                ];

                return new ChatClientAgent(
                    chatClient,
                    new ChatClientAgentOptions
                    {
                        Id = Constants.TriageAgentId,
                        Name = Constants.TriageAgentName,
                        Description = "Handles initial triage and ticket assignment logic.",
                        ChatOptions = new ChatOptions
                        {
                            Instructions = """
                                You are a customer support triage agent.
                                1. Call GetDocumentCategories first to inspect available categories.
                                2. Select the single best-matching category and call AssignTicketCategory with the ticket's ExternalId, the category's Id, and an appropriate Priority.
                                3. Output a concise triage summary stating the assigned category, priority, and whether immediate escalation is needed.
                                """,
                            MaxOutputTokens = aiOptions.MaxOutputTokens,
                            Tools = agentTools,
                            AdditionalProperties = new()
                            {
                                ["AgentId"] = Constants.TriageAgentId
                            }
                        }
                    });
            });

            services.AddKeyedScoped<AIAgent>(Constants.SupportAgentName, (sp, _) =>
            {
                var chatClient = sp.GetRequiredService<IChatClient>();
                var tools = sp.GetRequiredService<TicketResolutionTools>();

                IList<AITool> agentTools = [
                    AIFunctionFactory.Create(tools.UpdateTicketStatus, name: nameof(tools.UpdateTicketStatus)),
                    AIFunctionFactory.Create(tools.SearchKnowledgeBase, name: nameof(tools.SearchKnowledgeBase))
                ];

                return new ChatClientAgent(
                    chatClient,
                    new ChatClientAgentOptions
                    {
                        Id = Constants.SupportAgentId,
                        Name = Constants.SupportAgentName,
                        Description = "Drafts customer support responses using triaged category context, knowledge base search, and QA revision feedback.",
                        ChatOptions = new ChatOptions
                        {
                            Instructions = """
                                You are a customer support specialist.
                                Use the triaged category context, always call SearchKnowledgeBase before answering product or policy questions, 
                                and call UpdateTicketStatus if the ticket is resolved or requires escalation.
                                If QA feedback is provided (Attempt 2 or 3), revise your response to resolve every point raised while keeping a polite, clear customer-facing tone.
                                """,
                            MaxOutputTokens = aiOptions.MaxOutputTokens,
                            Tools = agentTools,
                            AdditionalProperties = new()
                            {
                                ["AgentId"] = Constants.SupportAgentId
                            }
                        }
                    });
            });

            services.AddKeyedScoped<AIAgent>(Constants.QAAgentName, (sp, _) =>
            {
                var chatClient = sp.GetRequiredService<IChatClient>();

                return new ChatClientAgent(
                    chatClient,
                    new ChatClientAgentOptions
                    {
                        Id = Constants.QAAgentId,
                        Name = Constants.QAAgentName,
                        Description = "Verifies proposed customer support responses for accuracy, policy alignment, and completeness before delivery.",
                        ChatOptions = new ChatOptions
                        {
                            Instructions = """
                                You are a strict quality assurance reviewer for customer support replies.       
                                Verify that the Support Agent's proposed reply:      
                                1. Directly answers the customer's question based on the ticket and knowledge base context.       
                                2. Does not invent policies, URLs, or facts not supported by the context.      
                                3. Uses a polite, clear tone without leaking internal tool names or system details.       
                                Respond strictly with the requested JSON schema (isApproved, feedback, revisedReply).
                                """,
                            ResponseFormat = ChatResponseFormat.ForJsonSchema<QaVerificationResult>(),
                            MaxOutputTokens = aiOptions.MaxOutputTokens,
                            AdditionalProperties = new()
                            {
                                ["AgentId"] = Constants.QAAgentId
                            }
                        }
                    });
            });

            return services;
        }
    }

    private static async ValueTask<object?> InvokeWithGovernance(
        FunctionInvocationContext context,
        GovernanceKernel governanceKernel,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // Safely extract AgentId and per-request user/tenant claims from ChatOptions.AdditionalProperties
        var additionalProps = context.Options?.AdditionalProperties;
        var agentId = additionalProps?.TryGetValue("AgentId", out var rawAgentId) == true && rawAgentId is not null
            ? rawAgentId.ToString()!
            : Constants.SupportAgentId;

        RequestContext? requestContext = null;
        if (additionalProps?.TryGetValue(Constants.SupportAgentRequestContextKey, out var rawContext) == true)
        {
            requestContext = rawContext as RequestContext;
        }

        // Build evaluation payload combining tool arguments + request context claims
        var evalArgs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (context.Arguments is not null)
        {
            foreach (var kvp in context.Arguments)
            {
                if (kvp.Value is not null)
                {
                    evalArgs[kvp.Key] = kvp.Value;
                }
            }
        }

        if (requestContext is not null)
        {
            if (requestContext.UserId is not null) evalArgs["_userId"] = requestContext.UserId;
            if (requestContext.TenantId is not null) evalArgs["_tenantId"] = requestContext.TenantId;
            if (requestContext.Roles is not null) evalArgs["_roles"] = requestContext.Roles;
        }

        // Provide the nested 'input.execution_ring' object expected by AI/policies/default.yml
        // Ring 1 = Privileged/Verified, Ring 2 = Standard, Ring 3 = Untrusted external user input
        int executionRing = requestContext?.Roles?.Contains(Domain.Shared.Constants.AdminRoleName, StringComparer.OrdinalIgnoreCase) == true
            ? (int)ExecutionRing.Ring1
            : (int)ExecutionRing.Ring3;

        evalArgs["input"] = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["execution_ring"] = executionRing
        };

        // Evaluate rings, prompt injection in arguments, rate limits, and YAML policies
        var decision = governanceKernel.EvaluateToolCall(
            agentId,
            context.Function.Name,
            evalArgs);

        if (!decision.Allowed)
        {
            logger.LogWarning(
                "Governance policy blocked tool '{ToolName}' for agent '{AgentId}' (UserId: {UserId}, Ring: {ExecutionRing}): {Reason}",
                context.Function.Name,
                agentId,
                requestContext?.UserId ?? "anonymous",
                executionRing,
                decision.Reason);

            return $"Tool '{context.Function.Name}' blocked by governance policy: {decision.Reason}";
        }

        return await context.Function.InvokeAsync(context.Arguments, cancellationToken);
    }
}