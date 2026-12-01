using System.ComponentModel.DataAnnotations;

namespace Api.Options;

public class AiOptions
{
    public const string SectionName = "AiOptions";

    [Required(AllowEmptyStrings = false, ErrorMessage = "'ChatModelName' must be specified and cannot be empty.")]
    public string ChatModelName { get; set; } = string.Empty;

    [Required(AllowEmptyStrings = false, ErrorMessage = "'EmbeddingModelName' must be specified and cannot be empty.")]
    public string EmbeddingModelName { get; set; } = string.Empty;

    [Range(1, int.MaxValue, ErrorMessage = "'MaxInputTokens' must be a positive integer greater than zero.")]
    public int MaxInputTokens { get; set; }

    [Range(1, 4096, ErrorMessage = "'MaxOutputTokens' must be a positive integer between 1 and 4096.")]
    public int MaxOutputTokens { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "'ContextBufferTokens' must be a positive integer greater than zero.")]
    public int ContextBufferTokens { get; set; }

    /// <summary>
    /// Optional Ollama vision model (e.g., "moondream" or "llama3.2-vision").
    /// When null or empty, embedded image AI captioning is skipped.
    /// </summary>
    public string? VisionModelName { get; set; }

    /// <summary>
    /// Total runtime context window size (<c>num_ctx</c>) combining input, output, and tool/formatting buffer tokens.
    /// </summary>
    public int ContextWindowTokens => MaxInputTokens + MaxOutputTokens + ContextBufferTokens;
}