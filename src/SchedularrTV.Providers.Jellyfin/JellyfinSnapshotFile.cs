using System.Collections.Frozen;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SchedularrTV.Core.Media;

namespace SchedularrTV.Providers.Jellyfin;

/// <summary>
/// The last library read from Jellyfin, kept on disk so a restart has the library straight away (and reads Jellyfin
/// again in the background) instead of waiting minutes for a full crawl before anything can be scheduled or browsed.
/// </summary>
/// <param name="path">The file (gzipped JSON). Holds no API key: only what the library pages show anyway.</param>
public sealed class JellyfinSnapshotFile(string path)
{
    /// <summary>
    /// A snapshot older than this isn't used after a restart: the library is read afresh instead (and waited for), so
    /// a schedule is never planned from files that may long since have been removed.
    /// </summary>
    public static readonly TimeSpan LongestKept = TimeSpan.FromDays(1);

    // Changed when what's kept changes shape, so an older file is simply ignored.
    private const int FormatVersion = 2; // Earlier snapshots lack movie studios.

    // Derived properties (notably SortKey) duplicate strings and aren't read back.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { IgnoreReadOnlyProperties = true };

    private readonly SemaphoreSlim _writing = new(1, 1);

    public string Path { get; } = path;

    private sealed record Stored(int Version, string Key, DateTimeOffset TakenAt, List<MediaItem> Items);

    /// <summary>The kept snapshot when it was read for <paramref name="key"/> and isn't too old; otherwise null.</summary>
    public (IReadOnlyList<MediaItem> Items, DateTimeOffset TakenAt)? Load(string key, DateTimeOffset now, ILogger? logger = null)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return null;
            }

            using FileStream file = File.OpenRead(Path);
            using var unzipped = new GZipStream(file, CompressionMode.Decompress);
            Stored? stored = JsonSerializer.Deserialize<Stored>(unzipped, Json);
            if (stored is not { Version: FormatVersion } || stored.Key != key || now - stored.TakenAt > LongestKept || stored.Items is null)
            {
                return null;
            }

            // Attributes are looked up ignoring case, as when they were read from Jellyfin.
            for (int i = 0; i < stored.Items.Count; i++)
            {
                stored.Items[i] = Restore(stored.Items[i]);
            }

            return (stored.Items, stored.TakenAt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            logger?.LogWarning("Couldn't read the library kept from the last run ({Message}); reading Jellyfin instead.", ex.Message);
            return null;
        }
    }

    /// <summary>Keeps <paramref name="items"/> as the latest snapshot. Failures only cost the next restart its head start.</summary>
    public async Task SaveAsync(string key, DateTimeOffset takenAt, IReadOnlyList<MediaItem> items, ILogger? logger = null)
    {
        await _writing.WaitAsync().ConfigureAwait(false);
        string partial = Path + ".partial";
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            await using (FileStream file = File.Create(partial))
            await using (var zipped = new GZipStream(file, CompressionLevel.Fastest))
            {
                await JsonSerializer.SerializeAsync(zipped, new Stored(FormatVersion, key, takenAt, [.. items]), Json).ConfigureAwait(false);
            }

            File.Move(partial, Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger?.LogWarning("Couldn't keep the Jellyfin library for the next restart ({Message}).", ex.Message);
            try { File.Delete(partial); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
        finally
        {
            _writing.Release();
        }
    }

    // A read-back item with its attributes compared ignoring case (JSON gives back an ordinary dictionary).
    private static MediaItem Restore(MediaItem item) =>
        item.WithAttributes(item.Attributes.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
}
