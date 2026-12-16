using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModelContextProtocol;

namespace DesktopCommanderLocal;

internal sealed record Workspace(string Name, string Root, string[] Commands);

internal sealed class WorkspaceCatalog
{
    internal sealed record Entry(string Name, string Path, string[]? Commands);
    internal sealed record Configuration(Entry[] Workspaces);
    private readonly Dictionary<string, Workspace> _items = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<Workspace> Items => _items.Values;

    public static WorkspaceCatalog Load(LocalSettings settings) =>
        Validate(settings, Parse(File.ReadAllText(settings.WorkspaceFile)), AppContext.BaseDirectory);

    internal static Entry[] Parse(string json)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true
        };
        var config = JsonSerializer.Deserialize<Configuration>(json, options);
        if (config?.Workspaces is null) throw new InvalidDataException("Expected a workspaces array.");
        if (config.Workspaces.Any(e => e is null)) throw new InvalidDataException("Invalid workspace entry.");
        return config.Workspaces;
    }

    internal static WorkspaceCatalog Validate(LocalSettings settings, Entry[] entries, string serverDirectory)
    {
        var catalog = new WorkspaceCatalog();
        foreach (var entry in entries)
        {
            if (entry is null || !Regex.IsMatch(entry.Name ?? "", @"\A[a-zA-Z0-9_-]{1,64}\z"))
                throw new InvalidDataException("Use a short workspace name with letters, digits, _ or -.");
            var root = WorkspacePaths.ValidateRoot(entry.Path);
            if (Overlaps(root, settings.DataDirectory) || Overlaps(root, serverDirectory) || Overlaps(root, AppContext.BaseDirectory) ||
                catalog.Items.Any(item => Overlaps(item.Root, root)))
                throw new InvalidDataException("Workspace overlaps the application, its settings or another workspace.");
            string[] commands = entry.Commands ?? ["diagnostics"];
            if (commands.Any(c => c is not ("diagnostics" or "build" or "test")) ||
                !catalog._items.TryAdd(entry.Name!, new(entry.Name!, root, commands.Distinct().ToArray())))
                throw new InvalidDataException("Unknown command or duplicate workspace name.");
        }
        return catalog;
    }

    public Workspace Get(string name)
    {
        if (string.IsNullOrEmpty(name) || !_items.TryGetValue(name, out var item))
            throw new McpException("Unknown workspace. Use list_workspaces to see approved names.");
        WorkspacePaths.CheckDirectory(item.Root);
        return item;
    }

    private static bool Overlaps(string first, string second)
    {
        first = Path.TrimEndingDirectorySeparator(first) + '\\';
        second = Path.TrimEndingDirectorySeparator(second) + '\\';
        return first.StartsWith(second, StringComparison.OrdinalIgnoreCase) ||
               second.StartsWith(first, StringComparison.OrdinalIgnoreCase);
    }
}
