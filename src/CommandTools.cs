using System.ComponentModel;
using ModelContextProtocol.Server;

namespace DesktopCommanderLocal;

internal sealed class CommandTools(WorkspaceCatalog catalog, JobManager jobs)
{
    [McpServerTool(Name = "start_command", Destructive = true, OpenWorld = true)]
    [Description("Start one locally approved command by name (diagnostics, build or test). No shell text, extra arguments or working directory. Builds/tests execute code from the project.")]
    public object Start(string workspace, string command) => jobs.Start(catalog.Get(workspace), command);

    [McpServerTool(Name = "list_jobs", ReadOnly = true, OpenWorld = false)]
    [Description("List running and recent jobs started by this server.")]
    public object List() => jobs.List();

    [McpServerTool(Name = "read_job", ReadOnly = true, OpenWorld = false)]
    [Description("Read job status, exit code and combined output. Start at offset 0. Pass nextOffset to poll. If truncated, earlier output has expired.")]
    public object Read(string jobId, long offset = 0) => jobs.Read(jobId, offset);

    [McpServerTool(Name = "cancel_job", Destructive = true, OpenWorld = false)]
    [Description("Request cancellation of a job started by this server. Check its final status with read_job.")]
    public object Cancel(string jobId) => jobs.Cancel(jobId);
}
