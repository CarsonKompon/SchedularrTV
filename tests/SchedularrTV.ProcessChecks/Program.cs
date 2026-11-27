using System.Diagnostics;
using System.Text.Json;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Platform;
using SchedularrTV.GeneratedPromos;
using SchedularrTV.LiveCapture;

// Real subprocess checks: hard-kill only the owner, never its tree, to exercise kernel containment.
if (!OperatingSystem.IsWindows()) return;
string executable = Environment.ProcessPath!;
ProcessStartInfo StartInfo(params string[] arguments)
{
    var info = new ProcessStartInfo(executable)
    {
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true
    };
    foreach (string argument in arguments) info.ArgumentList.Add(argument);
    return info;
}

if (args.Length > 0)
{
    switch (args[0])
    {
        case "sleep":
            await Task.Delay(TimeSpan.FromMinutes(2));
            return;
        case "spawn":
            using (Process child = Process.Start(StartInfo("sleep"))!)
            {
                File.WriteAllText(args[1], child.Id.ToString());
                Console.WriteLine("child launched");
                Console.Error.WriteLine("diagnostic");
                if (args[2] == "wait") await Task.Delay(TimeSpan.FromMinutes(2));
                if (args[2] == "fail") Environment.ExitCode = 7;
            }
            return;
        case "owner":
            using (OwnedProcess child = OwnedProcess.Start(StartInfo("spawn", args[1], "wait")))
            {
                File.WriteAllText(args[1] + ".root", child.Process.Id.ToString());
                await Task.Delay(TimeSpan.FromMinutes(2));
            }
            return;
        case "echo":
            Console.WriteLine(JsonSerializer.Serialize(args.Skip(1)));
            Console.WriteLine(JsonSerializer.Serialize(Environment.GetEnvironmentVariable("SCHEDULARR_PROCESS_CHECK")));
            Console.WriteLine(Environment.CurrentDirectory);
            return;
    }
}

string folder = Path.Combine(Path.GetTempPath(), $"schedularrtv-process-check-{Guid.NewGuid():N}");
Directory.CreateDirectory(folder);
async Task<int> ReadPid(string path)
{
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (true)
    {
        if (File.Exists(path) && int.TryParse(await File.ReadAllTextAsync(path), out int pid)) return pid;
        await Task.Delay(25, limit.Token);
    }
}
async Task Gone(int pid)
{
    try
    {
        using Process process = Process.GetProcessById(pid);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }
    catch (ArgumentException) { }
}
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

try
{
    string[] tricky = ["", "a b", "a\"b", @"C:\folder with spaces\", "日本語", @"slashes\\end"];
    var echoInfo = StartInfo(["echo", .. tricky]);
    echoInfo.Environment["SCHEDULARR_PROCESS_CHECK"] = "inherited ✓";
    echoInfo.WorkingDirectory = folder;
    using (OwnedProcess echo = OwnedProcess.Start(echoInfo))
    {
        Check(JsonSerializer.Deserialize<string[]>((await echo.StandardOutput.ReadLineAsync())!)!.SequenceEqual(tricky), "argv corruption");
        Check(JsonSerializer.Deserialize<string>((await echo.StandardOutput.ReadLineAsync())!) == "inherited ✓", "environment corruption");
        Check(await echo.StandardOutput.ReadLineAsync() == folder, "wrong working directory");
        await echo.Process.WaitForExitAsync();
    }
    Console.WriteLine("PASS arguments, environment, working directory and output");

    using OwnedProcess unrelated = OwnedProcess.Start(StartInfo("sleep"));
    foreach (string mode in new[] { "exit", "fail", "wait" })
    {
        string pidFile = Path.Combine(folder, mode);
        using OwnedProcess root = OwnedProcess.Start(StartInfo("spawn", pidFile, mode));
        int descendant = await ReadPid(pidFile);
        if (mode != "wait") await root.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        root.Stop();
        await Gone(descendant);
        await root.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Check((await root.StandardOutput.ReadToEndAsync()).Contains("child launched"), "lost stdout");
        Check((await root.StandardError.ReadToEndAsync()).Contains("diagnostic"), "lost stderr");
        Console.WriteLine($"PASS cleanup after {mode}, including orphaned child");
    }

    foreach (bool nested in new[] { false, true })
    {
        string pidFile = Path.Combine(folder, $"hard-{nested}");
        using OwnedProcess? outer = nested ? OwnedProcess.Start(StartInfo("owner", pidFile)) : null;
        using Process owner = outer is null ? Process.Start(StartInfo("owner", pidFile))! : outer.Process;
        int descendant = await ReadPid(pidFile);
        int root = await ReadPid(pidFile + ".root");
        owner.Kill(); // Deliberately NOT entireProcessTree.
        await owner.WaitForExitAsync();
        await Gone(root);
        await Gone(descendant);
        Console.WriteLine($"PASS hard-killed owner, nested={nested}");
    }

    foreach (string mode in new[] { "exit", "fail", "timeout", "cancel" })
    {
        string pidFile = Path.Combine(folder, $"generator-{mode}");
        string output = Path.Combine(folder, "output.mp4");
        File.WriteAllText(output, "test fixture");
        using var cancel = new CancellationTokenSource();
        var config = new GeneratedScriptConfig
        {
            Command = executable, WorkingDirectory = folder,
            Timeout = TimeSpan.FromSeconds(mode == "timeout" ? 3 : 20)
        };
        Task<string> run = ExternalPromoGenerator.RunAsync(config,
            ["spawn", pidFile, mode is "timeout" or "cancel" ? "wait" : mode], output, cancel.Token);
        int descendant = await ReadPid(pidFile);
        if (mode == "cancel") cancel.Cancel();
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(25));
            Check(mode == "exit", $"Expected {mode} failure");
        }
        catch (TimeoutException) when (mode == "timeout") { }
        catch (OperationCanceledException) when (mode == "cancel") { }
        catch (InvalidOperationException ex) when (mode == "fail" && ex.Message.Contains("code 7")) { }
        await Gone(descendant);
        Console.WriteLine($"PASS generator {mode}");
    }

    string setupPid = Path.Combine(folder, "setup");
    await ExternalPromoGenerator.RunSetupAsync($"\"{executable}\" spawn \"{setupPid}\" exit",
        folder, TimeSpan.FromSeconds(20), CancellationToken.None);
    await Gone(await ReadPid(setupPid));
    Console.WriteLine("PASS setup command orphan cleanup");

    try
    {
        using OwnedProcess missing = OwnedProcess.Start(new ProcessStartInfo(Path.Combine(folder, "missing.exe"))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        });
        throw new InvalidOperationException("Missing executable unexpectedly started.");
    }
    catch (System.ComponentModel.Win32Exception) { }
    Console.WriteLine("PASS startup failure");

    Check(!unrelated.Process.HasExited, "Cleanup terminated an unrelated task.");
    Console.WriteLine("PASS unrelated task isolation");

    string? edge = args.Contains("--skip-browser") ? null : BrowserLocator.Find(null);
    if (edge is not null)
    {
        await using HeadlessBrowser browser = await HeadlessBrowser.StartAsync(edge, "about:blank", 320, 240,
            CancellationToken.None, captureFrames: false);
        Check((await browser.EvaluateAsync("1 + 1", CancellationToken.None))?.ToString() == "2", "browser CDP failed");
        Console.WriteLine("PASS real browser launch and CDP");
    }
    else
    {
        Console.WriteLine("SKIP real-browser smoke test (explicitly skipped or no browser installed)");
    }
}
finally
{
    Directory.Delete(folder, recursive: true);
}
Console.WriteLine("All process ownership checks passed.");
