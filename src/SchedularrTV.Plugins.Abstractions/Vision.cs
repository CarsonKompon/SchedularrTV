namespace SchedularrTV.Plugins.Vision;

/// <summary>
/// One question asked of a model that sees pictures: <paramref name="Instructions"/> are its rules (a chat model's
/// system message), <paramref name="Prompt"/> the question, and <paramref name="Images"/> the pictures it's about
/// (PNG or JPEG bytes).
/// </summary>
public sealed record VisionRequest(string Instructions, string Prompt, IReadOnlyList<byte[]> Images)
{
    /// <summary>The most it may write, in the model's tokens.</summary>
    public int MaxTokens { get; init; } = 512;

    /// <summary>0 always picks the likeliest word, which is what reading text wants.</summary>
    public double Temperature { get; init; }
}

/// <summary>
/// A language model that can look at pictures (Qwen3.5, Qwen-VL, Gemma 3…), for reading text a classic OCR engine
/// struggles with. Register one with <see cref="PluginServiceCollectionExtensions.AddVisionModel{T}"/>.
/// </summary>
public interface IVisionModel
{
    /// <summary>Stable, never changed once released.</summary>
    string Id { get; }

    string DisplayName { get; }

    /// <summary>The model and its settings; changing them must not reuse results from the old ones.</summary>
    string CacheIdentity => string.Empty;

    /// <summary>
    /// Why it can't look at pictures right now (nothing set up, no vision part downloaded…); null when it can. Cheap:
    /// it never asks a server.
    /// </summary>
    string? SetupProblem => null;

    /// <summary>The model's reply, as written: callers clean it up and check it.</summary>
    Task<string> AskAsync(VisionRequest request, CancellationToken cancellationToken = default);
}
