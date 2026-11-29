namespace Api.Options;

using System.ComponentModel.DataAnnotations;

public class FileStorageOptions
{
    public const string SectionName = "FileStorageOptions";

    [Required(AllowEmptyStrings = false, ErrorMessage = "'DocumentsContainerName' must be specified and cannot be empty.")]
    public string DocumentsContainerName { get; set; } = string.Empty;

    /// <summary>
    /// Time-to-live for download SAS URLs in minutes
    /// </summary>
    [Range(1, 60, ErrorMessage = "'DownloadUrlTTLMinutes' must be a positive integer between 1 and 60.")]
    public int DownloadUrlTTLMinutes { get; set; }

    /// <summary>
    /// Maximum allowed file upload size.
    /// </summary>
    [Range(1, 100, ErrorMessage = "'MaxFileSizeMB' must be a positive integer between 1 and 100 megabytes.")]
    public int MaxFileSizeMB { get; set; }

    /// <summary>
    /// Time-to-live for upload SAS URLs in minutes.
    /// </summary>
    [Range(1, 15, ErrorMessage = "'UploadUrlTTLMinutes' must be a positive integer between 1 and 15.")]
    public int UploadUrlTTLMinutes { get; set; }
}

