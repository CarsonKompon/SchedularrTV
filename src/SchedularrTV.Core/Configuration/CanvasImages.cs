namespace SchedularrTV.Core.Configuration;

/// <summary>Resolves a canvas's variable images once per programme context without changing saved links.</summary>
public sealed class CanvasImages
{
    public readonly record struct Subject(string? Title, string? Block = null);

    private readonly Dictionary<string, GeneratedVariableImage> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Name, int Position), string?> _paths = [];
    private readonly Subject _current;
    private readonly IReadOnlyList<Subject> _upcoming;
    private readonly IAutomaticImageLookup? _automatic;

    public CanvasImages(IEnumerable<GeneratedVariableImage> variables, Subject current, IReadOnlyList<Subject> upcoming,
        IEnumerable<GeneratedSharedImage>? library = null, IAutomaticImageLookup? automatic = null)
    {
        _current = current;
        _upcoming = upcoming;
        _automatic = automatic;
        foreach (var original in variables)
        {
            var image = original;
            if (library is not null && image.IsShared)
            {
                image = original.Copy();
                image.Linked = GeneratedSharedImages.Find(library, image.Shared);
            }
            _images[image.Name] = image;
        }
    }

    public static (GeneratedImageContext Context, int Offset) ContextFor(GeneratedVariableImage image, string? selector) =>
        GeneratedImageSelectors.TryParse(selector, out var context, out int offset)
            ? (context, offset) : (image.Context, Math.Clamp(image.Offset, 0, GeneratedImageSelectors.MaxAhead - 1));

    public string? PathFor(string name, string? selector)
    {
        if (!_images.TryGetValue(name, out var image)) return null;
        var (context, offset) = ContextFor(image, selector);
        int position = context == GeneratedImageContext.UpNext ? offset : -1;
        var key = (image.Name, position);
        if (_paths.TryGetValue(key, out var cached)) return cached;
        var subject = position < 0 ? _current : _upcoming.ElementAtOrDefault(position);
        string path = image.PathFor(subject.Title, subject.Block, _automatic);
        return _paths[key] = path.Length == 0 ? null : path;
    }
}
