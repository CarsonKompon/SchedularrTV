using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SchedularrTV.Core.Platform;

/// <summary>
/// A task's process tree. On Windows the kernel assigns the process to a private kill-on-close job
/// atomically at creation, before any child code runs. Only the owner holds the job handle.
/// Disposing the task, or forcibly terminating its owner, ends even orphaned descendants.
/// </summary>
public sealed class OwnedProcess : IDisposable
{
    private SafeFileHandle? _job;
    public Process Process { get; }
    public StreamReader StandardOutput { get; }
    public StreamReader StandardError { get; }

    private OwnedProcess(Process process, StreamReader stdout, StreamReader stderr, SafeFileHandle? job)
    {
        Process = process;
        StandardOutput = stdout;
        StandardError = stderr;
        _job = job;
    }

    public static OwnedProcess Start(ProcessStartInfo info)
    {
        if (info.UseShellExecute || !info.RedirectStandardOutput || !info.RedirectStandardError || info.RedirectStandardInput)
            throw new ArgumentException("Owned processes require redirected output/error, no redirected input, and UseShellExecute=false.", nameof(info));

        if (!OperatingSystem.IsWindows())
        {
            Process process = Process.Start(info) ?? throw new InvalidOperationException($"Couldn't start {info.FileName}.");
            return new(process, process.StandardOutput, process.StandardError, null);
        }

        return StartWindows(info);
    }

    /// <summary>End remaining descendants even if the original process has already exited.</summary>
    public void Stop()
    {
        if (OperatingSystem.IsWindows())
        {
            Interlocked.Exchange(ref _job, null)?.Dispose();
        }
        else
        {
            try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
    }

    public void Dispose()
    {
        Stop();
        StandardOutput.Dispose();
        StandardError.Dispose();
        Process.Dispose();
    }

    public static async Task ReadLinesAsync(StreamReader reader, Action<string?> receive)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line) receive(line);
    }

    private static OwnedProcess StartWindows(ProcessStartInfo info)
    {
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        SafeFileHandle? job = null;
        Process? process = null;
        IntPtr attributes = IntPtr.Zero, handles = IntPtr.Zero, jobs = IntPtr.Zero, environment = IntPtr.Zero;
        bool initialized = false;
        ProcessInformation child = default;
        try
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = 0x2000 } };
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            nuint size = 0;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
            attributes = Marshal.AllocHGlobal(checked((int)size));
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            initialized = true;
            handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
            Marshal.WriteIntPtr(handles, 0, input.ClientSafePipeHandle.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, output.ClientSafePipeHandle.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, error.ClientSafePipeHandle.DangerousGetHandle());
            jobs = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(jobs, job.DangerousGetHandle());
            // HANDLE_LIST prevents unrelated inheritable handles (especially another task's pipes) leaking.
            if (!UpdateProcThreadAttribute(attributes, 0, 0x20002, handles, (nuint)(3 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero)
                || !UpdateProcThreadAttribute(attributes, 0, 0x2000D, jobs, (nuint)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var startup = new StartupInfoEx
            {
                Info = new StartupInfo
                {
                    Size = Marshal.SizeOf<StartupInfoEx>(), Flags = 0x100,
                    Input = input.ClientSafePipeHandle.DangerousGetHandle(),
                    Output = output.ClientSafePipeHandle.DangerousGetHandle(),
                    Error = error.ClientSafePipeHandle.DangerousGetHandle()
                },
                Attributes = attributes
            };
            string args = info.ArgumentList.Count > 0 ? string.Join(" ", info.ArgumentList.Select(Quote)) : info.Arguments;
            var command = new StringBuilder(Quote(info.FileName) + " " + args);
            string variables = string.Join('\0', info.Environment.Where(pair => pair.Value is not null)
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => $"{pair.Key}={pair.Value}")) + "\0\0";
            environment = Marshal.StringToHGlobalUni(variables);
            // Suspended only to acquire a stable managed process handle before a very short-lived child exits.
            // JOB_LIST, rather than post-start assignment, also covers the owner dying during this call.
            uint flags = 0x80000 | 0x400 | 0x4;
            if (info.CreateNoWindow) flags |= 0x08000000;
            if (!CreateProcess(null, command, IntPtr.Zero, IntPtr.Zero, true, flags, environment,
                    string.IsNullOrEmpty(info.WorkingDirectory) ? null : info.WorkingDirectory, ref startup, out child))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Couldn't start contained process '{info.FileName}'.");
            process = Process.GetProcessById(child.Id);
            _ = process.Handle;
            input.DisposeLocalCopyOfClientHandle();
            output.DisposeLocalCopyOfClientHandle();
            error.DisposeLocalCopyOfClientHandle();
            input.Dispose(); // EOF on stdin.
            if (ResumeThread(child.Thread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
            return new OwnedProcess(process,
                new StreamReader(output, info.StandardOutputEncoding ?? Console.OutputEncoding),
                new StreamReader(error, info.StandardErrorEncoding ?? Console.OutputEncoding), job);
        }
        catch
        {
            job?.Dispose();
            process?.Dispose();
            output.Dispose();
            error.Dispose();
            throw;
        }
        finally
        {
            if (child.Thread != IntPtr.Zero) CloseHandle(child.Thread);
            if (child.Process != IntPtr.Zero) CloseHandle(child.Process);
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(jobs);
            Marshal.FreeHGlobal(environment);
        }
    }

    // Windows argv quoting: backslashes are special only before a quote or the closing quote.
    private static string Quote(string value)
    {
        // Match ProcessStartInfo: unnecessary quotes around switches change cmd.exe's /c parsing.
        if (value.Length > 0 && !value.Any(char.IsWhiteSpace) && !value.Contains('"')) return value;
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            result.Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx { public StartupInfo Info; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr Process, Thread; public int Id, ThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, uint flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nuint attribute, IntPtr value, nuint size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string? application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
        bool inherit, uint flags, IntPtr environment, string? directory, ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
