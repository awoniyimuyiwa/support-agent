namespace Application.Contracts;

public interface IImageDescriber
{
    /// <summary>
    /// Gets a value indicating whether vision-based image description is configured and available.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Generates a concise, text-based description of an image's visual content, embedded text,
    /// labels, and UI elements using a configured vision model for downstream search indexing.
    /// </summary>
    /// <param name="imageBytes">The raw binary data of the image to analyze.</param>
    /// <param name="mediaType">The MIME media type of the image (e.g., <c>image/png</c> or <c>image/jpeg</c>).</param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// A textual description of the image if vision processing is enabled and succeeds;
    /// otherwise, <see langword="null"/>.
    /// </returns>
    Task<string?> Describe(
        byte[] imageBytes,
        string mediaType,
        CancellationToken cancellationToken = default);
}