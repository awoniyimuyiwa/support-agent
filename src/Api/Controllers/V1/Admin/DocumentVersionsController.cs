using Api.Attributes;
using Api.Contracts.Models.V1;
using Api.Extensions;
using Api.Filters;
using Api.Options;
using Application.Contracts;
using Asp.Versioning;
using Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;

namespace Api.Controllers.V1.Admin;

[ApiController]
[ApiVersion("1.0")]
[Authorize(Roles = Domain.Shared.Constants.AdminRoleName)]
[Route("v{version:apiVersion}/admin/document-versions")]
public class DocumentVersionsController(
    IDataProtector dataProtector,
    IDocumentVersionRepository versionRepository,
    IDocumentRepository documentRepository,
    IDocumentService documentService,
    IOptions<FileStorageOptions> fileStorageOptions,
    IFileStorageService fileStorageService,
    TimeProvider timeProvider) : ControllerBase
{
    readonly FileStorageOptions _fileStorageOptions = fileStorageOptions.Value;

    /// <summary>
    /// Generates a collection of pre-signed cloud storage upload destinations for a batch of new files.
    /// </summary>
    /// <remarks>
    /// This endpoint validates requested MIME types and generates cryptographically signed destination URLs.
    /// 
    /// Clients should validate that individual file sizes do not exceed 
    /// the configured maximum threshold (default is 4MB) before initiating the upload sequence.
    /// 
    /// Files uploaded via these URLs are asynchronously validated by a background worker. 
    /// Any files exceeding the size limit or violating structural magic-byte signatures will be automatically deleted.
    /// </remarks>
    /// <param name="input">The payload containing the list of item identifiers and intended MIME types to authorize.</param>
    /// <response code="200">Returned when the batch allocation is successful, yielding a dictionary mapped to the user's ItemIds.</response>
    /// <response code="400">Returned when validation constraints fail, such as duplicate IDs or unsupported file formats.</response>
    /// <response code="401">Returned when the user is not authenticated.</response>
    /// <response code="403">Returned when the user is not authorized to access this resource.</response>
    [CreatesUploadUrl]
    [HttpPost("upload-urls")]
    [Idempotent]
    [ProducesResponseType(typeof(UploadUrlsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UploadUrlsResponse>> CreateUploadUrls(CreateUploadUrlRequest input)
    {
        if (input.Items.Count == 0)
        {
            return Ok(new UploadUrlsResponse(ReadOnlyDictionary<Guid, UploadUrlsResponseItem>.Empty));
        }

        var dtos = input.Items
            .Select(item => new FileDto(Guid.NewGuid(), item.FileType))
            .ToList();

        // Generate the signed URLs using the internal File IDs
        var dtoIdUrlMap = fileStorageService.GenerateUploadUrls(
            dtos,
            _fileStorageOptions.DocumentsContainerName);

        // Link client's ItemId to url
        var itemIdUrlMap = input.Items.Zip(dtos, (item, dto) => new { item.ItemId, dto })
            .ToDictionary(
                x => x.ItemId,
                x => new UploadUrlsResponseItem(x.dto.Id, dtoIdUrlMap[x.dto.Id]));

        return Ok(new UploadUrlsResponse(itemIdUrlMap));
    }

    /// <summary>
    /// Creates a batch of new document versions
    /// </summary>
    /// <param name="input">Batch of new document versions</param>
    /// <response code="201">When there are no errors</response>
    /// <response code="400">When there are validation errors</response>
    /// <response code="401">When user is not authenticated.</response>
    /// <response code="403">When the user is not authorized to access this resource.</response>
    [HttpPost]
    [Idempotent]
    [ProducesResponseType(typeof(CreateDocumentVersionResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<CreateDocumentVersionResponse>> Create(
        [FromBody] CreateDocumentVersionRequest input)
    {
        var documentIds = input.Items
            .Select(i => i.DocumentId)
            .Distinct()
            .ToList();
        var documentIdMap = await documentRepository.MapIds(
            documentIds,
            ignoreQueryFilters: false,
            HttpContext.RequestAborted);

        await Validate(
            input.Items,
            documentIdMap);
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var items = await documentService.CreateVersions(
            [.. input.Items.Select(i => i.ToDto(documentIdMap))],
            HttpContext.RequestAborted);

        return StatusCode(    
            StatusCodes.Status201Created,    
            new CreateDocumentVersionResponse([.. items.Select(i => i.Model)]));
    }

    /// <summary>
    /// Generates a pre-signed, read-only cloud storage download URL for a specific document version.
    /// </summary>
    /// <remarks>
    /// The generated URL grants temporary read access to the underlying file in cloud storage.
    /// Set <paramref name="inline"/> to <c>true</c> to instruct browsers to preview supported file types (such as PDFs) inline rather than prompting a download.
    /// </remarks>
    /// <param name="id">The unique identifier of the document version.</param>
    /// <param name="inline">Whether the browser should attempt to display the file inline instead of downloading it as an attachment.</param>
    /// <response code="200">Returned when the download URL is successfully generated.</response>
    /// <response code="401">Returned when the user is not authenticated.</response>
    /// <response code="403">Returned when the user is not authorized to access this resource.</response>
    /// <response code="404">Returned when no active document version exists with the specified identifier.</response>
    /// <response code="423">Returned when the document version is still being validated.</response>
    [HttpGet("{id:guid}/download-url")]
    [ProducesResponseType(typeof(DownloadUrlResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status423Locked)]
    public async Task<ActionResult<DownloadUrlResponse>> GetDownloadUrl(
        Guid id,
        [FromQuery] bool inline = false)
    {
        var version = await versionRepository.Find(
            dv => dv.ExternalId == id,
            includes: [nameof(DocumentVersion.Document)],
            cancellationToken: HttpContext.RequestAborted);
        if (version is null || version.IsDeleted)
        {
            return NotFound();
        }

        // Check if background validation and ingestion have completed without loading heavy Vector arrays
        var isProcessed = await versionRepository.HasChunks(
            version.Id,
            HttpContext.RequestAborted);
        if (!isProcessed)
        {
            return Problem(
                title: "File Validation in Progress",
                detail: "This file is still being verified and will be ready shortly.",
                statusCode: StatusCodes.Status423Locked);
        }

        string? friendlyFileName = null;
        if (!string.IsNullOrWhiteSpace(version.Document?.Name))
        {
            var sanitizedTitle = string.Concat(
                version.Document.Name.Split(Path.GetInvalidFileNameChars())).Trim();

            if (!string.IsNullOrWhiteSpace(sanitizedTitle))
            {
                friendlyFileName = $"{sanitizedTitle} - {version.CreatedAt:yyyy-MM-dd}";
            }
        }

        var url = fileStorageService.GenerateDownloadUrl(
            new FileDto(version.FileId, version.FileType),
            _fileStorageOptions.DocumentsContainerName,
            friendlyFileName,   
            inline);

        return Ok(new DownloadUrlResponse(url));
    }

    /// <summary>
    /// Streams document version deltas using cursor-based pagination.
    /// </summary>
    /// <param name="next">The opaque encrypted cursor token from the previous response. Pass null for the first page.</param>
    /// <param name="pageSize">The number of records per page chunk slice.</param>
    /// <response code="200">When there are no errors</response>
    [HttpGet("stream-deltas")]
    [ProducesResponseType(typeof(DeltaResponse<DocumentVersionSyncItem>), StatusCodes.Status200OK)]
    public async Task<ActionResult<DeltaResponse<DocumentVersionSyncItem>>> StreamDeltas(
        [FromQuery][MaxLength(Domain.Shared.Constants.StringMaxLength)] string? next,
        [FromQuery] int pageSize = Domain.Shared.Constants.MaxPageSize)
    {
        var cursor = next.ToDeltaCursor<DocumentVersionSyncItem>(dataProtector);

        if (!string.IsNullOrWhiteSpace(next) && cursor is null)
        {
            ModelState.AddModelError(nameof(next), Contracts.Constants.InvalidErrorMessage);
            return ValidationProblem();
        }
        
        var until = timeProvider.GetUtcNow();

        var cursorList = await versionRepository.StreamDeltas(
            cursor,
            until,
            pageSize,
            HttpContext.RequestAborted);

        return base.Ok(new DeltaResponse<DocumentVersionSyncItem>(
            [.. cursorList.Items.Select(dv => dv.Model)],
            cursorList.Next,
            until));
    }

    /// <summary>
    /// Synchronizes an offline batch of document versions with the server.
    /// </summary>
    /// <param name="input">Batch of offline modifications. No existing verions will not be procssed</param>
    /// <response code="200">When there are no errors (there could still be conflicts to resolve)</response>
    /// <response code="401">When user is not authenticated.</response>
    /// <response code="409">When there are conflicts during synchronization.</response>
    [HttpPost("sync")]
    [Idempotent]
    [ProducesResponseType(typeof(SyncResponse<DocumentVersionSyncItem>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SyncResponse<DocumentVersionSyncItem>>> Sync(
        [FromBody] DocumentVersionSyncRequest input)
    {
        var conflicts = await documentService.SyncVersions(
            input.Dto,
            HttpContext.RequestAborted);

        return base.Ok(new SyncResponse<DocumentVersionSyncItem>([.. conflicts.Select(dv => dv.Model)]));
    }

    private async Task Validate(
        List<CreateDocumentVersionRequestItem> items,
        IReadOnlyDictionary<Guid, long> documentIdMap)
    {
        var contentHashes = items
            .Select(i => i.ContentHash)
            .Distinct()
            .ToList();
        var existingContentHashes = await versionRepository.GetExistingContentHashes(
            contentHashes,
            HttpContext.RequestAborted);

        var fileIds = items.Select(i => i.FileId)
            .Distinct()
            .ToList();
        var existingFileIds = await versionRepository.GetExistingFileIds(
            fileIds,
            HttpContext.RequestAborted);

        for (int i = 0; i < items.Count; i++)
        {
            var item = items.ElementAt(i);
            if (!documentIdMap.ContainsKey(item.DocumentId))
            {
                var key = $"{nameof(CreateDocumentVersionRequest.Items)}[{i}].{nameof(CreateDocumentVersionRequestItem.DocumentId)}";
                ModelState.AddModelError(key, Contracts.Constants.InvalidErrorMessage);
            }

            if (existingContentHashes.Contains(item.ContentHash))
            {
                var key = $"{nameof(CreateDocumentVersionRequest.Items)}[{i}].{nameof(CreateDocumentVersionRequestItem.ContentHash)}";
                ModelState.AddModelError(key, Contracts.Constants.AlreadyExistsErrorMessage);
            }

            if (existingFileIds.Contains(item.FileId))
            {
                var key = $"{nameof(CreateDocumentVersionRequest.Items)}[{i}].{nameof(CreateDocumentVersionRequestItem.FileId)}";
                ModelState.AddModelError(key, Contracts.Constants.AlreadyExistsErrorMessage);
            }
        }
    }
}

