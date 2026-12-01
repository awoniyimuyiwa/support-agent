using Application.Contracts;
using Application.Contracts.BackgroundJobs;
using Domain;
using Domain.Shared.BackgroundJobs;
using Microsoft.Extensions.Logging;

namespace Application.BackgroundJobs.Handlers;

[BackgroundJobHandler(BackgroundJobType.DocumentVersionCreated)]
class DocumentVersionCreatedHandler(
    IDocumentVersionRepository documentVersionRepository,
    IEmbeddingService embeddingService,
    IFileStorageService fileStorageService,
    ILogger<DocumentVersionCreatedHandler> logger,
    IMarkdownChunker markdownChunker,
    IDocumentMarkdownConverter markdownConverter,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider) : BackgroundJobHandler<DocumentVersionCreated>
{
    protected override async Task Handle(
        Guid id,
        DocumentVersionCreated data,
        CancellationToken cancellationToken = default)
    {
        // Do not filter by !IsDeleted so uploaded blobs are always validated, purged if invalid,
        // or indexed cleanly even if soft-delete is toggled before the job executed.
        var versionInfo = await documentVersionRepository.Get(
            v => v.ExternalId == data.Id,
            ignoreQueryFilters: true,
            cancellationToken);
        if (versionInfo is null)
        {
            logger.LogWarning("DocumentVersion {VersionId} not found.", data.Id);
            return;
        }

        var file = new FileDto(versionInfo.FileId, versionInfo.FileType);

        // Validate & download file bytes (Slow I/O - no DB connection open)
        byte[]? fileBytes = await fileStorageService.ValidateAndDownloadDocument(
            file,
            versionInfo.ContentHash,
            cancellationToken);

        if (fileBytes is null)
        {
            logger.LogWarning("DocumentVersion {VersionId} failed validation. Deleting blob and soft-deleting.", data.Id);
            await fileStorageService.DeleteDocument(file, cancellationToken);
            await SoftDeleteVersion(data.Id, cancellationToken);
            return; // Return so the job is marked complete and not retried
        }

        // Convert to Markdown & chunk (CPU / Ollama Vision - no DB connection open)
        string markdown = await markdownConverter.ConvertToMarkdown(
            fileBytes,
            versionInfo.FileType,
            cancellationToken);

        IReadOnlyList<string> chunks = markdownChunker.Chunk(markdown);

        if (chunks.Count == 0)
        {
            logger.LogWarning("DocumentVersion {VersionId} produced no extractable chunks. Deleting blob and soft-deleting.", data.Id);
            await fileStorageService.DeleteDocument(file, cancellationToken);
            await SoftDeleteVersion(data.Id, cancellationToken);
            return; // Prevents empty/unreadable files from remaining permanently stuck in 423 Locked
        }

        // Generate vector embeddings (Slow I/O - no DB connection open)
        IReadOnlyList<float[]> embeddings = await embeddingService.GenerateEmbeddings(chunks, cancellationToken);

        if (embeddings.Count != chunks.Count)
        {
            throw new InvalidOperationException(
                $"Embedding count mismatch for DocumentVersion {data.Id}: expected {chunks.Count}, got {embeddings.Count}.");
        }

        // Short-lived DB write: fetch tracked entity, attach chunks, and save
        var version = await documentVersionRepository.Find(
            v => v.ExternalId == data.Id,
            forUpdate: true,
            ignoreQueryFilters: true,
            cancellationToken: cancellationToken);

        if (version is null) { return; }

        for (uint i = 0; i < chunks.Count; i++)
        {
            version.AddChunk(
                content: chunks[(int)i],
                index: i,
                vector: embeddings[(int)i]);
        }

        version.UpdatedAt = timeProvider.GetUtcNow();
        await unitOfWork.SaveChanges(cancellationToken);
    }

    private async Task SoftDeleteVersion(
        Guid externalId,
        CancellationToken cancellationToken)
    {
        var version = await documentVersionRepository.Find(
            v => v.ExternalId == externalId,
            forUpdate: true,
            ignoreQueryFilters: true,
            cancellationToken: cancellationToken);

        if (version is null || version.IsDeleted) { return; }

        version.IsDeleted = true;
        version.UpdatedAt = timeProvider.GetUtcNow();

        await unitOfWork.SaveChanges(cancellationToken);
    }
}
