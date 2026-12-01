namespace Application.Contracts;

public interface IFileStorageService
{
    /// <summary>
    /// Deletes a blob from the specified cloud storage container if it exists.
    /// </summary>
    /// <param name="file">The file identifier and type metadata used to locate the blob.</param>
    /// <param name="containerName">The target cloud blob storage container hosting the file.</param>
    /// <param name="cancellationToken"></param>
    Task Delete(
        FileDto file,
        string containerName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a document blob from the configured documents storage container if it exists.
    /// </summary>
    /// <param name="file">The metadata of the document file to delete.</param>
    /// <param name="cancellationToken"></param>
    Task DeleteDocument(
        FileDto file,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Generates a pre-signed, read-only SAS URL for downloading or viewing a stored file.
    /// </summary>
    /// <param name="file">The file identifier and MIME type used to locate the blob in storage.</param>
    /// <param name="containerName">The name of the blob storage container where the file resides.</param>
    /// <param name="downloadFileName">An optional friendly filename suggested to the client via the <c>Content-Disposition</c> header.</param>
    /// <param name="inline">Whether to instruct browsers to display the file inline rather than downloading it as an attachment.</param>
    /// <returns>A time-limited, read-only SAS URI string for accessing the file.</returns>
    string GenerateDownloadUrl(
         FileDto file,
         string containerName,
         string? downloadFileName = null,
         bool inline = false);

    /// <summary>
    /// Generates pre-signed upload URLs for a collection of files with built-in type restrictions.
    /// Locks down the allowed MIME type directly on the storage signature to prevent cloud-edge circumvention.
    /// </summary>
    /// <param name="files">The collection of file metadata requests containing target identifiers and MIME types.</param>
    /// <param name="containerName">The target cloud blob storage container name destination.</param>
    /// <returns>A read-only dictionary mapping each unique file identifier to its authorized upload destination string.</returns>
    IReadOnlyDictionary<Guid, string> GenerateUploadUrls(
        IReadOnlyCollection<FileDto> files,
        string containerName);

    /// <summary>
    /// Executes a post-upload security inspection on a document by verifying file size,
    /// structural magic bytes, and SHA-256 content hash, then downloads the file content.
    /// Automatically purges any blobs that fail validation.
    /// </summary>
    /// <param name="file">The metadata of the document file to validate and download.</param>
    /// <param name="expectedContentHash">The expected SHA-256 hash of the file content.</param>
    /// <param name="cancellationToken">A token to monitor for operation cancellation requests.</param>
    /// <returns>
    /// A byte array containing the document content if all size, signature, and hash checks pass;
    /// otherwise, <see langword="null"/>.
    /// </returns>
    Task<byte[]?> ValidateAndDownloadDocument(
        FileDto file,
        string expectedContentHash,
        CancellationToken cancellationToken = default);
}

public record FileDto(
    Guid Id,
    string Type){}
