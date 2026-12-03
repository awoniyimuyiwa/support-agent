using Domain.Shared;
using System.Linq.Expressions;

namespace Domain;

public interface ITicketRepository : IRepository<Ticket>
{
    void AddMessage(TicketMessage ticketMessage);

    Task<TicketDto?> Get(
        Expression<Func<Ticket, bool>> expression,
        CancellationToken cancellationToken = default);

    Task<IReadOnlySet<Guid>> GetExistingMessageIds(
        IReadOnlyCollection<Guid> messageIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the external identifier (<c>ExternalId</c>) of the most recent <see cref="TicketMessageSender.User"/>
    /// message on the specified ticket, used to coalesce rapid or offline message bursts in background job processing.
    /// </summary>
    /// <param name="ticketId">The external GUID of the ticket.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>The external GUID of the latest user message, or <c>null</c> if none exists.</returns>
    Task<Guid?> GetLatestUserMessageId(
        Guid ticketId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the most recent customer-facing messages (<see cref="TicketMessageSender.User"/>,
    /// <see cref="TicketMessageSender.Assistant"/>, <see cref="TicketMessageSender.Admin"/>) for a ticket
    /// in chronological order, bounded by <paramref name="limit"/> for LLM prompt history.
    /// </summary>
    Task<IReadOnlyList<TicketMessageDto>> GetRecentMessages(
        Guid ticketId,
        int limit = 10,
        CancellationToken cancellationToken = default);

    Task<IReadOnlySet<Guid>> GetValidIds(
        IReadOnlyCollection<Guid> ticketIds,
        long? userId = null,
        CancellationToken cancellationToken = default);

    Task<PaginatedList<TicketDto>> Paginate(
        TicketFilterDto? filter,
        int pageNumber = Constants.MinPageNumber,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default);

    Task<PaginatedList<TicketMessageDto>> PaginateMessages(
        Guid ticketId,
        bool includeInternalTraces,
        int pageNumber = Constants.MinPageNumber,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default);

    Task<CursorList<TicketDto>> Stream(
        TicketFilterDto? filter,
        Cursor? cursor,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves historical modifications and tombstones that fall within a strict server-controlled timeframe.
    /// </summary>
    public Task<CursorList<TicketDto>> StreamDeltas(
        Cursor? cursor,
        DateTimeOffset until,
        long? userId = null,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default);

    Task<CursorList<TicketMessageDto>> StreamMessageDeltas(
        Cursor? cursor,
        DateTimeOffset until,
        bool includeInternalTraces,
        long? userId = null,
        Guid? ticketId = null,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default);
}

