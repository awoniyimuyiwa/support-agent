using Domain;
using Domain.Shared;
using Infrastructure.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace Infrastructure.EntityFrameworkCore.Repositories;

class DocumentVersionRepository(
    ApplicationDbContext context) : BaseRepository<DocumentVersion>(context), IDocumentVersionRepository
{
    public async Task<DocumentVersionDto?> Get(
        Expression<Func<DocumentVersion, bool>> expression,
        bool ignoreQueryFilters = false,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Set<DocumentVersion>().Where(expression);

        if (ignoreQueryFilters)
        {
            query = query.IgnoreQueryFilters();
        }

        return await query.ToDto()
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<HashSet<string>> GetExistingContentHashes(
        IReadOnlyCollection<string> contentHashes,
        CancellationToken cancellationToken = default)
    {
        if (contentHashes is null || contentHashes.Count == 0)
        {
            return [];
        }

        var existingHashes = await _context.Set<DocumentVersion>()
            .Where(dv => contentHashes.Contains(dv.ContentHash))
            .Select(dv => dv.ContentHash)
            .ToListAsync(cancellationToken);

        return [.. existingHashes];
    }

    public async Task<HashSet<Guid>> GetExistingFileIds(
        IReadOnlyCollection<Guid> fileIds,
        CancellationToken cancellationToken = default)
    {
        if (fileIds is null || fileIds.Count == 0)
        {
            return [];
        }

        var existingIds = await _context.Set<DocumentVersion>()
            .Where(dv => fileIds.Contains(dv.FileId))
            .Select(dv => dv.FileId)
            .ToListAsync(cancellationToken);

        return [.. existingIds];
    }

    public async Task<HashSet<long>> GetVersionIdsWithChunks(
        IReadOnlyCollection<long> versionIds,
        CancellationToken cancellationToken = default)
    {
        if (versionIds.Count == 0) { return []; }

        var idsWithChunks = await _context.Set<DocumentChunk>() 
            .IgnoreQueryFilters()
            .Where(dc => versionIds.Contains(dc.DocumentVersionId))
            .Select(dc => dc.DocumentVersionId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return [.. idsWithChunks];
    }

    public Task<bool> HasChunks(
        long id,
        CancellationToken cancellationToken = default) =>
        _context.Set<DocumentChunk>()
        .IgnoreQueryFilters()
        .AnyAsync(dc => dc.DocumentVersionId == id, cancellationToken);

    public Task<PaginatedList<DocumentVersionDto>> Paginate(
        DocumentVersionFilterDto? filter,
        int pageNumber = Constants.MinPageNumber,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>

        _context.Set<DocumentVersion>()
        .ToPaginatedList<
            DocumentVersion,
            DocumentVersionDto,
            DocumentVersionDto>(
            pageNumber,
            pageSize,
            q => q.ToInternalDto(),
            t => t.CreatedAt,
            filter: q => filter != null ? ApplyFilter(filter) : q,
            cancellationToken);

    public Task<CursorList<DocumentVersionDto>> Stream(
        DocumentVersionFilterDto? filter,
        Cursor? cursor,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>

        _context.Set<DocumentVersion>()
        .ToCursorList<
            DocumentVersion,
            InternalDocumentVersionDto,
            DocumentVersionDto>(
            cursor,
            pageSize,
            q => q.ToInternalDto(),
            filter: q => filter != null ? ApplyFilter(filter) : q,
            cancellationToken);

    public Task<CursorList<DocumentVersionDto>> StreamDeltas(
        Cursor? cursor,
        DateTimeOffset until,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>

        _context.Set<DocumentVersion>()
        .ToDeltaCursorList<
            DocumentVersion,
            InternalDocumentVersionDto,
            DocumentVersionDto>(
            cursor,
            until,
            pageSize,
            q => q.ToInternalDto(),
            cancellationToken);

    private IQueryable<DocumentVersion> ApplyFilter(DocumentVersionFilterDto filter)
    {
        return _context.Set<DocumentVersion>()
            .Where(dv => dv.ExternalId == filter.DocumentId)
            .WhereIf(filter.CreatedFrom != null, dv => dv.CreatedAt >= filter!.CreatedFrom)
            .WhereIf(filter.CreatedTo != null, dv => dv.CreatedAt <= filter!.CreatedTo)      
            .WhereIf(filter.UpdatedFrom != null, dv => dv.UpdatedAt >= filter!.UpdatedFrom)
            .WhereIf(filter.UpdatedTo != null, dv => dv.UpdatedAt <= filter!.UpdatedTo);
    }
}