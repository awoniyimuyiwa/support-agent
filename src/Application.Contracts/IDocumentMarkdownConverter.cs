namespace Application.Contracts;

public interface IDocumentMarkdownConverter
{
    /// <summary>
    /// Extracts structured text, tables, headings, and embedded image descriptions from a binary document
    /// and converts the content into GitHub-Flavored Markdown.
    /// </summary>
    /// <param name="fileBytes">The raw binary content of the document to convert.</param>
    /// <param name="fileType">The file extension or format identifier (e.g., <c>pdf</c> or <c>docx</c>).</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A structured Markdown representation of the document preserving reading order and tabular layouts.</returns>
    Task<string> ConvertToMarkdown(
        byte[] fileBytes,
        string fileType,
        CancellationToken cancellationToken = default);
}
