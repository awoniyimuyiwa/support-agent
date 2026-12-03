using Domain;
using Domain.Shared;
using Infrastructure.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;
using System.Linq.Expressions;

namespace Infrastructure.EntityFrameworkCore.Repositories;

class DocumentRepository(
    ApplicationDbContext context) : BaseRepository<Document>(context), IDocumentRepository
{
    public async Task<DocumentDto?> Get(
        Expression<Func<Document, bool>> expression,
        CancellationToken cancellationToken = default)
    {
        return await _context.Set<Document>()
            .Where(expression)
            .ToInternalDto()
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, DocumentDto>> GetByNames(
        IReadOnlyCollection<string> names,
        CancellationToken cancellationToken = default)
    {
        IQueryable<Document> query = _context.Set<Document>();

        return await query
            .Where(x => names.Contains(x.Name))
            .ToDto()
            .ToDictionaryAsync(x => x.Name, cancellationToken);
    }

    public async Task<IReadOnlyCollection<DocumentChunkDto>> GetChunksByIndices(
         IReadOnlyCollection<(long DocumentVersionId, uint Index)> targets,
         CancellationToken cancellationToken = default)
    {
        if (targets.Count == 0)
        {
            return [];
        }

        var versionIds = targets
            .Select(t => t.DocumentVersionId)
            .Distinct()
            .ToList();

        var indices = targets
            .Select(t => t.Index)
            .Distinct()
            .ToList();

        var candidates = await _context.DocumentChunks
            .AsNoTracking()
            .Where(dc => versionIds.Contains(dc.DocumentVersionId) && indices.Contains(dc.Index))
            .Select(dc => new DocumentChunkDto(
                0d,
                dc.DocumentVersion.DocumentId,
                dc.DocumentVersionId,
                dc.Content,
                dc.Index))
            .ToListAsync(cancellationToken);

        var targetSet = targets.ToHashSet();

        return [.. candidates
            .Where(c => targetSet.Contains((c.DocumentVersionId, c.Index)))
            .OrderBy(c => c.DocumentVersionId)
            .ThenBy(c => c.Index)];
    }

    public Task<PaginatedList<DocumentDto>> Paginate(
        DocumentFilterDto? filter,
        int pageNumber = Constants.MinPageNumber,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>
       
        _context.Set<Document>()
        .ToPaginatedList<
            Document, 
            DocumentDto, 
            DocumentDto>(
            pageNumber,
            pageSize,
            q => q.ToInternalDto(),
            t => t.CreatedAt,
            filter: q => filter != null ? ApplyFilter(filter) : q,
            cancellationToken);

    public async Task<IReadOnlyCollection<DocumentChunkDto>> SemanticSearch(
         float[] prompt,
         long? categoryId = null,
         int maxResults = 5,
         CancellationToken cancellationToken = default)
    {
        // SET LOCAL requires an explicit transaction block; otherwise PostgreSQL resets hnsw.ef_search immediately
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

        // Temporarily increase dynamic search window evaluation size (default is 40) for higher recall
        await _context.Database.ExecuteSqlRawAsync(
            "SET LOCAL hnsw.ef_search = 100;",
            cancellationToken);

        var results = await _context.DocumentChunks
            .AsNoTracking()
            .WhereIf(categoryId != null, dc => dc.DocumentVersion.Document.DocumentCategoryId == categoryId)
            .Where(dc => dc.Vector != null
                         // The version & parent document IsDeleted checks are injected automatically by EF Core
                         && dc.DocumentVersion.CreatedAt == _context.DocumentVersions
                             .Where(dv => dv.DocumentId == dc.DocumentVersion.DocumentId)
                             .Max(dv => dv.CreatedAt))
            .Select(dc => new
            {
                Distance = dc.Vector!.CosineDistance(prompt),
                dc.DocumentVersion.DocumentId,
                dc.DocumentVersionId,
                dc.Content,
                dc.Index
            })
            .Where(r => r.Distance < 0.6)
            .OrderBy(r => r.Distance)
            .Take(maxResults)
            .ToListAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return [.. results.Select(r => new DocumentChunkDto(
            r.Distance,
            r.DocumentId,
            r.DocumentVersionId,
            r.Content,
            r.Index))];
    }

    public Task<CursorList<DocumentDto>> Stream(
        DocumentFilterDto? filter,
        Cursor? cursor,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>

        _context.Set<Document>()
        .ToCursorList<
            Document,
            InternalDocumentDto, 
            DocumentDto>(
            cursor,
            pageSize,
            q => q.ToInternalDto(),
            filter: q => filter != null ? ApplyFilter(filter) : q,
            cancellationToken);

    public Task<CursorList<DocumentDto>> StreamDeltas(
        Cursor? cursor,
        DateTimeOffset until,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default) =>

        _context.Set<Document>()
        .ToDeltaCursorList<
            Document,
            InternalDocumentDto,
            DocumentDto>(
            cursor,
            until,
            pageSize,
            q => q.ToInternalDto(),
            cancellationToken);

    private IQueryable<Document> ApplyFilter(DocumentFilterDto filter)
    {
        return _context.Set<Document>()
            .WhereIf(filter.Categories != null && filter.Categories.Length > 0, d => filter.Categories!.Contains(d.DocumentCategory.ExternalId))
            .WhereIf(filter.CreatedFrom != null, d => d.CreatedAt >= filter!.CreatedFrom)
            .WhereIf(filter.CreatedTo != null, d => d.CreatedAt <= filter!.CreatedTo)           
            .WhereIf(filter.UpdatedFrom != null, d => d.UpdatedAt >= filter!.UpdatedFrom)
            .WhereIf(filter.UpdatedTo != null, d => d.UpdatedAt <= filter!.UpdatedTo)
            .WhereIf(filter.SearchTerm != null, d => EF.Functions.ILike(d.Name, $"%{filter!.SearchTerm}%")); // Case-insensitive partial matching;
    }
}
