using Api.Options;
using Application.Contracts;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;
using System.Collections.ObjectModel;
using System.Net.Mime;
using System.Security.Cryptography;

namespace Api.Services;

public class FileStorageService(
    BlobServiceClient blobServiceClient,
    IOptions<FileStorageOptions> fileStorageOptions,
    TimeProvider timeProvider) : IFileStorageService
{
    readonly static FileExtensionContentTypeProvider _contentTypeProvider = new();
    readonly FileStorageOptions _fileStorageOptions = fileStorageOptions.Value;

    public Task DeleteDocument(
        FileDto file,
        CancellationToken cancellationToken = default) =>
        Delete(file, _fileStorageOptions.DocumentsContainerName, cancellationToken);

    public async Task Delete(
        FileDto file,
        string containerName,
        CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(containerName);
        var blobClient = containerClient.GetBlobClient(GetBlobName(file));

        await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken);
    }

    public string GenerateDownloadUrl(
         FileDto file,
         string containerName,
         string? downloadFileName = null,
         bool inline = false)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(containerName);
        var extension = GetExtensionFromMime(file.Type);
        var blobName = $"{file.Id}{extension}";
        var blobClient = containerClient.GetBlobClient(blobName);

        var sasBuilder = new BlobSasBuilder
        {
            BlobContainerName = containerName,
            BlobName = blobClient.Name,
            ContentType = file.Type,
            ExpiresOn = timeProvider.GetUtcNow().AddMinutes(_fileStorageOptions.DownloadUrlTTLMinutes),
            Resource = "b",            
        };

        if (!string.IsNullOrWhiteSpace(downloadFileName))
        {
            var safeFileName = Path.HasExtension(downloadFileName)
                ? downloadFileName
                : $"{downloadFileName}{extension}";

            var dispositionType = inline ? "inline" : "attachment";
            var asciiFallback = safeFileName.Replace("\"", "\\\"");
            var encodedFileName = Uri.EscapeDataString(safeFileName);

            sasBuilder.ContentDisposition =
                $"{dispositionType}; filename=\"{asciiFallback}\"; filename*=UTF-8''{encodedFileName}";
        }

        sasBuilder.SetPermissions(BlobSasPermissions.Read);

        return blobClient.GenerateSasUri(sasBuilder).ToString();
    }

    public IReadOnlyDictionary<Guid, string> GenerateUploadUrls(
        IReadOnlyCollection<FileDto> files,
        string containerName)
    {
        if (files.Count == 0) { return ReadOnlyDictionary<Guid, string>.Empty; }

        var containerClient = blobServiceClient.GetBlobContainerClient(containerName);
        var urlMap = new Dictionary<Guid, string>(files.Count);
        var expiresOn = timeProvider.GetUtcNow().AddMinutes(_fileStorageOptions.UploadUrlTTLMinutes);

        foreach (var file in files)
        {
            var blobName = $"{file.Id}{GetExtensionFromMime(file.Type)}";
            var blobClient = containerClient.GetBlobClient(blobName);

            var sasBuilder = new BlobSasBuilder
            {
                BlobContainerName = containerName,
                BlobName = blobClient.Name,
                Resource = "b",
                ExpiresOn = expiresOn,

                // Forces Azure to reject the upload unless the client 
                // provides this exact content-type header during the HTTP PUT request.
                ContentType = file.Type
            };
            sasBuilder.SetPermissions(BlobSasPermissions.Write | BlobSasPermissions.Create);

            Uri sasUri = blobClient.GenerateSasUri(sasBuilder); 
            urlMap.Add(file.Id, sasUri.ToString());
        }

        return urlMap;
    }

    public async Task<byte[]?> ValidateAndDownloadDocument(
        FileDto file,
        string expectedContentHash,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(expectedContentHash) ||
            !Contracts.Constants.AllowedFileTypes.Contains(file.Type, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var containerClient = blobServiceClient.GetBlobContainerClient(_fileStorageOptions.DocumentsContainerName);
        var blobClient = containerClient.GetBlobClient(GetBlobName(file));

        if (!await blobClient.ExistsAsync(cancellationToken))
        {
            return null;
        }

        BlobProperties properties = await blobClient.GetPropertiesAsync(cancellationToken: cancellationToken);
        var maxBytesAllowed = (long)_fileStorageOptions.MaxFileSizeMB * 1024 * 1024;

        if (properties.ContentLength > maxBytesAllowed)
        {
            return null;
        }

        using var memoryStream = new MemoryStream((int)properties.ContentLength);
        await blobClient.DownloadToAsync(memoryStream, cancellationToken);

        byte[] fileBytes = memoryStream.ToArray();

        if (fileBytes.Length < 5 || !IsValidFileContent(fileBytes, Math.Min(16, fileBytes.Length), file.Type))
        {
            return null;
        }

        var hashBytes = SHA256.HashData(fileBytes);
        var actualContentHash = Convert.ToHexStringLower(hashBytes);

        if (!string.Equals(actualContentHash, expectedContentHash.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return fileBytes;
    }

    private static string GetBlobName(FileDto file) =>
        $"{file.Id}{GetExtensionFromMime(file.Type)}";

    private static bool IsValidFileContent(
        byte[] buffer, 
        int bytesRead, 
        string fileType)
    {
        if (buffer is null 
            || bytesRead < 5
            || string.IsNullOrWhiteSpace(fileType))
        {
            return false; 
        }

        fileType = fileType.Trim();

        // Validate PDF magic numbers (%PDF-)
        if (string.Equals(fileType, MediaTypeNames.Application.Pdf, StringComparison.OrdinalIgnoreCase))
        {
            return buffer[..5] is [0x25, 0x50, 0x44, 0x46, 0x2D];
        }

        // Validate DOCX magic numbers (PK..)
        if (string.Equals(
            fileType,
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document", 
            StringComparison.OrdinalIgnoreCase))
        {
            return buffer[..4] is [0x50, 0x4B, 0x03, 0x04];
        }

        return false;
    }

    private static string GetExtensionFromMime(string type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return string.Empty;
        }

        return _contentTypeProvider.Mappings
            .FirstOrDefault(kvp => string.Equals(kvp.Value, type.Trim(), StringComparison.OrdinalIgnoreCase))
            .Key ?? string.Empty;
    }
}