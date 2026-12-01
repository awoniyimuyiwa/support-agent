namespace Application.Contracts;

public interface IMarkdownChunker
{
    /// <summary>
    /// Splits a Markdown document into token-bounded, context-aware text chunks while preserving
    /// hierarchical section breadcrumbs and keeping Markdown tables intact across chunk boundaries.
    /// </summary>
    /// <remarks>
    /// The default <paramref name="maxTokens"/> of <c>450</c> targets the optimal semantic retrieval window
    /// (384–512 tokens) for <c>nomic-embed-text</c> while leaving buffer headroom below its 8,192-token limit.
    /// The default <paramref name="overlapTokens"/> of <c>50</c> (~11% of chunk size) preserves cross-boundary
    /// sentence continuity without introducing excessive duplicate text into vector search results.
    /// When migrating to another embedding model (e.g., via a shadow vector column backfill), these defaults
    /// remain safe for any model supporting at least 512 tokens—allowing existing chunks to be re-embedded
    /// directly without re-parsing source files. Only adjust these values and re-chunk if switching to a
    /// smaller-context model (such as a 256-token model).
    /// </remarks>
    /// <param name="markdown">The structured Markdown content to split into chunks.</param>
    /// <param name="maxTokens">The maximum target token count per chunk, including any prepended section context.</param>
    /// <param name="overlapTokens">The maximum number of trailing tokens retained between consecutive text chunks for context continuity.</param>
    /// <returns>An ordered, read-only list of context-enriched Markdown chunks ready for embedding generation.</returns>
    IReadOnlyList<string> Chunk(
        string markdown,
        int maxTokens = 450,
        int overlapTokens = 50);
}

