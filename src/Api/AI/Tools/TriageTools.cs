using Domain;
using Domain.Shared;
using System.ComponentModel;

namespace Api.AI.Tools;

public class TriageTools(
    IDocumentCategoryRepository categoryRepository,
    ITicketRepository ticketRepository,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    [Description("Lists all active document categories available for classifying support tickets.")]
    public async Task<IReadOnlyList<DocumentCategoryDto>> GetDocumentCategories(
        CancellationToken cancellationToken = default)
    {
        var categories = await categoryRepository.GetAll(
            cancellationToken);

        return [..categories];
    }

    [Description("Assigns a document category and priority to a support ticket.")]
    public async Task<string> AssignTicketCategory(
        [Description("The external GUID of the ticket.")] Guid externalId,
        [Description("The external GUID of the matching DocumentCategory.")] Guid categoryId,
        [Description("Recommended ticket priority.")] TicketPriority priority,
        CancellationToken cancellationToken = default)
    {
        var ticket = await ticketRepository.Find(
            t => t.ExternalId == externalId,
            forUpdate: true,
            cancellationToken: cancellationToken);

        if (ticket is null)
        {
            return $"Ticket {externalId} not found.";
        }

        var category = await categoryRepository.Find(
            c => c.ExternalId == categoryId,
            cancellationToken: cancellationToken);

        if (category is null)
        {
            return $"Document category {categoryId} not found.";
        }

        ticket.DocumentCategoryId = category.Id;
        ticket.Priority = priority;
        ticket.UpdatedAt = timeProvider.GetUtcNow();

        await unitOfWork.SaveChanges(cancellationToken);
        return $"Assigned ticket to category '{category.Name}' with priority {priority}.";
    }
}
