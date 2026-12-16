using System.Diagnostics;
using System.Text;
using ModelContextProtocol;

namespace DesktopCommanderLocal;

internal sealed class JobManager : IHostedService
{
    private readonly Lock _gate = new();
    private readonly List<CommandJob> _jobs = [];
    private bool _stopping;

    public object Start(Workspace workspace, string command)
    {
        if (!workspace.Commands.Contains(command, StringComparer.Ordinal))
            throw new McpException("Command not enabled for this workspace.");
        lock (_gate)
        {
            if (_stopping || _jobs.Count(j => !j.Completion.IsCompleted) >= 2)
                throw new McpException("No free job slot. Try again later.");
            if (_jobs.Count >= 32)
            {
                int index = _jobs.FindIndex(j => j.Completion.IsCompleted);
                _jobs[index].Dispose();
                _jobs.RemoveAt(index);
            }
            var job = new CommandJob(workspace, command);
            _jobs.Add(job);
            return job.Summary();
        }
    }

    public object List()
    {
        lock (_gate) return new { jobs = _jobs.Select(job => job.Summary()).ToArray() };
    }

    public object Read(string id, long offset)
    {
        lock (_gate) return Find(id).Read(offset);
    }

    public object Cancel(string id)
    {
        lock (_gate)
        {
            var job = Find(id);
            job.Cancel();
            return job.Summary();
        }
    }

    private CommandJob Find(string id) =>
        _jobs.FirstOrDefault(job => job.Id == id) ?? throw new McpException("Unknown job ID.");

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        CommandJob[] jobs;
        lock (_gate)
        {
            _stopping = true;
            jobs = _jobs.ToArray();
            foreach (var job in jobs) job.Cancel();
        }
        await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(cancellationToken);
        lock (_gate)
        {
            _jobs.Clear();
            foreach (var job in jobs) job.Dispose();
        }
    }
}

internal sealed class CommandJob : IDisposable
{
    private const int MaxOutput = 128 * 1024;
    private readonly StringBuilder _output = new();
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly string _workspace;
    private readonly string _command;
    private string _status = "running";
    private int? _exitCode;
    private long _discarded;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public Task Completion { get; }

    public CommandJob(Workspace workspace, string command)
    {
        _workspace = workspace.Name;
        _command = command;
        Completion = RunAsync(StartInfo(workspace, command));
    }

    public object Summary()
    {
        lock (_gate) return new { jobId = Id, workspace = _workspace, command = _command, status = _status, exitCode = _exitCode };
    }

    public object Read(long offset)
    {
        lock (_gate)
        {
            long end = _discarded + _output.Length;
            if (offset < 0 || offset > end) throw new McpException("Invalid output offset.");
            int start = (int)Math.Max(0, offset - _discarded);
            int count = Math.Min(_output.Length - start, 16384);
            return new
            {
                jobId = Id,
                status = _status,
                exitCode = _exitCode,
                output = _output.ToString(start, count),
                nextOffset = _discarded + start + count,
                truncated = offset < _discarded,
                hasMore = start + count < _output.Length
            };
        }
    }

    public void Cancel() => _cancel.Cancel();
    public void Dispose() => _cancel.Dispose();

    private static ProcessStartInfo StartInfo(Workspace workspace, string command)
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var start = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workspace.Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // Avoid passing arbitrary parent environment variables to build and test code.
        start.Environment.Clear();
        foreach (string name in new[] { "SystemRoot", "SystemDrive", "ComSpec", "PATH", "PATHEXT", "OS",
                 "ProgramFiles", "ProgramFiles(x86)", "ProgramData", "ProgramW6432", "TEMP", "TMP",
                 "USERPROFILE", "LOCALAPPDATA", "APPDATA", "HOMEDRIVE", "HOMEPATH", "PROCESSOR_ARCHITECTURE" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
                start.Environment[name] = value;
        }
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";

        switch (command)
        {
            case "diagnostics":
                start.WorkingDirectory = Environment.SystemDirectory;
                start.FileName = Path.Combine(programs, "PowerShell", "7", "pwsh.exe");
                if (!File.Exists(start.FileName))
                    start.FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                start.ArgumentList.Add("-NoProfile");
                start.ArgumentList.Add("-NonInteractive");
                start.ArgumentList.Add("-Command");
                start.ArgumentList.Add("'PowerShell ' + $PSVersionTable.PSVersion.ToString(); [Environment]::OSVersion.VersionString");
                break;
            case "build":
            case "test":
                start.FileName = Path.Combine(programs, "dotnet", "dotnet.exe");
                start.ArgumentList.Add(command);
                start.ArgumentList.Add("--no-restore");
                start.ArgumentList.Add("--nologo");
                start.ArgumentList.Add("--disable-build-servers");
                break;
            default:
                throw new McpException("Unknown command.");
        }
        return start;
    }

    private async Task RunAsync(ProcessStartInfo start)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, _cancel.Token);
        using var process = new Process { StartInfo = start };
        bool started = false;
        try
        {
            started = process.Start();
            if (!started) throw new InvalidOperationException("Could not start process.");
            process.StandardInput.Close();
            var token = linked.Token;
            // A pipe read can remain pending until the writer exits. Kill the
            // process tree on cancellation before waiting for the pumps to drain.
            using var termination = token.Register(() => Terminate(process));
            await Task.WhenAll(
                PumpAsync(process.StandardOutput, token),
                PumpAsync(process.StandardError, token),
                process.WaitForExitAsync(token));
            token.ThrowIfCancellationRequested();
            Finish(process.ExitCode == 0 ? "succeeded" : "failed", process.ExitCode);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (started && !process.HasExited && Terminate(process))
                await process.WaitForExitAsync();
            if (linked.IsCancellationRequested)
                Finish(_cancel.IsCancellationRequested ? "cancelled" : "timed_out", null);
            else
            {
                Append("\nUnable to run command. Check local installation and workspace permissions.\n");
                Finish("failed", null);
            }
        }
    }

    private bool Terminate(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            if (process.HasExited) return true;
            Append("\nCould not confirm job cleanup.\n");
            return false;
        }
    }

    private void Finish(string status, int? code)
    {
        lock (_gate) (_status, _exitCode) = (status, code);
    }

    private async Task PumpAsync(StreamReader reader, CancellationToken token)
    {
        char[] buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
            Append(buffer.AsSpan(0, count));
    }

    private void Append(ReadOnlySpan<char> text)
    {
        lock (_gate)
        {
            _output.Append(text);
            if (_output.Length > MaxOutput)
            {
                int excess = _output.Length - MaxOutput;
                _output.Remove(0, excess);
                _discarded += excess;
            }
        }
    }
}
