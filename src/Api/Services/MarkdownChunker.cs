using Application.Contracts;
using Microsoft.ML.Tokenizers;
using System.Text;
using System.Text.RegularExpressions;

namespace Api.Services;

/// <summary>
/// Splits Markdown documents into token-bounded, context-aware chunks optimized for vector embeddings.
/// Preserves hierarchical section breadcrumbs (<c>[Section: H1 &gt; H2]</c>), keeps tables atomic where possible,
/// and repeats table headers when oversized tables span multiple chunks.
/// </summary>
/// <remarks>
/// <c>Microsoft.SemanticKernel.Text</c> (<c>TextChunker</c>) was intentionally omitted because it does not
/// inject parent heading breadcrumbs into chunks or repeat Markdown table headers when large tables are split,
/// and avoiding it prevents unnecessary Semantic Kernel dependencies alongside <c>Microsoft.Extensions.AI</c>.
/// </remarks>
public partial class MarkdownChunker : IMarkdownChunker
{
    /// <summary>
    /// Thread-safe, offline Byte-Pair Encoding tokenizer (<c>o200k_base</c> via <c>gpt-4o</c>) used as a fast
    /// token-count approximation for open-source Ollama models (<c>llama3.2</c>, <c>nomic-embed-text</c>),
    /// which are not natively registered in <c>Microsoft.ML.Tokenizers</c>.
    /// </summary>
    private static readonly Tokenizer Tokenizer = TiktokenTokenizer.CreateForModel("gpt-4o");

    [GeneratedRegex(@"(?<=[.!?])\s+|\n+", RegexOptions.Compiled)]
    private static partial Regex SentenceBoundaryRegex();

    public IReadOnlyList<string> Chunk(
        string markdown, 
        int maxTokens = 450, 
        int maxOverlapTokens = 50)
    {
        if (string.IsNullOrWhiteSpace(markdown)) { return []; }

        var blocks = ParseIntoLogicalBlocks(markdown);
        var chunks = new List<string>();

        var currentHeaderStack = new SortedDictionary<int, string>();
        var currentBuffer = new StringBuilder();
        int currentTokensCount = 0;

        string GetContextPrefix()
        {
            if (currentHeaderStack.Count == 0) { return string.Empty; }
            return $"[Section: {string.Join(" > ", currentHeaderStack.Values)}]\n\n";
        }

        void FlushBuffer()
        {
            string body = currentBuffer.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(body))
            {
                chunks.Add($"{GetContextPrefix()}{body}".Trim());
            }
            currentBuffer.Clear();
            currentTokensCount = 0;
        }

        foreach (var block in blocks)
        {
            if (block.IsHeader)
            {
                FlushBuffer();

                // Update breadcrumb hierarchy (e.g., new H2 clears existing H3/H4)
                currentHeaderStack[block.HeaderLevel] = block.HeaderText;
                foreach (var key in currentHeaderStack.Keys.Where(k => k > block.HeaderLevel).ToList())
                {
                    currentHeaderStack.Remove(key);
                }
                continue;
            }

            string prefix = GetContextPrefix();
            int prefixTokensCount = CountTokens(prefix);
            int availableBudget = Math.Max(100, maxTokens - prefixTokensCount);
            int blockTokensCount = CountTokens(block.Content);

            // Case 1: Block fits in the current chunk
            if (currentTokensCount + blockTokensCount <= availableBudget)
            {
                if (currentBuffer.Length > 0) { currentBuffer.AppendLine("\n"); }
                currentBuffer.Append(block.Content);
                currentTokensCount += blockTokensCount;
                continue;
            }

            // Case 2: Flush current buffer first, then check if block fits on its own
            FlushBuffer();

            if (blockTokensCount <= availableBudget)
            {
                currentBuffer.Append(block.Content);
                currentTokensCount = blockTokensCount;
                continue;
            }

            // Case 3: Oversized Table -> split by rows while repeating table header
            if (block.IsTable)
            {
                foreach (var tableChunk in SplitOversizedTable(block.Content, availableBudget))
                {
                    chunks.Add($"{prefix}{tableChunk}".Trim());
                }
                continue;
            }

            // Case 4: Oversized Paragraph -> split by sentences with token overlap
            foreach (var textChunk in SplitOversizedText(block.Content, availableBudget, maxOverlapTokens))
            {
                chunks.Add($"{prefix}{textChunk}".Trim());
            }
        }

        FlushBuffer();
        return chunks;
    }

    private static List<LogicalBlock> ParseIntoLogicalBlocks(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var blocks = new List<LogicalBlock>();
        var paragraphBuffer = new List<string>();
        var tableBuffer = new List<string>();

        void FlushParagraph()
        {
            if (paragraphBuffer.Count == 0) { return; }
            blocks.Add(new LogicalBlock(
                string.Join("\n", paragraphBuffer).Trim(),
                IsHeader: false, 
                HeaderLevel: 0, 
                HeaderText: string.Empty, 
                IsTable: false));
            paragraphBuffer.Clear();
        }

        void FlushTable()
        {
            if (tableBuffer.Count == 0) { return; }
            blocks.Add(new LogicalBlock(
                string.Join("\n", tableBuffer).Trim(),
                IsHeader: false, 
                HeaderLevel: 0, 
                HeaderText: string.Empty, 
                IsTable: true));
            tableBuffer.Clear();
        }

        foreach (string rawLine in lines)
        {
            string line = rawLine.TrimEnd();

            // Detect Markdown table line
            if (line.TrimStart().StartsWith('|'))
            {
                FlushParagraph();
                tableBuffer.Add(line);
                continue;
            }

            FlushTable();

            // Detect Markdown Header (#, ##, ###, ####)
            if (line.StartsWith('#'))
            {
                int level = line.TakeWhile(c => c == '#').Count();
                if (level is >= 1 and <= 6 && line.Length > level && line[level] == ' ')
                {
                    FlushParagraph();
                    string headerText = line[(level + 1)..].Trim();
                    blocks.Add(new LogicalBlock(
                        line, 
                        IsHeader: true, 
                        level, 
                        headerText, 
                        IsTable: false));
                    continue;
                }
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
            }
            else
            {
                paragraphBuffer.Add(line);
            }
        }

        FlushParagraph();
        FlushTable();
        return blocks;
    }

    private static IEnumerable<string> SplitOversizedTable(string tableMarkdown, int maxTokens)
    {
        var rows = tableMarkdown.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (rows.Length <= 2)
        {
            yield return tableMarkdown;
            yield break;
        }

        string header = $"{rows[0]}\n{rows[1]}";
        int headerTokensCount = CountTokens(header);
        var currentRows = new List<string> { header };
        int currentTokensCount = headerTokensCount;

        for (int i = 2; i < rows.Length; i++)
        {
            int rowTokensCount = CountTokens(rows[i]);
            if (currentTokensCount + rowTokensCount > maxTokens && currentRows.Count > 1)
            {
                yield return string.Join("\n", currentRows);
                currentRows = [header];
                currentTokensCount = headerTokensCount;
            }

            currentRows.Add(rows[i]);
            currentTokensCount += rowTokensCount;
        }

        if (currentRows.Count > 1)
        {
            yield return string.Join("\n", currentRows);
        }
    }

    private static IEnumerable<string> SplitOversizedText(
        string text,
        int maxTokens,
        int maxOverlapTokens)
    {
        // Preserve original sentence punctuation (. ! ?) while splitting
        var sentences = SentenceBoundaryRegex().Split(text.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        var current = new List<string>();
        int currentTokensCount = 0;

        foreach (var sentence in sentences)
        {
            int sentenceTokensCount = CountTokens(sentence);

            // Guard against a single run-on sentence without punctuation exceeding maxTokens
            if (sentenceTokensCount > maxTokens)
            {
                if (current.Count > 0)
                {
                    yield return string.Join(" ", current);
                    current.Clear();
                    currentTokensCount = 0;
                }

                foreach (var wordChunk in SplitByWords(sentence, maxTokens))
                {
                    yield return wordChunk;
                }
                continue;
            }

            if (currentTokensCount + sentenceTokensCount > maxTokens && current.Count > 0)
            {
                yield return string.Join(" ", current);

                // Retain trailing sentences up to maxOverlapTokens
                var overlap = new List<string>();
                int overlapTokensCount = 0;
                for (int i = current.Count - 1; i >= 0; i--)
                {
                    int indexTokensCount = CountTokens(current[i]);
                    if (overlapTokensCount + indexTokensCount > maxOverlapTokens) { break; }
                    overlap.Insert(0, current[i]);
                    overlapTokensCount += indexTokensCount;
                }

                current = overlap;
                currentTokensCount = overlapTokensCount;
            }

            current.Add(sentence);
            currentTokensCount += sentenceTokensCount;
        }

        if (current.Count > 0)
        {
            yield return string.Join(" ", current);
        }
    }

    private static IEnumerable<string> SplitByWords(string text, int maxTokens)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var buffer = new List<string>();
        int tokensCount = 0;

        foreach (var word in words)
        {
            int wordTokensCount = CountTokens(word);
            if (tokensCount + wordTokensCount > maxTokens && buffer.Count > 0)
            {
                yield return string.Join(" ", buffer);
                buffer.Clear();
                tokensCount = 0;
            }
            buffer.Add(word);
            tokensCount += wordTokensCount;
        }

        if (buffer.Count > 0)
        {
            yield return string.Join(" ", buffer);
        }
    }

    private static int CountTokens(string text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : Tokenizer.CountTokens(text);

    private record LogicalBlock(
        string Content,
        bool IsHeader,
        int HeaderLevel,
        string HeaderText,
        bool IsTable);

}
