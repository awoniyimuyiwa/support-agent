using Application.Contracts;
using Domain;
using Domain.Shared;
using System.ComponentModel;
using System.Text;

namespace Api.AI.Tools;

public class TicketResolutionTools(
    IDocumentRepository documentRepository,
    IEmbeddingService embeddingService,
    ITicketRepository ticketRepository,
    ITicketEventBroadcaster broadcaster,
    TimeProvider timeProvider,
    IUnitOfWork unitOfWork)
{
    /// <summary>
    /// Updates the status of a customer ticket with the provided resolution notes.
    /// </summary>
    /// <remarks>
    /// When invoking the support agent from a background job handler, format the prompt context as
    /// <c>Ticket ExternalId: {ticket.ExternalId}</c> so the model maps the value directly to <paramref name="externalId"/> without ambiguity.
    /// </remarks>
    [Description("Updates the status of a support ticket (e.g., InProgress, Resolved, Escalated).")]
    public async Task<string> UpdateTicketStatus(
         [Description("The external GUID of the ticket to update.")] Guid externalId,
         [Description("The new status for the ticket.")] TicketStatus newStatus,
         [Description("Brief reason explaining why the ticket status was updated.")] string reason,
         CancellationToken cancellationToken = default)
    {
        var ticket = await ticketRepository.Find(
            t => t.ExternalId == externalId,
            forUpdate: true,
            cancellationToken: cancellationToken);

        if (ticket is null)
        {
            return $"Ticket {externalId} was not found.";
        }

        if (ticket.Status == newStatus)
        {
            return $"Ticket {externalId} is already in status {newStatus}.";
        }

        if (newStatus == TicketStatus.Closed)
        {
            return "Tickets can only be closed by an administrator or customer.";
        }

        var previousStatus = ticket.Status;
        var now = timeProvider.GetUtcNow();

        ticket.Status = newStatus;
        ticket.UpdatedAt = now;

        // Persist an admin-visible System timeline entry for auditability
        var systemMessage = new TicketMessage(
            Guid.NewGuid(),
            $"Status changed from {previousStatus} to {newStatus}: {reason.Trim()}",
            TicketMessageSender.System,
            ticket,
            sourceName: Constants.SupportAgentName)
        {
            CreatedAt = now,
            UpdatedAt = now
        };
        ticketRepository.AddMessage(systemMessage);

        await unitOfWork.SaveChanges(cancellationToken);

        // Push live status & admin system trace updates over SignalR
        await broadcaster.BroadcastTicketStatusUpdated(
            new TicketStatusUpdatedEventDto(ticket.ExternalId, newStatus, now),
            cancellationToken);

        await broadcaster.BroadcastMessagePersisted(
            new TicketMessagePersistedEventDto(new TicketMessageDto(
                systemMessage.ExternalId,
                ticket.ExternalId,
                systemMessage.Content,
                systemMessage.Sender,
                systemMessage.SourceName,
                UserId:null,
                systemMessage.CreatedAt,
                systemMessage.UpdatedAt,
                systemMessage.IsDeleted)),
            cancellationToken);

        return $"Ticket {externalId} status successfully updated to {newStatus}.";
    }

    [Description("Searches internal policy and product support documentation using semantic keyword phrases.")]
    public async Task<string> SearchKnowledgeBase(
        [Description("The external GUID of the support ticket.")] Guid externalId,
        [Description("The search query describing the customer's question or issue.")] string query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return "Please provide a non-empty search query.";
        }

        var ticket = await ticketRepository.Find(
            t => t.ExternalId == externalId,
            cancellationToken: cancellationToken);

        var categoryId = ticket?.DocumentCategoryId;
        var embeddings = await embeddingService.GenerateEmbeddings([query], cancellationToken);
        if (embeddings.Count == 0 || embeddings[0].Length == 0)
        {
            return "Unable to generate search embedding for the provided query.";
        }

        const int k = 5;

        // Retrieve top-k semantic hits; expanding each with +/-1 neighbors bounds the final context between k and (3 * k) chunks
        var topMatches = await documentRepository.SemanticSearch(
            embeddings[0],
            categoryId,
            k,
            cancellationToken);

        // Fallback to global search if the triaged category had no indexed documents yet
        if (topMatches.Count == 0 && categoryId.HasValue)
        {
            topMatches = await documentRepository.SemanticSearch(
                embeddings[0],
                categoryId: null,
                k,
                cancellationToken);
        }
    
        if (topMatches.Count == 0)
        {
            return "No relevant documentation was found in the knowledge base for that query.";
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
