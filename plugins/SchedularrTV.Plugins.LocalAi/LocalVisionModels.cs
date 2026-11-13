using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SchedularrTV.Plugins.Vision;

namespace SchedularrTV.Writing.LocalAi;

/// <summary>
/// The built-in model looking at pictures, through its vision part (downloaded beside it from the plugin's settings).
/// Qwen3.5 models see pictures natively, so the same model that writes promos can read end credits.
/// </summary>
public sealed class LlamaVisionModel(IOptions<LocalAiOptions> options, LocalAiPaths paths, LlamaEngine engine) : IVisionModel
{
    public const string ModelId = "local-ai";

    private LocalAiOptions Options => options.Value;

    public string Id => ModelId;

    public string DisplayName => "Local AI (built in)";

    public string CacheIdentity => paths.ModelPath(Options) is { } model && File.Exists(model)
        && paths.ProjectorPath(Options) is { } projector && File.Exists(projector)
        ? $"{Path.GetFileName(model)}|{new FileInfo(model).Length}|{Path.GetFileName(projector)}|{new FileInfo(projector).Length}"
        : string.Empty;

    public string? SetupProblem
    {
        get
        {
            if (LocalAiPaths.RuntimeId() is null)
            {
                return "The built-in AI can't run on this kind of computer; use an Ollama or LM Studio server instead.";
            }

            if (!LlamaEngine.IsInstalled(paths.Engine))
            {
                return "The AI engine isn't downloaded yet (Local AI writer's settings on the Plugins page).";
            }

            LocalAiOptions settings = Options;
            string? model = paths.ModelPath(settings);
            if (model is null || !File.Exists(model))
            {
                return "The built-in AI model isn't downloaded yet (Local AI writer's settings on the Plugins page).";
            }

            string? projector = paths.ProjectorPath(settings);
            return projector is null
                ? "Your own model has no vision part set (\"Your own model's vision part\" in the Local AI writer's settings)."
                : !File.Exists(projector)
                    ? $"The model's vision part isn't downloaded yet: {Path.GetFileName(projector)} (Local AI writer's settings on the Plugins page)."
                    : null;
        }
    }

    public async Task<string> AskAsync(VisionRequest request, CancellationToken cancellationToken = default)
    {
        if (SetupProblem is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        LocalAiOptions settings = Options;
        LlamaEngine.UseEngine(paths.Engine, settings.UseGpu ? paths.GpuEngine : null);
        return await engine.AskAboutImagesAsync(paths.ModelPath(settings)!, paths.ProjectorPath(settings)!, settings.Threads,
            TimeSpan.FromMinutes(Math.Max(1, settings.UnloadAfterMinutes)), request, cancellationToken, settings.UseGpu).ConfigureAwait(false);
    }
}

/// <summary>
/// A model on Ollama or an OpenAI-style server looking at pictures. Only models that see pictures can (qwen3.5,
/// qwen3-vl, gemma3, llava…); Ollama is asked once per model whether it does, so a text-only one says so plainly.
/// </summary>
public sealed class ServerVisionModel(IOptions<LocalAiOptions> options, IHttpClientFactory clients) : IVisionModel
{
    public const string ModelId = "local-ai-server";

    private readonly ConcurrentDictionary<string, bool> _sees = new(StringComparer.OrdinalIgnoreCase);

    private LocalAiOptions Options => options.Value;

    public string Id => ModelId;

    public string DisplayName => $"Local AI server ({(Options.IsOllama ? "Ollama" : "OpenAI-compatible")})";

    public string CacheIdentity => $"{Options.ServerAddress}|{Options.ServerModel?.Trim()}";

    public string? SetupProblem => string.IsNullOrWhiteSpace(Options.ServerModel)
        ? "No server model is named (Local AI writer's settings on the Plugins page)."
        : null;

    public async Task<string> AskAsync(VisionRequest request, CancellationToken cancellationToken = default)
    {
        LocalAiOptions settings = Options;
        if (SetupProblem is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        if (request.Images.Count == 0)
        {
            throw new ArgumentException("There's no picture to look at.", nameof(request));
        }

        string model = settings.ServerModel!.Trim();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.ServerTimeoutSeconds, 10, 900)));
        HttpClient http = clients.CreateClient(ServerTextGenerator.GeneratorId);
        http.Timeout = Timeout.InfiniteTimeSpan;

        try
        {
            if (settings.IsOllama)
            {
                if (!await SeesPicturesAsync(http, settings, model, timeout.Token).ConfigureAwait(false))
                {
                    throw new InvalidOperationException($"The server's model {model} can't look at pictures; choose one that can, such as qwen3.5 or qwen3-vl.");
                }

                var images = new JsonArray();
                foreach (byte[] image in request.Images)
                {
                    images.Add(Convert.ToBase64String(image));
                }

                var body = new JsonObject
                {
                    ["model"] = model,
                    ["messages"] = new JsonArray(
                        new JsonObject { ["role"] = "system", ["content"] = request.Instructions },
                        new JsonObject { ["role"] = "user", ["content"] = request.Prompt, ["images"] = images }),
                    ["stream"] = false,
                    ["think"] = false,
                    ["options"] = new JsonObject
                    {
                        ["temperature"] = Math.Clamp(request.Temperature, 0, 2),
                        ["num_predict"] = Math.Clamp(request.MaxTokens, 8, 2048),
                        ["seed"] = 1
                    }
                };
                JsonNode reply = await ServerTextGenerator.PostAsync(http, settings, "/api/chat", body, timeout.Token, retryWithout: "think").ConfigureAwait(false);
                return reply["message"]?["content"]?.GetValue<string>() ?? string.Empty;
            }
            else
            {
                var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = request.Prompt });
                foreach (byte[] image in request.Images)
                {
                    content.Add(new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject { ["url"] = $"data:{MediaType(image)};base64,{Convert.ToBase64String(image)}" }
                    });
                }

                var body = new JsonObject
                {
                    ["model"] = model,
                    ["messages"] = new JsonArray(
                        new JsonObject { ["role"] = "system", ["content"] = request.Instructions },
                        new JsonObject { ["role"] = "user", ["content"] = content }),
                    ["stream"] = false,
                    ["temperature"] = Math.Clamp(request.Temperature, 0, 2),
                    ["max_tokens"] = Math.Clamp(request.MaxTokens, 8, 2048),
                    ["seed"] = 1
                };
                JsonNode reply = await ServerTextGenerator.PostAsync(http, settings, ServerTextGenerator.OpenAiPath(settings, "chat/completions"),
                    body, timeout.Token, retryWithout: "seed").ConfigureAwait(false);
                return reply["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? string.Empty;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The AI server at {settings.ServerAddress} didn't answer within {settings.ServerTimeoutSeconds} seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"Couldn't reach the AI server at {settings.ServerAddress}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Whether Ollama says the model sees pictures (<c>/api/show</c>'s capabilities). Older Ollamas don't list
    /// capabilities, so a model is given the benefit of the doubt then.
    /// </summary>
    private async Task<bool> SeesPicturesAsync(HttpClient http, LocalAiOptions settings, string model, CancellationToken cancellationToken)
    {
        string key = $"{settings.ServerAddress}|{model}";
        if (_sees.TryGetValue(key, out bool known))
        {
            return known;
        }

        bool sees = true;
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, settings.ServerAddress + "/api/show")
            {
                Content = JsonContent.Create(new { model })
            };
            ServerTextGenerator.Authorize(message, settings);
            using HttpResponseMessage response = await http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode
                && await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken).ConfigureAwait(false) is { } shown
                && shown["capabilities"] is JsonArray capabilities)
            {
                sees = capabilities.Any(capability => string.Equals(capability?.GetValue<string>(), "vision", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException)
        {
            // Not knowing isn't a reason to refuse: the chat call itself will say if pictures aren't understood.
            return true;
        }

        _sees[key] = sees;
        return sees;
    }

    private static string MediaType(byte[] image) =>
        image.Length > 3 && image[0] == 0xFF && image[1] == 0xD8 ? "image/jpeg" : "image/png";
}
