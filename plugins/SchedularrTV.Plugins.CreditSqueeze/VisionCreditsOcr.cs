using System.Diagnostics;
using System.Text;
using SchedularrTV.Plugins.Vision;
using SkiaSharp;

namespace SchedularrTV.CreditSqueeze;

/// <summary>
/// Reads credits with Tesseract, then asks a vision model (from the Local AI plugin) to read the frames Tesseract
/// struggles with: text over moving pictures, outlined or cartoon fonts. Tesseract still finds where the credits are
/// and where each line sits; the model only supplies wording, and wording Tesseract can't back up is marked uncertain.
/// Without a vision model ready, it's Tesseract alone, exactly as before.
/// </summary>
public sealed class VisionCreditsOcr(ICreditsOcrBatchEngine tesseract, IEnumerable<IVisionModel> models, ILogger<VisionCreditsOcr> logger)
    : ICreditsOcrBatchEngine, ICreditsOcrIdentity
{
    /// <summary>Changes when the question asked changes, so transcripts read with the old one are read again.</summary>
    public const int PromptVersion = 1;

    /// <summary>At most this many frames a scan are read by the model; the rest keep Tesseract's reading.</summary>
    public const int MaxFrames = 90;

    /// <summary>And for at most this long, so a slow processor can't hold a squeeze up for hours.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromMinutes(20);

    /// <summary>Pictures are made no larger than this (pixels, either side): plenty for credits, and quicker to read.</summary>
    public const int PictureSize = 1280;

    private readonly IVisionModel[] _models = models.ToArray();

    public async Task<IReadOnlyList<CreditsOcrLine>> ReadAsync(string image, CreditsOcrOptions options, CancellationToken cancellationToken) =>
        (await ReadBatchAsync([image], options, cancellationToken).ConfigureAwait(false)).Frames[0];

    public CreditsOcrOptions Resolve(CreditsOcrOptions options) =>
        Pick(options) is { } model
            ? options with
            {
                Reader = options.Reader ?? CreditsReaders.Automatic,
                ReaderIdentity = $"{model.Id}|{model.CacheIdentity}|prompt {PromptVersion}"
            }
            : options.TesseractOnly();

    /// <summary>The vision model that reads with these options, or null for Tesseract alone.</summary>
    public IVisionModel? Pick(CreditsOcrOptions options)
    {
        if (options.Locating || options.DetectionPass || options.Reader == CreditsReaders.TesseractOnly)
        {
            return null;
        }

        IVisionModel[] ready = _models.Where(model => Problem(model) is null).ToArray();
        IVisionModel? builtIn = ready.FirstOrDefault(model => model.Id == "local-ai");
        IVisionModel? server = ready.FirstOrDefault(model => model.Id == "local-ai-server");
        return options.VisionModel switch
        {
            CreditsReaders.BuiltInModel => builtIn,
            CreditsReaders.ServerModel => server,
            // The built-in model only counts as ready once its vision part is downloaded, so it surely sees pictures;
            // a server model might be text-only, so it's second choice.
            _ => builtIn ?? server ?? ready.FirstOrDefault()
        };
    }

    /// <summary>Why no vision model reads with these options; null when one does. For the settings and previews.</summary>
    public string? WhyNot(CreditsOcrOptions options)
    {
        if (options.Reader == CreditsReaders.TesseractOnly)
        {
            return "Credits are read by Tesseract alone (Credit squeeze settings).";
        }

        if (_models.Length == 0)
        {
            return "Turn on the Local AI writer plugin to have an AI model read hard-to-read credits.";
        }

        if (Pick(options) is not null)
        {
            return null;
        }

        // The problem with the model that would be used, not every model's (a server nobody set up is no news).
        IVisionModel? builtIn = _models.FirstOrDefault(model => model.Id == "local-ai");
        IVisionModel? server = _models.FirstOrDefault(model => model.Id == "local-ai-server");
        IVisionModel? wanted = options.VisionModel switch
        {
            CreditsReaders.BuiltInModel => builtIn,
            CreditsReaders.ServerModel => server,
            _ => builtIn ?? server
        };
        return (wanted is null ? null : Problem(wanted))
            ?? string.Join(" ", _models.Select(Problem).OfType<string>().Distinct());
    }

    /// <summary>
    /// Whether the model should read this frame too. Tesseract's weak readings, and also a frame where it read only one
    /// line: on cartoon credits it often reads the plain heading clearly and misses every stylized name under it, and
    /// that clear heading alone doesn't look weak.
    /// </summary>
    public static bool Worth(IReadOnlyList<CreditsOcrLine> lines, int confidence) =>
        CreditsOcrPreprocessing.NeedsRetry(lines, confidence)
        || lines.Count(line => CreditsOcrFiltering.Keep(line, confidence)) <= 1;

    public async Task<CreditsOcrBatchResult> ReadBatchAsync(IReadOnlyList<string> images, CreditsOcrOptions options, CancellationToken cancellationToken)
    {
        CreditsOcrBatchResult first = await tesseract.ReadBatchAsync(images, options, cancellationToken).ConfigureAwait(false);
        if (Pick(options) is not { } model)
        {
            if (!options.Locating && !options.DetectionPass && WhyNot(options) is { } why && options.Reader != CreditsReaders.TesseractOnly)
            {
                logger.LogInformation("Credits text: read by Tesseract alone. {Why}", why);
            }

            return first;
        }

        bool everyFrame = options.Reader == CreditsReaders.EveryFrame;
        int confidence = (options.Recognition ?? new()).Normalized().MinimumConfidence;
        var frames = first.Frames.ToArray();
        var elapsed = Stopwatch.StartNew();
        int asked = 0, used = 0, failures = 0;
        using var activity = SchedularrTV.Plugins.Performance.Work.Begin("Credit Squeeze", "Reading credits with AI", model.DisplayName);
        for (int index = 0; index < frames.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!everyFrame && !Worth(frames[index], confidence))
            {
                continue;
            }

            if (asked >= MaxFrames || elapsed.Elapsed > Budget)
            {
                logger.LogInformation("Credits text: {Model} read {Asked} frame(s) in {Seconds:0}s; the rest keep Tesseract's reading.",
                    model.DisplayName, asked, elapsed.Elapsed.TotalSeconds);
                break;
            }

            if (Picture(images[index]) is not { } picture)
            {
                continue;
            }

            asked++;
            string reply;
            try
            {
                reply = await model.AskAsync(new VisionRequest(CreditsVisionReply.Instructions, CreditsVisionReply.Question, [picture])
                    { MaxTokens = 400, Temperature = 0 }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A model that can't see pictures, a server that's gone…: Tesseract's reading stands.
                failures++;
                logger.LogWarning("Credits text: {Model} couldn't read a frame: {Message}", model.DisplayName, ex.GetBaseException().Message);
                if (used == 0 && failures >= 2)
                {
                    break;
                }

                continue;
            }

            IReadOnlyList<CreditsOcrLine> read = CreditsVisionReply.Reconcile(CreditsVisionReply.Parse(reply), frames[index]);
            if (read.Count > 0)
            {
                frames[index] = read;
                used++;
            }
        }

        return first with
        {
            Frames = frames,
            Processes = first.Processes + asked,
            Model = used > 0 ? $"{first.Model} + {model.DisplayName} ({used} frame{(used == 1 ? "" : "s")})" : first.Model
        };
    }

    private static string? Problem(IVisionModel model)
    {
        try
        {
            return model.SetupProblem;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ex.Message;
        }
    }

    /// <summary>The frame as a PNG no larger than <see cref="PictureSize"/>; null when it's blank or can't be read.</summary>
    internal static byte[]? Picture(string path)
    {
        using SKBitmap? bitmap = SKBitmap.Decode(path);
        if (bitmap is null || CreditsOcrPreprocessing.IsBlank(bitmap))
        {
            return null;
        }

        double scale = Math.Min(1, (double)PictureSize / Math.Max(bitmap.Width, bitmap.Height));
        if (scale >= 1)
        {
            using SKData whole = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return whole.ToArray();
        }

        var size = new SKImageInfo(Math.Max(2, (int)Math.Round(bitmap.Width * scale)), Math.Max(2, (int)Math.Round(bitmap.Height * scale)));
        using SKBitmap? smaller = bitmap.Resize(size, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (smaller is null)
        {
            return null;
        }

        using SKData data = smaller.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

/// <summary>What the vision model is asked, and how its answer becomes credits lines.</summary>
public static class CreditsVisionReply
{
    public const string Instructions =
        "You copy the text in pictures exactly as it is written. You never guess, correct, finish or add names or words, "
        + "never describe the picture, and never explain. If text can't be read, you leave it out.";

    public const string Question =
        "This is a frame from a TV show's end credits. Write out all of the readable text in it, one line of text per line, "
        + "top to bottom and left to right. Copy spelling, capitals and punctuation exactly as shown. Leave out logos without "
        + "words. If there's no readable text, write only NONE.";

    /// <summary>The confidence given to a line Tesseract also saw, roughly; it's kept where Tesseract's line sat.</summary>
    public const double Corroborated = 93;

    /// <summary>
    /// The confidence given to a line only the model saw: kept (above the usual minimum), but under the 85 that marks
    /// a line uncertain, so it's flagged for checking in the preview.
    /// </summary>
    public const double ModelOnly = 80;

    /// <summary>The model's answer as lines of text, without chatter, markup, numbering or runaway repetition.</summary>
    public static IReadOnlyList<string> Parse(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return [];
        }

        string text = reply;
        // A thinking model may think out loud first.
        int thought = text.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (thought >= 0)
        {
            text = text[(thought + "</think>".Length)..];
        }

        List<string> lines = [];
        foreach (string raw in text.Replace("\r", string.Empty).Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("```", StringComparison.Ordinal) || line.Length == 0)
            {
                continue;
            }

            line = StripMarkup(line);
            if (line.Length == 0 || line.Length > 160 || IsNothing(line))
            {
                continue;
            }

            // Small models can get stuck repeating themselves; credits rarely repeat a line three times in a row.
            if (lines.Count >= 2 && lines[^1] == line && lines[^2] == line)
            {
                break;
            }

            lines.Add(line);
            if (lines.Count >= 60)
            {
                break;
            }
        }

        // "Here is the text:" and the like, before the credits themselves.
        if (lines.Count > 1 && lines[0].EndsWith(':') && lines[0].Contains("text", StringComparison.OrdinalIgnoreCase))
        {
            lines.RemoveAt(0);
        }

        return lines;
    }

    /// <summary>
    /// The model's lines, each placed and scored against what Tesseract saw in the same frame: a line Tesseract also
    /// (roughly) read keeps Tesseract's position and counts as sure; one only the model saw is kept but uncertain.
    /// </summary>
    public static IReadOnlyList<CreditsOcrLine> Reconcile(IReadOnlyList<string> read, IReadOnlyList<CreditsOcrLine> tesseract)
    {
        List<CreditsOcrLine> lines = [];
        var taken = new HashSet<int>();
        foreach (string text in read)
        {
            int best = -1;
            double bestScore = 0;
            for (int index = 0; index < tesseract.Count; index++)
            {
                if (taken.Contains(index))
                {
                    continue;
                }

                double score = Similarity(text, tesseract[index].Text);
                if (score > bestScore)
                {
                    best = index;
                    bestScore = score;
                }
            }

            if (best >= 0 && bestScore >= .6)
            {
                taken.Add(best);
                lines.Add(new CreditsOcrLine(text, Math.Max(Corroborated, tesseract[best].Confidence), tesseract[best].Box));
            }
            else
            {
                lines.Add(new CreditsOcrLine(text, ModelOnly));
            }
        }

        return lines;
    }

    /// <summary>How alike two readings are, 0 to 1, by their letters and digits alone (case and spacing aside).</summary>
    public static double Similarity(string a, string b)
    {
        string x = Letters(a), y = Letters(b);
        if (x.Length == 0 || y.Length == 0)
        {
            return 0;
        }

        return 1 - (double)Distance(x, y) / Math.Max(x.Length, y.Length);
    }

    private static string Letters(string text)
    {
        var letters = new StringBuilder(text.Length);
        foreach (Rune rune in text.Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                letters.Append(Rune.ToUpperInvariant(rune).ToString());
            }
        }

        return letters.Length > 200 ? letters.ToString(0, 200) : letters.ToString();
    }

    private static int Distance(string a, string b)
    {
        int[] previous = new int[b.Length + 1], current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int change = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + change);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static string StripMarkup(string line)
    {
        // Bullets and numbering ("- ", "• ", "1. ", "2) ").
        if (line.Length > 1 && line[0] is '-' or '*' or '•' && line[1] == ' ')
        {
            line = line[2..].TrimStart();
        }
        else
        {
            int digits = 0;
            while (digits < line.Length && digits < 3 && char.IsAsciiDigit(line[digits]))
            {
                digits++;
            }

            if (digits > 0 && digits + 1 < line.Length && line[digits] is '.' or ')' && line[digits + 1] == ' ')
            {
                line = line[(digits + 2)..].TrimStart();
            }
        }

        // Markdown emphasis and headings, and quotes around the whole line.
        line = line.Replace("**", string.Empty, StringComparison.Ordinal).Replace("__", string.Empty, StringComparison.Ordinal).TrimStart('#').Trim();
        if (line.Length > 1 && (line[0] == '"' && line[^1] == '"' || line[0] == '“' && line[^1] == '”'))
        {
            line = line[1..^1].Trim();
        }

        return line;
    }

    private static bool IsNothing(string line)
    {
        string bare = line.Trim('.', '!', '(', ')', '[', ']', ' ').ToUpperInvariant();
        return bare is "NONE" or "NO TEXT" or "N/A" or "NOTHING"
            || bare.StartsWith("NO READABLE TEXT", StringComparison.Ordinal)
            || bare.StartsWith("THERE IS NO READABLE TEXT", StringComparison.Ordinal)
            || bare.StartsWith("THERE IS NO TEXT", StringComparison.Ordinal);
    }
}
