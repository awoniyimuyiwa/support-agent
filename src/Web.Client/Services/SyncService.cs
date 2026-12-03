using Api.Contracts.Models.V1;
using Domain.Shared;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using SqliteWasmHelper;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Web.Client.Data;
using Web.Client.Extensions;
using Web.Client.Http;
using Web.Client.Models;

namespace Web.Client.Services;

public class SyncService(
    AuthenticationStateProvider authStateProvider,
    ApiClient apiClient,
    BlobStorageClient blobStorageClient,
    ILogger<SyncService> logger,
    ISqliteWasmDbContextFactory<ApplicationDbContext> dbFactory,
    TimeProvider timeProvider)
{
    public async Task ApplyResolutions<TEntity>(
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, ResolutionChoice>> decisions,
        IReadOnlyCollection<TEntity> serverRecords,
        Func<ApplicationDbContext, DbSet<TEntity>> dbSetSelector,
        CancellationToken cancellationToken = default)
        where TEntity : class, ISyncableEntity
    {
        if (decisions is null || decisions.Count == 0) { return; }

        using var context = await dbFactory.CreateDbContextAsync();

        var targetIds = decisions.Keys.ToList();
        var clientRecords = await dbSetSelector(context)
            .Where(x => targetIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var serverMap = serverRecords.ToDictionary(x => x.Id);
        var properties = typeof(TEntity).GetProperties(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

        foreach (var recordKv in decisions)
        {
            var recordId = recordKv.Key;
            var fieldChoices = recordKv.Value;

            if (clientRecords.TryGetValue(recordId, out var clientRecord)
                && serverMap.TryGetValue(recordId, out var serverRecord))
            {
                var hasClientOverride = false;

                foreach (var choiceKv in fieldChoices)
                {
                    var propName = choiceKv.Key;
                    var userChoice = choiceKv.Value;

                    var property = properties.FirstOrDefault(p => p.Name == propName);
                    if (property is not null && property.CanWrite)
                    {
                        if (userChoice == ResolutionChoice.Server)
                        {
                            var serverValue = property.GetValue(serverRecord);
                            property.SetValue(clientRecord, serverValue);
                        }
                        else
                        {
                            hasClientOverride = true;
                        }
                    }
                }

                clientRecord.SyncStatus = hasClientOverride ? SyncStatus.PendingUpdate : SyncStatus.Synced;
                clientRecord.ConcurrencyStamp = serverRecord.ConcurrencyStamp;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    public Task<bool> CreateDocumentVersions(
        Guid? batchId = null,
        CancellationToken cancellationToken = default)
        => Create(
            querySelector: ctx => ctx.DocumentVersions
                .Include(x => x.StoredFile)
                .Where(x => x.SyncStatus == SyncStatus.PendingInsert
                    && x.StoredFile != null    
                    && x.StoredFile.ServerFileId != null
                    && string.IsNullOrWhiteSpace(x.SerializedErrors)),

            mapToRequest: entities => new CreateDocumentVersionRequest([.. entities
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id) // Ensure deterministic order
                .Select(x => new CreateDocumentVersionRequestItem(
                    x.Id,
                    x.ContentHash,
                    x.DocumentId,
                    x.StoredFile!.ServerFileId!.Value,
                    x.StoredFile.Type,
                    new DateTimeOffset(x.CreatedAt)))]),

            apiCall: apiClient.CreateDocumentVersions,

            batchId,
            cancellationToken);

    public async Task<bool> CreateTicketMessages(
        Guid? batchId = null,
        CancellationToken cancellationToken = default)
    {
        var isAdmin = await authStateProvider.IsAdmin();

        return await Create(
            querySelector: ctx => ctx.TicketMessages
                .Where(x => x.SyncStatus == SyncStatus.PendingInsert
                    && string.IsNullOrWhiteSpace(x.SerializedErrors)),

            mapToRequest: entities => new CreateTicketMessageRequest([.. entities
                 .OrderBy(x => x.CreatedAt)
                 .ThenBy(x => x.Id)
                 .Select(x => new CreateTicketMessageRequestItem(
                     x.Id,
                     x.TicketId,
                     x.Content,
                     new DateTimeOffset(x.CreatedAt)))]),

            apiCall: isAdmin
                ? apiClient.CreateAdminTicketMessages
                : apiClient.CreateTicketMessages,

            batchId,
            cancellationToken);
    }

    public Task FetchDocumentDeltas(CancellationToken cancellationToken = default)
        => FetchDeltas(

            apiCall: apiClient.StreamDocumentDeltas,
            dbSetSelector: ctx => ctx.Documents,

            updateAction: (clientRecord, serverRecord) =>
            {
                clientRecord.DocumentCategoryId = serverRecord.CategoryId;
                clientRecord.Name = serverRecord.Name;
                clientRecord.CreatedAt = serverRecord.CreatedAt.DateTime;
                clientRecord.UpdatedAt = serverRecord.UpdatedAt.DateTime;
                clientRecord.ConcurrencyStamp = serverRecord.ConcurrencyStamp;
                clientRecord.IsDeleted = serverRecord.IsDeleted;
            },

            createFunc: (DocumentSyncItem d) => new Document
            {
                Id = d.Id,
                DocumentCategoryId = d.CategoryId,
                Name = d.Name,
                CreatedAt = d.CreatedAt.DateTime,
                UpdatedAt = d.UpdatedAt.DateTime,
                ConcurrencyStamp = d.ConcurrencyStamp,
                IsDeleted = d.IsDeleted,
                SyncStatus = SyncStatus.Synced
            },

            cancellationToken,

            uniqueKeySelector: d => d.Name);

    public Task FetchDocumentCategoryDeltas(CancellationToken cancellationToken = default)
        => FetchDeltas(

            apiCall: apiClient.StreamDocumentCategoryDeltas,
            dbSetSelector: ctx => ctx.DocumentCategories,

            updateAction: (clientRecord, serverRecord) =>
            {
                clientRecord.Description = serverRecord.Description;
                clientRecord.Name = serverRecord.Name;
                clientRecord.CreatedAt = serverRecord.CreatedAt.DateTime;
                clientRecord.UpdatedAt = serverRecord.UpdatedAt.DateTime;
                clientRecord.ConcurrencyStamp = serverRecord.ConcurrencyStamp;
                clientRecord.IsDeleted = serverRecord.IsDeleted;
            },

            createFunc: (DocumentCategorySyncItem dc) => new DocumentCategory
            {
                Id = dc.Id,
                Description = dc.Description,
                Name = dc.Name,
                CreatedAt = dc.CreatedAt.DateTime,
                UpdatedAt = dc.UpdatedAt.DateTime,
                ConcurrencyStamp = dc.ConcurrencyStamp,
                IsDeleted = dc.IsDeleted,
                SyncStatus = SyncStatus.Synced
            },

            cancellationToken,

            uniqueKeySelector: dc => dc.Name);

    public Task FetchDocumentVersionDeltas(CancellationToken cancellationToken = default)
        => FetchDeltas(

            apiCall: apiClient.StreamDocumentVersionDeltas,
            dbSetSelector: ctx => ctx.DocumentVersions,

            updateAction: (clientRecord, serverRecord) =>
            {
                // Only timestamps and soft delete status can be updated
                clientRecord.CreatedAt = serverRecord.CreatedAt.DateTime;
                clientRecord.UpdatedAt = serverRecord.UpdatedAt.DateTime;
                clientRecord.ConcurrencyStamp = serverRecord.ConcurrencyStamp;
                clientRecord.IsDeleted = serverRecord.IsDeleted;

                // Backfill StoredFile metadata if missing on an existing record
                if (clientRecord.StoredFileId is null)
                {
                    clientRecord.StoredFile = new StoredFile
                    {
                        Id = Guid.NewGuid(),
                        Bytes = []
                    };
                }
            },

            createFunc: (DocumentVersionSyncItem dv) => new DocumentVersion
            {
                Id = dv.Id,
                ContentHash = dv.ContentHash,
                DocumentId = dv.DocumentId,
                CreatedAt = dv.CreatedAt.DateTime,
                UpdatedAt = dv.UpdatedAt.DateTime,
                ConcurrencyStamp = dv.ConcurrencyStamp,
                IsDeleted = dv.IsDeleted,
                SyncStatus = SyncStatus.Synced,
                StoredFile = new StoredFile
                {
                    Id = Guid.NewGuid(),
                    Bytes = []
                }
            },

            cancellationToken,

            uniqueKeySelector: dv => dv.ContentHash);

    public async Task FetchTicketDeltas(CancellationToken cancellationToken = default)
    {
        var isAdmin = await authStateProvider.IsAdmin();
        
        await FetchDeltas(

            apiCall: isAdmin ? apiClient.StreamAllTicketDeltas : apiClient.StreamTicketDeltas,
            dbSetSelector: ctx => ctx.Tickets,

            updateAction: (clientRecord, serverRecord) =>
            {
                clientRecord.Description = serverRecord.Description;
                clientRecord.Priority = serverRecord.Priority;
                clientRecord.Status = serverRecord.Status;
                clientRecord.Title = serverRecord.Title;
                clientRecord.CreatedAt = serverRecord.CreatedAt.DateTime;
                clientRecord.UpdatedAt = serverRecord.UpdatedAt.DateTime;
                clientRecord.ConcurrencyStamp = serverRecord.ConcurrencyStamp;
                clientRecord.IsDeleted = serverRecord.IsDeleted;
            },

            createFunc: (TicketSyncResponseItem tm) => new Ticket
            {
                Id = tm.Id,
                CreatedByUserId = tm.CreatedByUserId,
                Description = tm.Description,
                Priority = tm.Priority,
                Status = tm.Status,
                Title = tm.Title,
                CreatedAt = tm.CreatedAt.DateTime,
                UpdatedAt = tm.UpdatedAt.DateTime,
                ConcurrencyStamp = tm.ConcurrencyStamp,
                SyncStatus = SyncStatus.Synced
            },
            cancellationToken);
    }

    public async Task FetchTicketMessageDeltas(CancellationToken cancellationToken = default)
    {
        var isAdmin = await authStateProvider.IsAdmin();

        await FetchDeltas(
            apiCall: (next, token) => isAdmin
                ? apiClient.StreamAllTicketMessageDeltas(next, ticketId: null, token)
                : apiClient.StreamTicketMessageDeltas(next, ticketId: null, token),
            dbSetSelector: ctx => ctx.TicketMessages,

            updateAction: (clientRecord, serverRecord) =>
            {
                clientRecord.Content = serverRecord.Content;
                clientRecord.Sender = serverRecord.Sender;
                clientRecord.SourceName = serverRecord.SourceName;
                clientRecord.CreatedAt = serverRecord.CreatedAt.DateTime;
                clientRecord.UpdatedAt = serverRecord.UpdatedAt.DateTime;
                clientRecord.IsDeleted = serverRecord.IsDeleted;
            },

            createFunc: (TicketMessageSyncItem tm) => new TicketMessage
            {
                Id = tm.Id,
                TicketId = tm.TicketId,
                Content = tm.Content,
                Sender = tm.Sender,
                SourceName = tm.SourceName,
                CreatedAt = tm.CreatedAt.DateTime,
                UpdatedAt = tm.UpdatedAt.DateTime,
                IsDeleted = tm.IsDeleted,
                SyncStatus = SyncStatus.Synced
            },

            cancellationToken);
    }

    public Task<(IReadOnlyCollection<(Document Client, Document Server)> Conflicts, bool HasMore)> SyncDocuments(
        Guid? batchId = null,
        CancellationToken cancellationToken = default)
        => Sync(
            batchId,

            mapToRequest: items => new DocumentSyncRequest([.. items
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id) // Ensure deterministic order
                .Select(x => new DocumentSyncItem(
                    x.Id,
                    x.DocumentCategoryId,
                    x.Name,
                    x.CreatedAt,
                    x.UpdatedAt,
                    x.ConcurrencyStamp,
                    x.IsDeleted))]),

            apiCall: apiClient.SyncDocuments,

            mapToEntity: (DocumentSyncItem d) => new Document
            {

                Id = d.Id,
                DocumentCategoryId = d.CategoryId,
                Name = d.Name,
                CreatedAt = d.CreatedAt.DateTime,
                UpdatedAt = d.UpdatedAt.DateTime,
                ConcurrencyStamp = d.ConcurrencyStamp,
                IsDeleted = d.IsDeleted,
                SyncStatus = SyncStatus.Synced
            },

            dbSetSelector: ctx => ctx.Documents,
            cancellationToken);

    public Task<(IReadOnlyCollection<(DocumentCategory Client, DocumentCategory Server)> Conflicts, bool HasMore)> SyncDocumentCategories(
        Guid? batchId = null,
        CancellationToken cancellationToken = default)
        => Sync(
            batchId,

            mapToRequest: items => new DocumentCategorySyncRequest([.. items
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .Select(x => new DocumentCategorySyncItem(
                    x.Id,
                    x.Description,
                    x.Name,
                    x.CreatedAt,
                    x.UpdatedAt,
                    x.ConcurrencyStamp,
                    x.IsDeleted
            ))]),
  
            apiCall: apiClient.SyncDocumentCategories,

            mapToEntity: (DocumentCategorySyncItem dc) => new DocumentCategory
            {
                Id = dc.Id,
                Description = dc.Description,
                Name = dc.Name,
                CreatedAt = dc.CreatedAt.DateTime,
                UpdatedAt = dc.UpdatedAt.DateTime,
                ConcurrencyStamp = dc.ConcurrencyStamp,
                IsDeleted = dc.IsDeleted,
                SyncStatus = SyncStatus.Synced
            },

            dbSetSelector: ctx => ctx.DocumentCategories,
            cancellationToken);

    public async Task<(IReadOnlyCollection<(DocumentVersion Client, DocumentVersion Server)> Conflicts, bool HasMore)> SyncDocumentVersions(
        Guid? batchId = null,
        CancellationToken cancellationToken = default)
    { 
        return await Sync(
            batchId,

            mapToRequest: items => new DocumentVersionSyncRequest([.. items
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .Select(x => new DocumentVersionSyncRequestItem(
                    x.Id,
                    x.UpdatedAt,
                    x.ConcurrencyStamp,
                    x.IsDeleted
            ))]),

            apiCall: apiClient.SyncDocumentVersions,

            mapToEntity: (DocumentVersionSyncItem dv) => new DocumentVersion
            {
                Id = dv.Id,
                DocumentId = dv.DocumentId,
                CreatedAt = dv.CreatedAt.DateTime,
                UpdatedAt = dv.UpdatedAt.DateTime,
                ConcurrencyStamp = dv.ConcurrencyStamp,
                IsDeleted = dv.IsDeleted,
                SyncStatus = SyncStatus.Synced
            },

            dbSetSelector: ctx => ctx.DocumentVersions,
            cancellationToken);
    }

    public async Task<(IReadOnlyCollection<(Ticket Client, Ticket Server)> Conflicts, bool HasMore)> SyncTickets(
        Guid? batchId = null,
        CancellationToken cancellationToken = default)
    {
        var authState = await authStateProvider.GetAuthenticationStateAsync();
        var user = authState.User;
        var isAdmin = user.IsAdmin;
        var userId = user.Id;

        var (conflicts, hasMore) = await Sync(
            batchId,

            mapToRequest: items => isAdmin ? (object)new FullTicketSyncRequest([.. items
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .Select(x => new FullTicketSyncRequestItem(
                    x.Id,
                    x.Description,
                    x.Priority,
                    x.Status,
                    x.Title,
                    x.CreatedAt,
                    x.UpdatedAt,
                    x.ConcurrencyStamp,
                    x.IsDeleted))])
            : new TicketSyncRequest([.. items
                .OrderBy(x => x.Id)
                .Select(x => new TicketSyncRequestItem(
                    x.Id,
                    x.Description,
                    x.Title,
                    x.CreatedAt,
                    x.UpdatedAt,
                    x.ConcurrencyStamp,
                    x.IsDeleted))]),

            apiCall: (request, idempotencyKey, ct) => request switch
            {
                FullTicketSyncRequest fullReq => apiClient.SyncAllTickets(fullReq, idempotencyKey, ct),
                TicketSyncRequest standardReq => apiClient.SyncTickets(standardReq, idempotencyKey, ct),
                _ => throw new InvalidOperationException($"Unsupported request type: {request.GetType().Name}")
            },

            mapToEntity: (TicketSyncResponseItem t) => new Ticket
            {
                Id = t.Id,
                CreatedByUserId = t.CreatedByUserId,
                Description = t.Description,
                Priority = t.Priority,
                Status = t.Status,
                Title = t.Title,
                CreatedAt = t.CreatedAt.DateTime,
                UpdatedAt = t.UpdatedAt.DateTime,
                ConcurrencyStamp = t.ConcurrencyStamp,
                IsDeleted = t.IsDeleted,
                SyncStatus = SyncStatus.Synced
            },

            dbSetSelector: ctx => isAdmin ? ctx.Tickets : ctx.Tickets.Where(t => t.CreatedByUserId == userId),
            cancellationToken);

        // For Non-Admins, process and strip out specific server-side conflicts
        if (!isAdmin && conflicts.Count > 0)
        {
            // The server returns a conflict payload for tickets the user didn't create (or lost access to)
            // to signal an authorization violation. We purge them from this user's conflict UI but leave them in the local DB for shared users/admins.
            var idsToRemove = conflicts
                .Where(t => t.Server.CreatedByUserId != userId)
                .Select(t => t.Server.Id)
                .ToHashSet();

            // The user created the ticket, but it was closed or modified on the server, meaning they can no longer update it.
            var idsToUpdate = conflicts
                .Where(t => t.Server.Status != TicketStatus.Open && t.Server.CreatedByUserId == userId)
                .Select(t => t.Server.Id)
                .ToList();

            using var context = await dbFactory.CreateDbContextAsync();
            if (idsToUpdate.Count > 0)
            {
                var clientMap = await context.Tickets
                    .Where(t => idsToUpdate.Contains(t.Id))
                    .ToDictionaryAsync(t => t.Id, cancellationToken);

                foreach (var conflict in conflicts.Where(c => idsToUpdate.Contains(c.Server.Id)))
                {
                    var serverTicket = conflict.Server;

                    if (clientMap.TryGetValue(serverTicket.Id, out var client)
                         && client.LocalConcurrencyStamp == conflict.Client.LocalConcurrencyStamp)
                    {
                        // Ensure OriginalValue is the pre-flight stamp and rotate to a new stamp
                        var stampProp = context.Entry(client)
                            .Property(nameof(ISyncableEntity.LocalConcurrencyStamp));
                        stampProp.OriginalValue = conflict.Client.LocalConcurrencyStamp;
                        client.LocalConcurrencyStamp = Guid.NewGuid().ToString();

                        client.Description = serverTicket.Description;
                        client.Priority = serverTicket.Priority;
                        client.Status = serverTicket.Status;
                        client.Title = serverTicket.Title;
                        client.CreatedAt = serverTicket.CreatedAt;
                        client.UpdatedAt = serverTicket.UpdatedAt;
                        client.ConcurrencyStamp = serverTicket.ConcurrencyStamp;
                        client.IsDeleted = serverTicket.IsDeleted;
                        client.SyncStatus = SyncStatus.Synced;
                    }
                }

                await context.SaveChangesAsync(cancellationToken);
            }

            // Filter out both sets so the user doesn't have to deal with them in the UI
            var filteredConflicts = conflicts
                .Where(t => !idsToRemove.Contains(t.Server.Id) && !idsToUpdate.Contains(t.Server.Id))
                .ToList();

            return (filteredConflicts.AsReadOnly(), hasMore);
        }

        return (conflicts, hasMore);
    }

    public Task<bool> UploadDocumentVersionFiles(
        Guid? batchId = null,
        CancellationToken cancellationToken = default) => UploadFiles(
            apiClient.CreateDocumentVersionUploadUrls,
            dbSetSelector: ctx => ctx.DocumentVersions,
            batchId,
            cancellationToken);

    public async Task UpdateTicketStatus(
        TicketStatusUpdatedEvent statusEvent,
        CancellationToken cancellationToken = default)
    {
        using var context = await dbFactory.CreateDbContextAsync();

        var ticket = await context.Tickets
            .FirstOrDefaultAsync(t => t.Id == statusEvent.TicketId, cancellationToken);

        if (ticket is null)
        {
            return;
        }

        // Do not overwrite if the user has pending offline edits to this ticket,
        // or if the status is already up to date
        if (ticket.SyncStatus != SyncStatus.Synced 
            || ticket.Status == statusEvent.Status)
        {
            return;
        }

        ticket.Status = statusEvent.Status;
        ticket.UpdatedAt = statusEvent.UpdatedAt.DateTime;
        ticket.LocalConcurrencyStamp = Guid.NewGuid().ToString();

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpsertTicketMessage(
        TicketMessageSyncItem item,
        CancellationToken cancellationToken = default)
    {
        using var context = await dbFactory.CreateDbContextAsync();

        var existing = await context.TicketMessages
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(m => m.Id == item.Id, cancellationToken);

        if (item.IsDeleted)
        {
            if (existing is not null)
            {
                context.TicketMessages.Remove(existing);
                await context.SaveChangesAsync(cancellationToken);
            }

            return;
        }

        if (existing is null)
        {
            context.TicketMessages.Add(new TicketMessage
            {
                Id = item.Id,
                TicketId = item.TicketId,
                Content = item.Content,
                Sender = item.Sender,
                SourceName = item.SourceName,
                CreatedAt = item.CreatedAt.DateTime,
                UpdatedAt = item.UpdatedAt.DateTime,
                IsDeleted = false,
                SyncStatus = SyncStatus.Synced,
                LocalConcurrencyStamp = Guid.NewGuid().ToString()
            });
        }
        else
        {
            existing.Content = item.Content;
            existing.Sender = item.Sender;
            existing.SourceName = item.SourceName;
            existing.CreatedAt = item.CreatedAt.DateTime;
            existing.UpdatedAt = item.UpdatedAt.DateTime;
            existing.IsDeleted = false;
            existing.SyncStatus = SyncStatus.Synced;
            existing.SerializedErrors = null;
            existing.LocalConcurrencyStamp = Guid.NewGuid().ToString();
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> Create<TEntity, TRequest>(
        Func<ApplicationDbContext, IQueryable<TEntity>> querySelector,
        Func<IReadOnlyCollection<TEntity>, TRequest> mapToRequest,
        Func<TRequest, Guid, CancellationToken, Task<HttpResponseMessage>> apiCall,
        Guid? batchId,
        CancellationToken cancellationToken) where TEntity : class, ISyncableEntity
    {
        var (activeBatchId, pendingItems) = await GetOrCreateSyncBatch(
            querySelector,
            mapToRequest,
            SyncType.Create,
            batchId,
            cancellationToken);
        if (pendingItems.Count == 0) { return false; }

        var currentStamps = pendingItems.ToDictionary(x => x.Id, x => x.LocalConcurrencyStamp);

        var request = mapToRequest(pendingItems);

        using var response = await apiCall(
            request,
            activeBatchId,
            cancellationToken);

        using var context = await dbFactory.CreateDbContextAsync();

        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            var problemDetails = await response.Content.ReadFromJsonAsync<ApiValidationProblemDetails>(cancellationToken);
            int totalMappedItemErrors = 0;

            if (problemDetails?.Errors is not null)
            {
                for (int i = 0; i < pendingItems.Count; i++)
                {
                    var prefix = $"{nameof(CreateDocumentVersionRequest.Items)}[{i}].";
                    var indexErrors = problemDetails.Errors
                        .Where(kvp => kvp.Key.StartsWith(prefix))
                        .ToDictionary(
                            kvp => kvp.Key.Replace(prefix, ""),
                            kvp => kvp.Value
                        );

                    if (indexErrors.Count > 0)
                    {
                        totalMappedItemErrors += indexErrors.Count;
                        var targetEntity = context.Set<TEntity>().Attach(pendingItems[i]).Entity;

                        // Ensure OriginalValue is the pre-flight stamp and rotate to a new stamp
                        var stampProp = context.Entry(targetEntity).Property(nameof(ISyncableEntity.LocalConcurrencyStamp));
                        stampProp.OriginalValue = pendingItems[i].LocalConcurrencyStamp;
                        targetEntity.LocalConcurrencyStamp = Guid.NewGuid().ToString();

                        targetEntity.SerializedErrors = JsonSerializer.Serialize(indexErrors);
                    }
                }
            }

            if (totalMappedItemErrors == 0)
            {
                response.EnsureSuccessStatusCode();
            }
        }
        else
        {
            response.EnsureSuccessStatusCode();

            var itemIds = pendingItems.Select(x => x.Id).ToList();

            var itemsToUpdate = await context.Set<TEntity>()
                .Where(x => itemIds.Contains(x.Id))
                .ToListAsync(cancellationToken);

            foreach (var item in itemsToUpdate)
            {
                if (currentStamps.TryGetValue(item.Id, out var sentStamp)
                    && item.LocalConcurrencyStamp == sentStamp)
                {
                    // Ensure OriginalValue is the pre-flight stamp and rotate to a new stamp
                    var stampProp = context.Entry(item).Property(nameof(ISyncableEntity.LocalConcurrencyStamp));
                    stampProp.OriginalValue = sentStamp;
                    item.LocalConcurrencyStamp = Guid.NewGuid().ToString();

                    item.SyncStatus = SyncStatus.Synced;
                }
            }
        }

        var batchToDelete = await context.SyncBatches
            .FirstOrDefaultAsync(b => b.Id == activeBatchId, cancellationToken);
        if (batchToDelete is not null)
        {
            context.SyncBatches.Remove(batchToDelete);
        }

        await context.SaveChangesAsync(cancellationToken);

        return pendingItems.Count >= Api.Contracts.Constants.MaxLengthOfList;
    }

    private async Task FetchDeltas<TEntity, TSyncableModel>(
        Func<string?, CancellationToken, Task<HttpResponseMessage>> apiCall,
        Func<ApplicationDbContext, DbSet<TEntity>> dbSetSelector,
        Action<TEntity, TSyncableModel> updateAction,
        Func<TSyncableModel, TEntity> createFunc,
        CancellationToken cancellationToken,
        Func<TEntity, string>? uniqueKeySelector = null)

        where TEntity : class, ISyncableEntity
        where TSyncableModel : class, ISyncableModel
    {
        var entityTypeName = typeof(TEntity).Name;
        bool hasMore = true;
        var user = (await authStateProvider.GetAuthenticationStateAsync()).User;
        var userId = user.Id;
        var isAdmin = user.IsAdmin;

        while (hasMore)
        {
            string? nextCursorToken = null;
            using (var readContext = await dbFactory.CreateDbContextAsync())
            {
                var syncMetadata = await (isAdmin
                    ? readContext.SyncMetadatas.AsNoTracking().Where(s => s.UserId == null)
                    : readContext.SyncMetadatas.AsNoTracking().Where(s => s.UserId == userId))
                   .FirstOrDefaultAsync(x => x.EntityTypeName == entityTypeName, cancellationToken);
                nextCursorToken = syncMetadata?.Cursor;
            }

            using var response = await apiCall(nextCursorToken, cancellationToken);
            response.EnsureSuccessStatusCode();

            var result = await response.Content
                .ReadFromJsonAsync<DeltaResponse<TSyncableModel>>(cancellationToken);
            if (result is null || result.Items.Count == 0)
            {
                hasMore = false;
                break;
            }

            var deltaIds = result.Items.Select(d => d.Id).ToList();

            using var writeContext = await dbFactory.CreateDbContextAsync();
            var dbSet = dbSetSelector(writeContext);

            var clientRecords = await dbSet
                .IgnoreQueryFilters()
                .Where(x => deltaIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, cancellationToken);

            Dictionary<string, TEntity> localUnsyncedKeys = new(StringComparer.OrdinalIgnoreCase);
            if (uniqueKeySelector is not null)
            {
                var unsyncedRecords = await dbSet
                    .IgnoreQueryFilters()
                    .Where(x => x.SyncStatus == SyncStatus.PendingInsert
                             || x.SyncStatus == SyncStatus.PendingUpdate)
                    .ToListAsync(cancellationToken);

                foreach (var record in unsyncedRecords)
                {
                    var name = uniqueKeySelector(record)?.Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        localUnsyncedKeys.TryAdd(name, record);
                    }
                }
            }

            foreach (var item in result.Items)
            {
                if (clientRecords.TryGetValue(item.Id, out var clientRecord))
                {
                    if (item.IsDeleted)
                    {
                        dbSet.Remove(clientRecord);
                        continue;
                    }

                    if (clientRecord.SyncStatus != SyncStatus.Synced) { continue; }

                    if (uniqueKeySelector is not null)
                    {
                        var serverMockup = createFunc(item);
                        var incomingKey = uniqueKeySelector(serverMockup)?.Trim();

                        if (!string.IsNullOrWhiteSpace(incomingKey)
                            && localUnsyncedKeys.TryGetValue(incomingKey, out var conflictingRecord)
                            && conflictingRecord.Id != item.Id)
                        {
                            continue;
                        }
                    }

                    updateAction(clientRecord, item);
                    clientRecord.SyncStatus = SyncStatus.Synced;
                    clientRecord.LocalConcurrencyStamp = Guid.NewGuid().ToString();
                }
                else
                {
                    if (item.IsDeleted) { continue; }

                    var newRecord = createFunc(item);

                    if (uniqueKeySelector is not null)
                    {
                        var newRecordKey = uniqueKeySelector(newRecord)?.Trim();
                        if (!string.IsNullOrWhiteSpace(newRecordKey)
                            && localUnsyncedKeys.ContainsKey(newRecordKey))
                        {
                            continue;
                        }
                    }

                    newRecord.SyncStatus = SyncStatus.Synced;
                    newRecord.LocalConcurrencyStamp = Guid.NewGuid().ToString();
                    dbSet.Add(newRecord);
                }
            }

            var metadata = await (isAdmin
                ? writeContext.SyncMetadatas.Where(s => s.UserId == null)
                : writeContext.SyncMetadatas.Where(s => s.UserId == userId))
                .FirstOrDefaultAsync(x => x.EntityTypeName == entityTypeName, cancellationToken);
            if (metadata is null)
            {
                metadata = new SyncMetadata
                {
                    Id = Guid.NewGuid(),
                    EntityTypeName = entityTypeName,
                    UserId = isAdmin ? null : userId
                };
                writeContext.SyncMetadatas.Add(metadata);
                logger.LogInformation("Added new sync metadata");
            }

            metadata.Cursor = result.Next;
            metadata.LastSyncedAt = result.Until.DateTime;

            if (string.IsNullOrWhiteSpace(result.Next))
            {
                hasMore = false;
            }

            await writeContext.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<(IReadOnlyCollection<(TEntity Client, TEntity Server)> Conflicts, bool HasMore)> Sync<
        TEntity,
        TRequest,
        TSyncableModel>(
        Guid? batchId,
        Func<IReadOnlyCollection<TEntity>, TRequest> mapToRequest,
        Func<TRequest, Guid, CancellationToken, Task<HttpResponseMessage>> apiCall,
        Func<TSyncableModel, TEntity> mapToEntity,
        Func<ApplicationDbContext, IQueryable<TEntity>> dbSetSelector,
        CancellationToken cancellationToken)

        where TEntity : class, ISyncableEntity
        where TSyncableModel : class, ISyncableModel
    {
        var (activeBatchId, entities) = await GetOrCreateSyncBatch(
            dbSetSelector,
            mapToRequest,
            SyncType.Sync,
            batchId,
            cancellationToken);
        if (entities.Count == 0) { return ([], false); }

        var currentStamps = entities.ToDictionary(e => e.Id, e => e.LocalConcurrencyStamp);

        var request = mapToRequest(entities);
        using var response = await apiCall(request, activeBatchId, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);    
            logger.LogWarning("Sync API call failed with: {ErrorBody}", errorBody);
        }
        response.EnsureSuccessStatusCode();

        var result = await response.Content
            .ReadFromJsonAsync<SyncResponse<TSyncableModel>>(cancellationToken);
        if (result is null) { return ([], false); }

        var conflictedIds = result
            .Conflicts
            .Select(c => c.Id)
            .ToHashSet();

        var successfulIds = entities
            .Where(e => !conflictedIds.Contains(e.Id))
            .Select(e => e.Id)
            .ToList();

        using var context = await dbFactory.CreateDbContextAsync();

        if (successfulIds.Count > 0)
        {
            var recordsToUpdate = await dbSetSelector(context)
                .Where(x => successfulIds.Contains(x.Id))
                .ToListAsync(cancellationToken);
            foreach (var record in recordsToUpdate)
            {
                if (currentStamps.TryGetValue(record.Id, out var currentStamp)
                    && record.LocalConcurrencyStamp == currentStamp)
                {
                    // Ensure OriginalValue is the pre-flight stamp and rotate to a new stamp
                    // Force EF Core to emit: WHERE Id = @id AND LocalConcurrencyStamp = @currentStamp
                    var entry = context.Entry(record);
                    var stampProp = entry.Property(nameof(ISyncableEntity.LocalConcurrencyStamp));
                    stampProp.OriginalValue = currentStamp;
                    record.LocalConcurrencyStamp = Guid.NewGuid().ToString();

                    record.SyncStatus = SyncStatus.Synced;
                }
            }
        }

        var batchToDelete = await context.SyncBatches
            .FirstOrDefaultAsync(b => b.Id == activeBatchId, cancellationToken);
        if (batchToDelete is not null)
        {
            context.SyncBatches.Remove(batchToDelete);
        }

        await context.SaveChangesAsync(cancellationToken);

        var clientMap = entities
            .Where(e => conflictedIds.Contains(e.Id))
            .ToDictionary(e => e.Id);

        var conflicts = result.Conflicts
            .Select(conflict =>
            {
                var server = mapToEntity(conflict);
                // Safely extract the exact matching client side counterpart
                return (Client: clientMap[server.Id], Server: server);
            })
            .ToList();

        var hasMore = entities.Count >= Api.Contracts.Constants.MaxLengthOfList;
       
        return (conflicts, hasMore);
    }

    private async Task<bool> UploadFiles<TEntity>(
        Func<CreateUploadUrlRequest,
            Guid,
            CancellationToken,
            Task<HttpResponseMessage>> apiCall,

        Func<ApplicationDbContext,
            DbSet<TEntity>> dbSetSelector,

        Guid? batchId,

        CancellationToken cancellationToken) where TEntity : class, IHasFile
    {
        static CreateUploadUrlRequest MapToRequest(IReadOnlyCollection<TEntity> items) =>
            new([.. items
            .OrderBy(e => e.Id)
            .Select(e => new CreateUploadUrlRequestItem(e.StoredFile!.Type, e.Id))]);

        var (activeBatchId, pendingItems) = await GetOrCreateSyncBatch(
            querySelector: ctx => dbSetSelector(ctx)
                .Include(e => e.StoredFile)
                .Where(e => e.SyncStatus == SyncStatus.PendingInsert
                            && e.StoredFile != null
                            && e.StoredFile.ServerFileId == null),
            mapToRequest: MapToRequest,
            type: SyncType.UploadFiles,
            existingBatchId: batchId,
            cancellationToken: cancellationToken);

        if (pendingItems.Count == 0) { return false; }

        var request = MapToRequest(pendingItems);

        // If process crashes mid flight and a sync batch is resumed
        // the server will send the same storage urls and file ids it sent previously
        // the server's cache duration will be approximately that of the TTL of the urls
        using var response = await apiCall(
            request,
            activeBatchId,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        var apiResult = await response.Content.ReadFromJsonAsync<UploadUrlsResponse>(cancellationToken);

        var updatesMap = new Dictionary<Guid, Guid>();
        var uploadTasks = new List<Task>();

        foreach (var entity in pendingItems)
        {
            if (entity.StoredFile != null && apiResult!.Map.TryGetValue(entity.Id, out var responseItem))
            {
                var storedFile = entity.StoredFile;
                var uploadUrl = responseItem.Url;
                updatesMap[storedFile.Id] = responseItem.FileId;

                uploadTasks.Add(blobStorageClient.Upload(
                    new Uri(uploadUrl),
                    storedFile.Bytes,
                    storedFile.Type,
                    cancellationToken));
            }
        }

        await Task.WhenAll(uploadTasks);

        using var context = await dbFactory.CreateDbContextAsync();

        if (updatesMap.Count > 0)
        {
            var filesToUpdate = await context.StoredFiles
                .Where(f => updatesMap.Keys.Contains(f.Id))
                .ToListAsync(cancellationToken);

            foreach (var file in filesToUpdate)
            {
                if (updatesMap.TryGetValue(file.Id, out var serverId))
                {
                    file.ServerFileId = serverId;
                }
            }
        }

        var batchToDelete = await context.SyncBatches
            .FirstOrDefaultAsync(b => b.Id == activeBatchId, cancellationToken);
        if (batchToDelete is not null)
        {
            context.SyncBatches.Remove(batchToDelete);
        }

        await context.SaveChangesAsync(cancellationToken);

        return pendingItems.Count >= Api.Contracts.Constants.MaxLengthOfList;
    }

    private async Task<(Guid BatchId, List<TEntity> Entities)> GetOrCreateSyncBatch<TEntity, TRequest>(
        Func<ApplicationDbContext, IQueryable<TEntity>> querySelector,
        Func<IReadOnlyCollection<TEntity>, TRequest> mapToRequest,
        SyncType type,
        Guid? existingBatchId,
        CancellationToken cancellationToken) where TEntity : class, ISyncableEntity
    {
        if (existingBatchId is Guid batchId && batchId != Guid.Empty)
        {
            using var context = await dbFactory.CreateDbContextAsync();
            var entityTypeName = typeof(TEntity).Name;

            var existingBatch = await context.SyncBatches
                .FirstOrDefaultAsync(
                    b => b.Id == batchId
                         && b.EntityTypeName == entityTypeName
                         && b.Type == type,
                    cancellationToken);

            if (existingBatch is not null)
            {
                var entityIds = JsonSerializer.Deserialize<List<Guid>>(existingBatch.SerializedEntityIds) ?? [];

                var entities = await querySelector(context)
                    .Where(x => entityIds.Contains(x.Id))
                    .OrderBy(x => x.CreatedAt)
                    .ThenBy(x => x.Id)
                    .ToListAsync(cancellationToken);

                if (entities.Count == entityIds.Count
                    && ComputeRequestHash(mapToRequest(entities)) == existingBatch.Hash)
                {
                    return (batchId, entities);
                }

                logger.LogWarning(
                    "Discarding stranded synchronization batch {BatchId} because payload hash changed.",
                    existingBatch.Id);

                context.SyncBatches.Remove(existingBatch);
                await context.SaveChangesAsync(cancellationToken);
            }
        }

        var newBatchId = Guid.NewGuid();
        var newEntities = await CreateSyncBatch(
            querySelector,
            mapToRequest,
            newBatchId,
            type,
            cancellationToken);

        return (newBatchId, newEntities);
    }

    private async Task<List<TEntity>> CreateSyncBatch<TEntity, TRequest>(
        Func<ApplicationDbContext, IQueryable<TEntity>> querySelector,
        Func<IReadOnlyCollection<TEntity>, TRequest> mapToRequest,
        Guid batchId,
        SyncType type,
        CancellationToken cancellationToken) where TEntity : class, ISyncableEntity
    {
        using var context = await dbFactory.CreateDbContextAsync();

        var query = querySelector(context);
        if (type == SyncType.Sync)
        {
            query = query.Where(x => x.SyncStatus != SyncStatus.Synced);
        }

        var entities = await query
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .Take(Api.Contracts.Constants.MaxLengthOfList)
            .ToListAsync(cancellationToken);
        if (entities.Count == 0) { return entities; }

        var request = mapToRequest(entities);

        var batch = new SyncBatch
        {
            Id = batchId,
            EntityTypeName = typeof(TEntity).Name,
            Hash = ComputeRequestHash(request),
            SerializedEntityIds = JsonSerializer.Serialize(entities.Select(x => x.Id).ToList()),
            Type = type,
            CreatedAt = timeProvider.GetUtcNow().DateTime
        };

        context.SyncBatches.Add(batch);
        await context.SaveChangesAsync(cancellationToken);

        return entities;
    }

    private static string ComputeRequestHash<TRequest>(TRequest request)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(request);
        var hashBytes = SHA256.HashData(jsonBytes);

        return Convert.ToBase64String(hashBytes);
    }
}
