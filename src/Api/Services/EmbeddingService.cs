using Api.Options;
using Application.Contracts;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Api.Services;

public class EmbeddingService(
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    IOptions<AiOptions> aiOptions) : IEmbeddingService
{
    private readonly string _embeddingModel = aiOptions.Value.EmbeddingModelName;

    public async Task<IReadOnlyList<float[]>> GenerateEmbeddings(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default)
    {
        if (texts.Count == 0) { return []; }

        var generated = await embeddingGenerator.GenerateAsync(
            texts,
            new EmbeddingGenerationOptions { ModelId = _embeddingModel },
            cancellationToken);

        return [.. generated.Select(e => e.Vector.ToArray())];
    }
}

