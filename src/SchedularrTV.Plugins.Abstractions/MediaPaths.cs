using Microsoft.Extensions.Configuration;

namespace SchedularrTV.Plugins;

/// <summary>Path mappings shared by playout and plugins that need a readable local file.</summary>
public static class MediaPaths
{
    // The destination may belong to a different OS. Keep the original separator at the
    // join even when only From has a trailing slash, e.g. /media/tv/ -> E:\TV.
    public static string? MapPrefix(string path, string from, string to) =>
        from.Length > 0 && path.StartsWith(from, StringComparison.OrdinalIgnoreCase)
            ? to.TrimEnd('/', '\\') + path[from.TrimEnd('/', '\\').Length..]
            : null;

    public static string? LocalMediaPath(this IPluginContext context, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (File.Exists(path)) return path;

        foreach (var mapping in context.AppConfiguration.GetSection("ErsatzTv:PathMappings").GetChildren())
        {
            if (mapping["From"] is not { } from || mapping["To"] is not { } to
                || MapPrefix(path, from, to) is not { } mapped) continue;
            string local = mapped.Replace(OperatingSystem.IsWindows() ? '/' : '\\', Path.DirectorySeparatorChar);
            if (File.Exists(local)) return local;
        }
        return null;
    }
}
