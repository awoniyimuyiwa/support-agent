using Domain.Shared;
using System.Linq.Expressions;

namespace Domain;

public interface IDocumentVersionRepository : IRepository<DocumentVersion>
{
    Task<DocumentVersionDto?> Get(
        Expression<Func<DocumentVersion, bool>> expression,
        bool ignoreQueryFilters = false,
        CancellationToken cancellationToken = default);

    Task<HashSet<string>> GetExistingContentHashes(
        IReadOnlyCollection<string> contentHashes, 
        CancellationToken cancellationToken = default);

    Task<HashSet<Guid>> GetExistingFileIds(
        IReadOnlyCollection<Guid> fileIds,
        CancellationToken cancellationToken = default);

    Task<HashSet<long>> GetVersionIdsWithChunks(
        IReadOnlyCollection<long> versionIds,
        CancellationToken cancellationToken = default);

    Task<bool> HasChunks(
        long id,
        CancellationToken cancellationToken = default);

    Task<PaginatedList<DocumentVersionDto>> Paginate(
        DocumentVersionFilterDto? filter,
        int pageNumber = Constants.MinPageNumber,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default);

    Task<CursorList<DocumentVersionDto>> Stream(
        DocumentVersionFilterDto? filter,
        Cursor? cursor,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves historical modifications and tombstones that fall within a strict server-controlled timeframe.
    /// </summary>
    public Task<CursorList<DocumentVersionDto>> StreamDeltas(
        Cursor? cursor,
        DateTimeOffset until,
        int pageSize = Constants.MaxPageSize,
        CancellationToken cancellationToken = default);
}
