using SchedularrTV.Service.Editor;
using SchedularrTV.Service.Images;
using SchedularrTV.Core.Configuration;

namespace SchedularrTV.CreditSqueeze;

/// <summary>Credit squeeze looks, including every canvas, layer, font and media asset, for sharing between channels and computers.</summary>
public static class SqueezePackages
{
    public const string Kind = "credit-squeeze-look";

    /// <summary>Where a look's chosen and imported files are kept, under the data folder's assets.</summary>
    public const string AssetCategory = "credit-squeeze";

    /// <summary>Writes a copy of the complete look and its media/fonts into the package; returns its name.</summary>
    public static async Task<string> ExportAsync(SqueezeLook look, string name, TemplatePackageWriter writer,
        IEnumerable<GeneratedSharedImage>? library = null, AutomaticImages? automatic = null)
    {
        SqueezeTemplate copy = SqueezeTemplate.Of(look, name);
        if (look is SqueezeTemplate template)
        {
            copy.Enabled = template.Enabled;
        }

        var shared = SharedImagePackages.Collect(copy.VariableImages, library);
        copy.SharedImages = shared.Count == 0 ? null : shared;
        var found = SharedImagePackages.FoundPictures(shared.Cast<IGeneratedImageChoices>().Concat(copy.VariableImages.Where(image => !image.IsShared)),
            automatic, writer.Asset);
        copy.FoundPictures = found.Count == 0 ? null : found;
        foreach (var image in shared.Cast<IGeneratedImageChoices>().Concat(copy.VariableImages))
            await SharedImagePackages.MapPathsAsync(image, path => Task.FromResult(writer.Asset(path))).ConfigureAwait(false);
        copy.BackgroundPath = writer.Asset(copy.BackgroundPath);
        foreach (var layer in copy.Canvases.SelectMany(canvas => canvas.Layers))
            layer.Path = writer.Asset(layer.Path);
        writer.AddFonts(copy.Canvases.SelectMany(canvas => canvas.Layers).Where(layer => layer.Kind == SchedularrTV.Core.Configuration.GeneratedLayerKind.Text)
            .Select(layer => layer.FontFamily).Concat([copy.HeadingFont, copy.TextFont]));
        writer.Finish(Kind, name, copy);
        return name;
    }

    /// <summary>The package's complete look as a template, with bundled media and fonts kept in the data folder.</summary>
    public static async Task<SqueezeTemplate> ImportAsync(TemplatePackageReader reader, TemplateAssets assets, CancellationToken cancellationToken = default,
        List<GeneratedSharedImage>? library = null, AutomaticImages? automatic = null)
    {
        SqueezeTemplate template = reader.Item<SqueezeTemplate>();
        template.BackgroundPath = await reader.AssetAsync(template.BackgroundPath, assets, AssetCategory, cancellationToken).ConfigureAwait(false);
        foreach (var layer in template.Canvases.SelectMany(canvas => canvas.Layers))
            layer.Path = await reader.AssetAsync(layer.Path, assets, AssetCategory, cancellationToken).ConfigureAwait(false);
        await reader.KeepFontsAsync(assets, cancellationToken).ConfigureAwait(false);
        await SharedImagePackages.AdoptFoundAsync(template.FoundPictures, reader, automatic, cancellationToken).ConfigureAwait(false);
        template.FoundPictures = null;
        var shared = template.SharedImages ?? [];
        template.SharedImages = null;
        SharedImagePackages.PrepareImport(template.VariableImages, shared, library);
        Task<string?> Keep(string? path) => reader.AssetAsync(path, assets, AssetCategory, cancellationToken);
        foreach (var image in template.VariableImages)
            await SharedImagePackages.MapPathsAsync(image, Keep).ConfigureAwait(false);
        if (library is not null)
        {
            await SharedImagePackages.MergeAsync(library, shared, Keep).ConfigureAwait(false);
            foreach (var image in template.VariableImages)
                image.Linked = GeneratedSharedImages.Find(library, image.Shared);
        }
        return template;
    }
}
