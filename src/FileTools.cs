using System.ComponentModel;
using ModelContextProtocol.Server;

namespace DesktopCommanderLocal;

internal sealed class FileTools(WorkspaceCatalog catalog, WorkspaceFiles files)
{
    [McpServerTool(Name = "list_workspaces", ReadOnly = true, OpenWorld = false)]
    [Description("List approved workspace names and enabled commands. Use only these names and workspace-relative paths.")]
    public object Workspaces() =>
        new { workspaces = catalog.Items.Select(w => new { name = w.Name, commands = w.Commands }).ToArray() };

    [McpServerTool(Name = "list_directory", ReadOnly = true, OpenWorld = false)]
    [Description("List up to 200 children of a relative directory. Use '.' for the root and advance offset by 200 if hasMore.")]
    public object List(string workspace, string path = ".", int offset = 0) => files.List(workspace, path, offset);

    [McpServerTool(Name = "search_files", ReadOnly = true, OpenWorld = false)]
    [Description("Search names and UTF-8 file lines below a directory for literal, case-insensitive text. Line zero indicates a name match. Bounded to 100 results.")]
    public object Search(string workspace, string query, CancellationToken cancellationToken, string path = ".") =>
        files.Search(workspace, query, path, cancellationToken);

    [McpServerTool(Name = "read_file", ReadOnly = true, OpenWorld = false)]
    [Description("Read a UTF-8 text file up to 256 KiB and get its version for edits or moves.")]
    public object Read(string workspace, string path) => files.ReadFile(workspace, path);

    [McpServerTool(Name = "create_directory", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Create a directory in an existing parent directory.")]
    public object MakeDirectory(string workspace, string path) => files.CreateDirectory(workspace, path);

    [McpServerTool(Name = "create_file", Destructive = false, OpenWorld = false)]
    [Description("Create a new UTF-8 file up to 256 KiB. Existing files cannot be overwritten.")]
    public object Create(string workspace, string path, string content) => files.Create(workspace, path, content);

    [McpServerTool(Name = "edit_file", Destructive = true, OpenWorld = false)]
    [Description("Replace a UTF-8 file with the complete new content. Provide the version returned by read_file as expectedVersion.")]
    public object Edit(string workspace, string path, string content, string expectedVersion) =>
        files.Edit(workspace, path, content, expectedVersion);

    [McpServerTool(Name = "move_file", Destructive = true, OpenWorld = false)]
    [Description("Rename or move a text file within its workspace without overwriting. Provide the version returned by read_file.")]
    public object Move(string workspace, string path, string destination, string expectedVersion) =>
        files.Move(workspace, path, destination, expectedVersion);
}
