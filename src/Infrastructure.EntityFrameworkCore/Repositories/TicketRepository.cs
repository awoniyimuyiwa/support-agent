using Domain;
using Domain.Shared;
using Infrastructure.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using System.Collections.Immutable;
using System.Linq.Expressions;

namespace Infrastructure.EntityFrameworkCore.Repositories;

class TicketRepository(
    ApplicationDbContext context) : BaseRepository<Ticket>(context), ITicketRepository
{
    static readonly TicketMessageSender[] PublicSenders =
    [
        TicketMessageSender.User,
        TicketMessageSender.Assistant,
        TicketMessageSender.Admin
    ];

    public virtual void AddMessage(TicketMessage ticketMessage) => _context.Add(ticketMessage);

    public async Task<TicketDto?> Get(
        Expression<Func<Ticket, bool>> expression,
        CancellationToken cancellationToken = default)
    {
        return await _context.Set<Ticket>()
            .Where(expression)
            .ToInternalDto()
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlySet<Guid>> GetExistingMessageIds(
        IReadOnlyCollection<Guid> messageIds,
        CancellationToken cancellationToken = default)
    {
        if (messageIds.Count == 0) { return new HashSet<Guid>(); }

        var ids = await _context.Set<TicketMessage>()
            .Where(m => messageIds.Contains(m.ExternalId))
            .Select(m => m.ExternalId)
            .ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }

    public async Task<Guid?> GetLatestUserMessageId(
        Guid ticketId,
        CancellationToken cancellationToken = default)
    {
        return await _context.Set<TicketMessage>()
            .Where(m => m.Ticket.ExternalId == ticketId && m.Sender == TicketMessageSender.User)
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .Select(m => (Guid?)m.ExternalId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TicketMessageDto>> GetRecentMessages(
        Guid ticketId,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var recentDescending = await _context.Set<TicketMessage>()
            .Where(m => m.Ticket.ExternalId == ticketId && PublicSenders.Contains(m.Sender))
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .Take(limit)
            .ToDto()
            .ToListAsync(cancellationToken);

        recentDescending.Reverse();

        return recentDescending;
    }

    public async Task<IReadOnlySet<Guid>> GetValidIds(
        IReadOnlyCollection<Guid> ticketIds,
        long? userId = null,
        CancellationToken cancellationToken = default)
    {
        if (ticketIds.Count == 0) { return new HashSet<Guid>(); }

        var ids = await _context.Set<Ticket>()
            .Where(t => ticketIds.Contains(t.ExternalId) && t.Status != TicketStatus.Closed)
            .WhereIf(userId != null, t => t.UserId == userId)
            .Select(t => t.ExternalId)
            .ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }

    public Task<PaginatedList<TicketMessageDto>> PaginateMessages(
        Guid ticketId,
        bool includeInternalTraces,
        int pageNumber = Constants.MinPageNumber,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>
        ApplyFilter(ticketId, includeInternalTraces)
            .ToPaginatedList<TicketMessage, TicketMessageDto, TicketMessageDto>(
                pageNumber,
                pageSize,
                q => q.ToDto(),
                m => m.CreatedAt,
                cancellationToken: cancellationToken);

    public Task<PaginatedList<TicketDto>> Paginate(
        TicketFilterDto? filter,
        int pageNumber = Constants.MinPageNumber,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>
       
        _context.Set<Ticket>()
        .ToPaginatedList<
            Ticket, 
            TicketDto, 
            TicketDto>(
            pageNumber,
            pageSize,
            q => q.ToInternalDto(),
            t => t.CreatedAt,
            filter: q => filter != null ? ApplyFilter(filter) : q,
            cancellationToken);

    public Task<CursorList<TicketDto>> Stream(
        TicketFilterDto? filter,
        Cursor? cursor,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>

        _context.Set<Ticket>()
        .ToCursorList<
            Ticket,
            InternalTicketDto, 
            TicketDto>(
            cursor,
            pageSize,
            q => q.ToInternalDto(),
            filter: q => filter != null ? ApplyFilter(filter) : q,
            cancellationToken);

    public Task<CursorList<TicketDto>> StreamDeltas(
        Cursor? cursor,
        DateTimeOffset until,
        long? userId = null,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>

        _context.Set<Ticket>()
        .WhereIf(userId != null, t => t.UserId == userId)
        .ToDeltaCursorList<
            Ticket,
            InternalTicketDto,
            TicketDto>(
            cursor,
            until,
            pageSize,
            q => q.ToInternalDto(),
            cancellationToken);

    public Task<CursorList<TicketMessageDto>> StreamMessageDeltas(
        Cursor? cursor,
        DateTimeOffset until,
        bool includeInternalTraces,
        long? userId = null,
        Guid? ticketId = null,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>
        _context.Set<TicketMessage>()
        .WhereIf(userId != null, m => m.Ticket.UserId == userId)
        .WhereIf(ticketId != null, m => m.Ticket.ExternalId == ticketId)
        .WhereIf(!includeInternalTraces, m => PublicSenders.Contains(m.Sender))
        .ToDeltaCursorList<
            TicketMessage,
            InternalTicketMessageDto,
            TicketMessageDto>(
            cursor,
            until,
            pageSize,
            q => q.ToInternalDto(),
            cancellationToken);

    private IQueryable<Ticket> ApplyFilter(TicketFilterDto filter)
    {
        return _context.Set<Ticket>()
            .WhereIf(filter.CreatedFrom != null, t => t.CreatedAt >= filter!.CreatedFrom)
            .WhereIf(filter.CreatedTo != null, t => t.CreatedAt <= filter!.CreatedTo)
            .WhereIf(filter.Priorities != null && filter.Priorities.Length > 0, t => filter.Priorities!.Contains(t.Priority))         
            .WhereIf(filter.Statuses != null && filter.Statuses.Length > 0, t => filter.Statuses!.Contains(t.Status ))
            .WhereIf(filter.UpdatedFrom != null, t => t.UpdatedAt >= filter!.UpdatedFrom)
            .WhereIf(filter.UpdatedTo != null, t => t.UpdatedAt <= filter!.UpdatedTo);
    }

    private IQueryable<TicketMessage> ApplyFilter(
        Guid ticketId,
        bool includeInternalTraces)
    {
        return _context.Set<TicketMessage>()
            .Where(m => m.Ticket.ExternalId == ticketId)
            .WhereIf(!includeInternalTraces, m => PublicSenders.Contains(m.Sender));
    }
}
