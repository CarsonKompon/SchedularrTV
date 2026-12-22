namespace SchedularrTV.Core.Configuration;

public enum BreakTransitionMode { None, FadeToBlack, Crossfade }

/// <summary>Applied at both programme edges of a break, never between its individual spots.</summary>
public sealed class BreakTransitionConfig
{
    public BreakTransitionMode Mode { get; set; }
    public TimeSpan Pause { get; set; }
    public TimeSpan Fade { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan Hold { get; set; }

    public TimeSpan BlackTime() => Mode switch
    {
        BreakTransitionMode.None => Pause,
        BreakTransitionMode.FadeToBlack => Hold,
        _ => TimeSpan.Zero
    };
}
