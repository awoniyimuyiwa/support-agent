using System.Text;
using Application.Contracts;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using Blip = DocumentFormat.OpenXml.Drawing.Blip;

namespace Api.Services;

public class DocumentMarkdownConverter(IImageDescriber imageDescriber) : IDocumentMarkdownConverter
{
    private const int MinImageDimensionPx = 150;

    public async Task<string> ConvertToMarkdown(
        byte[] fileBytes,
        string fileType,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return fileType.Trim().TrimStart('.').ToLowerInvariant() switch
        {
            "docx" => await ConvertDocxToMarkdown(fileBytes, cancellationToken),
            "pdf" => await ConvertPdfToMarkdown(fileBytes, cancellationToken),
            _ => throw new NotSupportedException($"Unsupported file type: {fileType}")
        };
    }

    private async Task<string> ConvertDocxToMarkdown(
        byte[] fileBytes, 
        CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(fileBytes);
        using var doc = WordprocessingDocument.Open(stream, isEditable: false);
        var mainPart = doc.MainDocumentPart;
        var body = mainPart?.Document?.Body;
        if (body is null) { return string.Empty; }

        var sb = new StringBuilder();

        foreach (OpenXmlElement element in body.ChildElements)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (element is Paragraph paragraph)
            {
                await AppendDocxParagraph(
                    sb, 
                    mainPart!, 
                    paragraph, 
                    cancellationToken);
            }
            else if (element is Table table)
            {
                AppendDocxTable(sb, table);
            }
        }

        return sb.ToString().Trim();
    }

    private async Task<string> ConvertPdfToMarkdown(
        byte[] fileBytes,
        CancellationToken cancellationToken)
    {
        using var document = PdfDocument.Open(fileBytes);
        var stringBuilder = new StringBuilder();

        foreach (Page page in document.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Extract and describe meaningful images on the page via moondream
            if (imageDescriber.IsEnabled)
            {
                foreach (IPdfImage pdfImage in page.GetImages())
                {
                    if (pdfImage.WidthInSamples < MinImageDimensionPx
                        || pdfImage.HeightInSamples < MinImageDimensionPx)
                    {
                        continue; // Skip tiny icons/bullets/logos
                    }

                    byte[]? imageBytes = null;
                    string mediaType = "image/png";

                    if (pdfImage.TryGetPng(out var extractedPng))
                    {
                        imageBytes = extractedPng;
                    }
                    else if (pdfImage.ImageDictionary.TryGet(UglyToad.PdfPig.Tokens.NameToken.Filter, out var filter)
                             && filter.ToString()!.Contains("DCTDecode", StringComparison.OrdinalIgnoreCase)
                             && pdfImage.TryGetBytesAsMemory(out var rawJpegBytes))
                    {
                        // DCTDecode in PDF specification guarantees valid JPEG-encoded bytes
                        imageBytes = rawJpegBytes.ToArray();
                        mediaType = "image/jpeg";
                    }

                    if (imageBytes is { Length: > 0 })
                    {
                        string? description = await imageDescriber.Describe(
                            imageBytes,
                            mediaType,
                            cancellationToken);

                        if (!string.IsNullOrWhiteSpace(description))
                        {
                            stringBuilder.AppendLine($"\n![Page {page.Number} Image: {EscapeMarkdown(description)}]\n");
                        }
                    }
                }
            }

            // Layout-aware block & table extraction
            var words = NearestNeighbourWordExtractor.Instance.GetWords(page.Letters);
            var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
            var orderedBlocks = UnsupervisedReadingOrderDetector.Instance.Get(blocks);

            foreach (var block in orderedBlocks)
            {
                var lines = block.TextLines;
                bool looksLikeTable = lines.Count >= 2 && lines.Count(HasColumnGaps) >= 2;

                if (looksLikeTable)
                {
                    AppendPdfTableBlock(stringBuilder, lines);
                }
                else
                {
                    double avgFontSize = block.TextLines
                        .SelectMany(l => l.Words)
                        .SelectMany(w => w.Letters)
                        .Select(l => l.PointSize)
                        .DefaultIfEmpty(11)
                        .Average();

                    string blockText = string.Join(" ", lines.Select(l => l.Text.Trim()));
                    if (string.IsNullOrWhiteSpace(blockText)) { continue; }

                    if (avgFontSize >= 18) { stringBuilder.AppendLine($"# {blockText}\n"); }
                    else if (avgFontSize >= 14) { stringBuilder.AppendLine($"## {blockText}\n"); }
                    else { stringBuilder.AppendLine($"{blockText}\n"); }
                }
            }
        }

        return stringBuilder.ToString().Trim();
    }

    private async Task AppendDocxParagraph(
        StringBuilder stringBuilder,
        MainDocumentPart mainPart,
        Paragraph paragraph,
        CancellationToken cancellationToken)
    {
        foreach (var drawing in paragraph.Descendants<Drawing>())
        {
            var docProps = drawing.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.DocProperties>().FirstOrDefault();
            string? altText = docProps?.Description?.Value ?? docProps?.Title?.Value;

            // Check image dimensions in EMUs (1 pixel ≈ 9525 EMUs at 96 DPI)
            var extent = drawing.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>().FirstOrDefault();
            long widthPx = (extent?.Cx?.Value ?? 0) / 9525;
            long heightPx = (extent?.Cy?.Value ?? 0) / 9525;

            string? visionDescription = null;
            var blip = drawing.Descendants<Blip>().FirstOrDefault();
            string? relationshipId = blip?.Embed?.Value;

            if (imageDescriber.IsEnabled 
                && !string.IsNullOrWhiteSpace(relationshipId) 
                && widthPx >= MinImageDimensionPx 
                && heightPx >= MinImageDimensionPx
                && mainPart.TryGetPartById(relationshipId, out var part)
                && part is ImagePart imagePart)
            {
                using var imgStream = imagePart.GetStream();
                using var ms = new MemoryStream();
                await imgStream.CopyToAsync(ms, cancellationToken);

                visionDescription = await imageDescriber.Describe(
                    ms.ToArray(),
                    imagePart.ContentType,
                    cancellationToken);
            }

            string? combined = string.Join(" — ", new[] { altText?.Trim(), visionDescription }
                .Where(s => !string.IsNullOrWhiteSpace(s)));

            if (!string.IsNullOrWhiteSpace(combined))
            {
                stringBuilder.AppendLine($"\n![Image: {EscapeMarkdown(combined)}]\n");
            }
        }

        string text = paragraph.InnerText.Trim();
        if (string.IsNullOrWhiteSpace(text)) { return; }

        string? styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
        string prefix = styleId switch
        {
            "Heading1" or "Title" => "# ",
            "Heading2" or "Subtitle" => "## ",
            "Heading3" => "### ",
            "Heading4" => "#### ",
            _ when paragraph.ParagraphProperties?.NumberingProperties is not null => "- ",
            _ => string.Empty
        };

        stringBuilder.AppendLine($"{prefix}{text}\n");
    }

    private static void AppendDocxTable(StringBuilder stringBuilder, Table table)
    {
        var rows = table.Elements<TableRow>().ToList();
        if (rows.Count == 0) { return; }

        stringBuilder.AppendLine();
        bool headerEmitted = false;

        foreach (var tableRow in rows)
        {
            var cells = tableRow.Elements<TableCell>()
                .Select(c => EscapeTableCell(c.InnerText))
                .ToList();

            if (cells.Count == 0) { continue; }

            stringBuilder.AppendLine($"| {string.Join(" | ", cells)} |");

            // Emit Markdown separator immediately after the first non-empty row
            if (!headerEmitted)
            {
                stringBuilder.AppendLine($"| {string.Join(" | ", cells.Select(_ => "---"))} |");
                headerEmitted = true;
            }
        }
        stringBuilder.AppendLine();
    }

    private static void AppendPdfTableBlock(StringBuilder stringBuilder, IReadOnlyList<TextLine> lines)
    {
        var parsedRows = new List<List<string>>();

        foreach (var line in lines)
        {
            var cells = new List<string>();
            var currentCell = new StringBuilder();

            for (int i = 0; i < line.Words.Count; i++)
            {
                if (i > 0)
                {
                    double gap = line.Words[i].BoundingBox.Left - line.Words[i - 1].BoundingBox.Right;
                    double avgCharWidth = line.Words[i].BoundingBox.Width / Math.Max(1, line.Words[i].Text.Length);

                    if (gap > avgCharWidth * 3.0)
                    {
                        cells.Add(EscapeTableCell(currentCell.ToString()));
                        currentCell.Clear();
                    }
                    else
                    {
                        currentCell.Append(' ');
                    }
                }
                currentCell.Append(line.Words[i].Text);
            }

            if (currentCell.Length > 0)
            {
                cells.Add(EscapeTableCell(currentCell.ToString()));
            }

            if (cells.Count > 0) { parsedRows.Add(cells); }
        }

        if (parsedRows.Count == 0) { return; }

        int maxCols = parsedRows.Max(r => r.Count);
        stringBuilder.AppendLine();

        for (int r = 0; r < parsedRows.Count; r++)
        {
            var row = parsedRows[r];
            while (row.Count < maxCols) { row.Add(string.Empty); }

            stringBuilder.AppendLine($"| {string.Join(" | ", row)} |");
            if (r == 0)
            {
                stringBuilder.AppendLine($"| {string.Join(" | ", Enumerable.Repeat("---", maxCols))} |");
            }
        }
        stringBuilder.AppendLine();
    }

    private static bool HasColumnGaps(TextLine line)
    {
        if (line.Words.Count < 2) { return false; }
        for (int i = 1; i < line.Words.Count; i++)
        {
            double gap = line.Words[i].BoundingBox.Left - line.Words[i - 1].BoundingBox.Right;
            double avgCharWidth = line.Words[i].BoundingBox.Width / Math.Max(1, line.Words[i].Text.Length);
            if (gap > avgCharWidth * 3.0) { return true; }
        }
        return false;
    }

    private static string EscapeTableCell(string input) =>
        string.Join(" ", input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
              .Replace("|", "\\|");

    private static string EscapeMarkdown(string input) =>
        input.Replace("[", "\\[").Replace("]", "\\]");
}