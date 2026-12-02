using Application.Contracts;
using Domain;
using Domain.Shared;
using System.ComponentModel;
using System.Text;

namespace Api.AI;

public class TicketResolutionTools(
    IDocumentRepository documentRepository,
    IEmbeddingService embeddingService,
    ILogger<TicketResolutionTools> logger,
    ITicketRepository ticketRepository,
    IUnitOfWork unitOfWork)
{
    /// <summary>
    /// Updates the status of a customer ticket with the provided resolution notes.
    /// </summary>
    /// <remarks>
    /// When invoking the support agent from a background job handler, format the prompt context as
    /// <c>Ticket ExternalId: {ticket.ExternalId}</c> so the model maps the value directly to <paramref name="externalId"/> without ambiguity.
    /// </remarks>
    [Description("Updates the status of a customer ticket with the provided resolution notes.")]
    public async Task<string> UpdateTicketStatus(
        [Description("The unique GUID identifier (ExternalId) of the ticket to update.")] Guid externalId,
        [Description("The target ticket status: Open, InProgress, Resolved, Closed, or Escalated.")] string status,
        [Description("Resolution or escalation notes explaining why the ticket status was updated.")] string statusResolution,
        CancellationToken cancellationToken = default)
    {
        if (int.TryParse(status, out _) ||
            !Enum.TryParse<TicketStatus>(status, ignoreCase: true, out var parsedStatus) ||
            !Enum.IsDefined(parsedStatus))
        {
            return $"Invalid ticket status '{status}'. Valid statuses are: {string.Join(", ", Enum.GetNames<TicketStatus>())}.";
        }

        var ticket = await ticketRepository.Find(
            t => t.ExternalId == externalId,
            forUpdate: true,
            cancellationToken: cancellationToken);

        if (ticket is null)
        {
            return $"Ticket {externalId} was not found.";
        }

        ticket.Status = parsedStatus;

        await unitOfWork.SaveChanges(cancellationToken);

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Updated Ticket {TicketId} to status '{Status}'. Resolution notes: {ResolutionNotes}",
                externalId,
                parsedStatus,
                statusResolution);
        }

        return $"Ticket {externalId} status successfully updated to '{parsedStatus}'.";
    }

    [Description("Searches internal policy and product support documentation using semantic keyword phrases.")]
    public async Task<string> SearchKnowledgeBase(
        [Description("A semantic keyword phrase or question to search in the internal knowledge base.")] string searchTopic,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(searchTopic))
        {
            return "Please provide a non-empty search topic.";
        }

        var embeddings = await embeddingService.GenerateEmbeddings([searchTopic], cancellationToken);
        if (embeddings.Count == 0 || embeddings[0].Length == 0)
        {
            return "Unable to generate search embedding for the provided topic.";
        }

        const int k = 5;

        // Retrieve top-k semantic hits; expanding each with +/-1 neighbors bounds the final context between k and (3 * k) chunks
        var topMatches = await documentRepository.SemanticSearch(
            embeddings[0],
            maxResults: k,
            cancellationToken: cancellationToken);

        if (topMatches.Count == 0)
        {
            return "No relevant documentation was found in the knowledge base for that topic.";
        }

        // Expand each matched chunk with its immediate Index - 1 and Index + 1 neighbors
        var targetIndices = new HashSet<(long DocumentVersionId, uint Index)>();
        foreach (var match in topMatches)
        {
            if (match.Index > 0)
            {
                targetIndices.Add((match.DocumentVersionId, match.Index - 1));
            }

            targetIndices.Add((match.DocumentVersionId, match.Index));
            targetIndices.Add((match.DocumentVersionId, match.Index + 1));
        }

        var expandedChunks = await documentRepository.GetChunksByIndices(
            targetIndices,
            cancellationToken);

        if (expandedChunks.Count == 0)
        {
            return "No relevant documentation was found in the knowledge base for that topic.";
        }

        var sb = new StringBuilder();
        foreach (var versionGroup in expandedChunks.GroupBy(c => new { c.DocumentId, c.DocumentVersionId }))
        {
            sb.AppendLine($"### Document #{versionGroup.Key.DocumentId} (Version #{versionGroup.Key.DocumentVersionId})");
            foreach (var chunk in versionGroup.OrderBy(c => c.Index))
            {
                sb.AppendLine(chunk.Content);
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
