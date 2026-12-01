namespace Application.Contracts;

public interface IEmbeddingService
{
    /// <summary>
    /// Generates vector embeddings for a batch of text inputs in matching order.
    /// </summary>
    /// <param name="texts">The text segments to embed.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A read-only list of float arrays corresponding one-to-one with <paramref name="texts"/>.</returns>
    Task<IReadOnlyList<float[]>> GenerateEmbeddings(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default);
}
