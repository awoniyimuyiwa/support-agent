using Api.Options;
using Application.Contracts;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Api.Services;

public class ImageDescriber(
    IOptions<AiOptions> aiOptions,
    ILogger<ImageDescriber> logger,
    [FromKeyedServices(Constants.VisionChatClientName)] IChatClient? chatClient = null) : IImageDescriber
{
    private readonly string? _visionModel = aiOptions.Value.VisionModelName;

    public bool IsEnabled => !string.IsNullOrWhiteSpace(_visionModel);

    public async Task<string?> Describe(
        byte[] imageBytes,
        string mediaType,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || chatClient is null) { return null; }

        try
        {
            var message = new ChatMessage(ChatRole.User,
            [
                // Use a direct, visually grounded prompt suited for compact vision models (e.g., moondream)
                // to extract concrete text, metrics, and UI elements for downstream vector search recall.
                new TextContent("Describe this image in detail, including any text, labels, numbers, or UI elements shown."),                
                new DataContent(imageBytes, mediaType)
            ]);

            // Use the keyed vision client to bypass AgentGuard/GovernanceKernel middleware,
            // while explicitly passing ModelId to guarantee routing to the configured vision model.
            var response = await chatClient.GetResponseAsync(
                message,
                new ChatOptions { ModelId = _visionModel, MaxOutputTokens = 300 },
                cancellationToken);

            return response.Text?.Trim();
        }
        catch (Exception ex)
        {
            // Never fail the entire document ingestion if an image description fails
            logger.LogWarning(ex, "Failed to generate vision description for embedded image.");
            return null;
        }
    }
}
