using System.Diagnostics;
using System.Globalization;

namespace SchedularrTV.LiveCapture;

/// <summary>
/// Makes sure hidden browsers never outlive the scheduler. On Windows each one is put in a job object that closes with
/// the scheduler, so Windows ends them however it stops (even killed, or its window closed). Each also notes its
/// process in its profile folder, and leftovers from an earlier run that ended some other way are ended the next time
/// the scheduler starts.
/// </summary>
public static class BrowserProcesses
{
    /// <summary>Where every hidden browser's throwaway profile goes.</summary>
    public static string ProfilesRoot => Path.Combine(Path.GetTempPath(), "schedularrtv-browser");

    private const string OwnerFile = "schedularrtv-owner.txt";

    private static int _swept;

    /// <summary>Records a browser already contained by OwnedProcess for legacy profile cleanup.</summary>
    public static void Adopt(Process process, string profile)
    {
        try
        {
            File.WriteAllText(Path.Combine(profile, OwnerFile),
                $"{process.Id}|{process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    /// <summary>Once per run, in the background: ends hidden browsers an earlier run left behind, and clears their profiles.</summary>
    public static void SweepOnce(ILogger? logger = null)
    {
        if (Interlocked.Exchange(ref _swept, 1) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    int ended = SweepLeftovers();
                    if (ended > 0)
                    {
                        logger?.LogInformation("Ended {Count} hidden browser(s) left running by an earlier run.", ended);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            });
        }
    }

    /// <summary>Ends the leftover browsers (only ones started before this run), then deletes the profiles no browser holds.</summary>
    public static int SweepLeftovers()
    {
        if (!Directory.Exists(ProfilesRoot))
        {
            return 0;
        }

        DateTime thisRun = Process.GetCurrentProcess().StartTime.ToUniversalTime();
        int ended = 0;
        foreach (string profile in Directory.EnumerateDirectories(ProfilesRoot))
        {
            string owner = Path.Combine(profile, OwnerFile);
            if (File.Exists(owner) && File.ReadAllText(owner).Split('|') is [var idText, var ticksText]
                && int.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
                && long.TryParse(ticksText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks))
            {
                try
                {
                    using Process process = Process.GetProcessById(id);

                    // The same process (not a new one given a reused id), and one from before this run.
                    DateTime started = process.StartTime.ToUniversalTime();
                    if (Math.Abs((started - new DateTime(ticks, DateTimeKind.Utc)).TotalSeconds) < 2 && started < thisRun)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(5000);
                        ended++;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Already gone.
                }
            }

            try
            {
                // Only profiles of this run's browsers (still in use) are left; a locked one is tried again next time.
                if (Directory.GetCreationTimeUtc(profile) < thisRun)
                {
                    Directory.Delete(profile, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return ended;
    }

}
