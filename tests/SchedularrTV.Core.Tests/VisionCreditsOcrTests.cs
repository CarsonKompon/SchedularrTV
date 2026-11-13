using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SchedularrTV.CreditSqueeze;
using SchedularrTV.Plugins.Vision;
using SkiaSharp;
using Xunit;

namespace SchedularrTV.Core.Tests;

public sealed class VisionCreditsOcrTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vision-credits-" + Guid.NewGuid().ToString("N"))).FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly CreditsOcrOptions Options = new("tesseract", "eng", 1);

    [Fact]
    public void Replies_lose_chatter_markup_numbering_and_runaway_repeats()
    {
        string reply = "<think>\nhmm\n</think>\nHere is the text:\n```\n1. **Created by**\n- Stephen Hillenburg\n\"Executive Producer\"\nPaul Tibbitt\nPaul Tibbitt\nPaul Tibbitt\nPaul Tibbitt\n```";
        Assert.Equal(new[] { "Created by", "Stephen Hillenburg", "Executive Producer", "Paul Tibbitt", "Paul Tibbitt" }, CreditsVisionReply.Parse(reply));
    }

    [Theory]
    [InlineData("NONE")]
    [InlineData("None.")]
    [InlineData("There is no readable text in this image.")]
    [InlineData("")]
    public void A_reply_of_nothing_reads_as_no_lines(string reply) => Assert.Empty(CreditsVisionReply.Parse(reply));

    [Fact]
    public void Lines_tesseract_also_saw_keep_its_position_and_lines_only_the_model_saw_are_uncertain()
    {
        var box = new CreditsTextBox(.3, .4, .4, .05);
        CreditsOcrLine[] tesseract = [new("Stephen Hilenburq", 61, box), new("~~ ;;", 20)];
        var lines = CreditsVisionReply.Reconcile(["Stephen Hillenburg", "Nickelodeon"], tesseract);

        Assert.Equal("Stephen Hillenburg", lines[0].Text);
        Assert.Equal(box, lines[0].Box);
        Assert.True(lines[0].Confidence >= 85);
        Assert.Equal("Nickelodeon", lines[1].Text);
        Assert.Null(lines[1].Box);
        Assert.True(lines[1].Confidence < 85, "a line only the model saw is flagged uncertain");
        Assert.True(CreditsOcrFiltering.Keep(lines[1]), "but it's still kept");
    }

    [Fact]
    public void Similarity_ignores_case_spacing_and_punctuation() =>
        Assert.Equal(1.0, CreditsVisionReply.Similarity("Written by: Jane Smith", "WRITTEN BY JANE SMITH"));

    [Fact]
    public async Task Without_a_vision_model_it_is_tesseract_alone_and_keyed_as_before()
    {
        var tesseract = new FakeTesseract(Weak);
        var engine = new VisionCreditsOcr(tesseract, [], NullLogger<VisionCreditsOcr>.Instance);
        string image = Frame("one.png");

        var result = await engine.ReadBatchAsync([image], Options, CancellationToken.None);

        Assert.Same(tesseract.Result, result);
        Assert.Equal(Options.TesseractOnly(), engine.Resolve(Options with { Reader = CreditsReaders.Automatic }));
        // The reader fields stay out of cache keys while unused, so existing transcripts and squeezes keep their names.
        Assert.DoesNotContain("Reader", JsonSerializer.Serialize(Options.TesseractOnly() with { Locating = true }));
    }

    [Fact]
    public async Task Weak_frames_are_read_by_the_model_and_clear_ones_are_left_alone()
    {
        var model = new FakeModel("Stephen Hillenburg");
        var tesseract = new FakeTesseract(index => index == 0 ? Weak(index) : Clear(index));
        var engine = new VisionCreditsOcr(tesseract, [model], NullLogger<VisionCreditsOcr>.Instance);
        string[] images = [Frame("weak.png"), Frame("clear.png")];

        var result = await engine.ReadBatchAsync(images, Options, CancellationToken.None);

        Assert.Equal(1, model.Calls);
        Assert.Equal("Stephen Hillenburg", Assert.Single(result.Frames[0]).Text);
        Assert.Equal(Clear(1), result.Frames[1]);
        Assert.Contains(model.DisplayName, result.Model);
        Assert.NotNull(engine.Resolve(Options).ReaderIdentity);
    }

    [Fact]
    public async Task A_frame_where_tesseract_read_only_a_clear_heading_is_read_by_the_model()
    {
        // SpongeBob-style card: the plain heading reads cleanly, the cartoon-font names beneath it not at all.
        IReadOnlyList<CreditsOcrLine> HeadingOnly(int index) => [new("Executive Producer", 96, new CreditsTextBox(.3, .2, .4, .05))];
        Assert.True(VisionCreditsOcr.Worth(HeadingOnly(0), 60));
        Assert.False(VisionCreditsOcr.Worth(Clear(0), 60));

        var model = new FakeModel("Executive Producer\nStephen Hillenburg\nPaul Tibbitt");
        var engine = new VisionCreditsOcr(new FakeTesseract(HeadingOnly), [model], NullLogger<VisionCreditsOcr>.Instance);

        var result = await engine.ReadBatchAsync([Frame("card.png")], Options, CancellationToken.None);

        Assert.Equal(new[] { "Executive Producer", "Stephen Hillenburg", "Paul Tibbitt" }, result.Frames[0].Select(line => line.Text));
        Assert.True(result.Frames[0][0].Confidence >= 85, "the heading Tesseract also read stays confident");
    }

    [Fact]
    public async Task Every_frame_mode_asks_about_clear_frames_too_but_finding_credits_never_does()
    {
        var model = new FakeModel("Jane Smith");
        var engine = new VisionCreditsOcr(new FakeTesseract(Clear), [model], NullLogger<VisionCreditsOcr>.Instance);
        string image = Frame("clear.png");

        await engine.ReadBatchAsync([image], Options with { Reader = CreditsReaders.EveryFrame }, CancellationToken.None);
        Assert.Equal(1, model.Calls);

        await engine.ReadBatchAsync([image], Options with { Reader = CreditsReaders.EveryFrame, Locating = true }, CancellationToken.None);
        await engine.ReadBatchAsync([image], Options with { Reader = CreditsReaders.TesseractOnly }, CancellationToken.None);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task A_failing_model_leaves_tesseracts_reading_and_gives_up_after_two_tries()
    {
        var model = new FakeModel(fail: true);
        var engine = new VisionCreditsOcr(new FakeTesseract(Weak), [model], NullLogger<VisionCreditsOcr>.Instance);
        string[] images = [Frame("a.png"), Frame("b.png"), Frame("c.png")];

        var result = await engine.ReadBatchAsync(images, Options, CancellationToken.None);

        Assert.Equal(2, model.Calls);
        for (int index = 0; index < images.Length; index++)
        {
            Assert.Equal(Weak(index), result.Frames[index]);
        }
    }

    [Fact]
    public void A_model_that_is_not_set_up_is_not_used()
    {
        var engine = new VisionCreditsOcr(new FakeTesseract(Weak), [new FakeModel("x", problem: "No vision part.")], NullLogger<VisionCreditsOcr>.Instance);
        Assert.Null(engine.Pick(Options));
        Assert.Contains("No vision part.", engine.WhyNot(Options));
    }

    /// <summary>A scroll as the AI reads it: no positions, one new line a second, the top row sometimes half off.</summary>
    private static CreditsOcrSample[] Scroll()
    {
        string[] credits = ["Created by", "Ted Sieger", "Directed by", "Michael Bloch", "Written by", "Anne Haffner", "Music by", "Fabian Römer", "Produced by", "Sophie Moreau"];
        return Enumerable.Range(0, 6).Select(second =>
        {
            var window = credits.Skip(second).Take(5).Select(text => new CreditsOcrLine(text, CreditsVisionReply.ModelOnly)).ToList();
            if (second == 2) window[0] = window[0] with { Text = "Dlrected b" }; // half off the top
            return new CreditsOcrSample(TimeSpan.FromSeconds(second), window, VisualGroup: second);
        }).ToArray();
    }

    [Fact]
    public void Scrolling_is_recognised_from_the_words_when_lines_have_no_positions()
    {
        var classified = CreditsLayouts.Classify(Scroll());
        Assert.All(classified, sample => Assert.Equal(CreditsLayoutKind.Scroll, sample.Layout));

        // Separate cards that share no rows are not a scroll.
        var cards = new[]
        {
            new CreditsOcrSample(TimeSpan.Zero, [new("Created by", 80), new("Ted Sieger", 80), new("Music", 80)], VisualGroup: 0),
            new CreditsOcrSample(TimeSpan.FromSeconds(1), [new("Directed by", 80), new("Michael Bloch", 80), new("Art", 80)], VisualGroup: 1),
            new CreditsOcrSample(TimeSpan.FromSeconds(2), [new("Written by", 80), new("Anne Haffner", 80), new("Voices", 80)], VisualGroup: 2)
        };
        Assert.DoesNotContain(CreditsLayouts.Classify(cards), sample => sample.Layout == CreditsLayoutKind.Scroll);
    }

    [Fact]
    public void A_scroll_read_by_the_ai_becomes_each_credit_once_and_pages_that_do_not_repeat()
    {
        var samples = CreditsLayouts.Classify(Scroll());
        var transcript = new CreditsTranscript();
        foreach (var sample in samples) transcript.Add(sample);
        Assert.Equal(new[] { "Created by", "Ted Sieger", "Directed by", "Michael Bloch", "Written by", "Anne Haffner", "Music by", "Fabian Römer", "Produced by", "Sophie Moreau" },
            transcript.Lines.Select(line => line.Text));

        var pages = CreditsOcrResult.ScanPages(samples, 1);
        Assert.Equal(2, pages.Count);
        Assert.Equal(new[] { "Created by", "Ted Sieger", "Directed by", "Michael Bloch", "Written by" }, pages[0].Lines.Select(line => line.Text));
        Assert.Equal(new[] { "Anne Haffner", "Music by", "Fabian Römer", "Produced by", "Sophie Moreau" }, pages[1].Lines.Select(line => line.Text));
        Assert.Equal(TimeSpan.Zero, pages[0].At);
        Assert.Equal(TimeSpan.FromSeconds(3), pages[1].At);
    }

    private static IReadOnlyList<CreditsOcrLine> Weak(int index) => [new("St3ph3n H!l", 40, new CreditsTextBox(.3, .4, .4, .05))];

    private static IReadOnlyList<CreditsOcrLine> Clear(int index) =>
        [new("Executive Producer", 96, new CreditsTextBox(.3, .3, .4, .05)), new("Paul Tibbitt", 95, new CreditsTextBox(.35, .4, .3, .05))];

    /// <summary>A frame with something on it (a blank one is never sent to the model).</summary>
    private string Frame(string name)
    {
        using var bitmap = new SKBitmap(64, 36);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Black);
            using var paint = new SKPaint { Color = SKColors.White };
            canvas.DrawRect(10, 10, 30, 8, paint);
        }

        string path = Path.Combine(_folder, name);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private sealed class FakeTesseract(Func<int, IReadOnlyList<CreditsOcrLine>> read) : ICreditsOcrBatchEngine
    {
        public CreditsOcrBatchResult? Result { get; private set; }

        public async Task<IReadOnlyList<CreditsOcrLine>> ReadAsync(string image, CreditsOcrOptions options, CancellationToken cancellationToken) =>
            (await ReadBatchAsync([image], options, cancellationToken)).Frames[0];

        public Task<CreditsOcrBatchResult> ReadBatchAsync(IReadOnlyList<string> images, CreditsOcrOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(Result = new CreditsOcrBatchResult(images.Select((_, index) => read(index)).ToArray(), 1, 0, "fake tesseract"));
    }

    private sealed class FakeModel(string reply = "", bool fail = false, string? problem = null) : IVisionModel
    {
        public int Calls { get; private set; }
        public string Id => "local-ai";
        public string DisplayName => "Fake vision";
        public string? SetupProblem => problem;

        public Task<string> AskAsync(VisionRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Assert.Single(request.Images);
            return fail ? throw new InvalidOperationException("The model can't look at pictures.") : Task.FromResult(reply);
        }
    }
}
