using Microsoft.AspNetCore.Builder;
using SchedularrTV.Service;
using SchedularrTV.Service.Hosting;

// Saving app settings restarts the host in place, so the new connection details are picked up
// without the process (or the tray watching it) having to start again.
while (true)
{
    WebApplication app = SchedulerHost.Create(args);
    await using (app)
    {
        // Taken before running: once the host stops, RunAsync disposes its services, and asking them then throws.
        AppRuntime runtime = app.Services.GetRequiredService<AppRuntime>();
        await app.RunAsync();
        if (!runtime.RestartRequested)
        {
            break;
        }
    }
}

/// <summary>Exposed so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
