using System.Security.Cryptography;
using System.Text;
using ModelContextProtocol;

namespace DesktopCommanderLocal;

internal sealed class WorkspaceFiles(WorkspaceCatalog catalog)
{
    private const int MaxBytes = 256 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Lock _changes = new();

    private static FileStream Open(string path, FileAccess access, FileMode mode = FileMode.Open)
    {
        var file = new FileStream(path, mode, access, access == FileAccess.Read ? FileShare.Read : FileShare.None);
        try
        {
            WorkspacePaths.VerifyHandle(file);
            if (file.Length > MaxBytes) throw new McpException("File exceeds 256 KiB.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static byte[] Encode(string content)
    {
        if (content is null || content.Contains('\0')) throw new McpException("Provide UTF-8 text.");
        var bytes = Utf8.GetBytes(content);
        if (bytes.Length > MaxBytes) throw new McpException("File exceeds 256 KiB.");
        return bytes;
    }

    private static string Version(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static (string Text, string Version, bool Bom) Read(FileStream file, string? expected = null)
    {
        byte[] raw = new byte[file.Length];
        file.ReadExactly(raw);
        string version = Version(raw);
        if (expected is not null && !version.Equals(expected, StringComparison.Ordinal))
            throw new McpException("Version conflict. Read the file again before changing it.");
        bool bom = raw.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        try
        {
            var text = Utf8.GetString(raw.AsSpan(bom ? 3 : 0));
            if (text.Contains('\0')) throw new McpException("Binary files are unsupported.");
            return (text, version, bom);
        }
        catch (DecoderFallbackException) { throw new McpException("Expected UTF-8 text."); }
    }

    public object ReadFile(string workspace, string path)
    {
        using var file = Open(WorkspacePaths.Resolve(catalog.Get(workspace), path), FileAccess.Read);
        var snapshot = Read(file);
        return new { path, content = snapshot.Text, version = snapshot.Version };
    }

    public object Create(string workspace, string path, string content)
    {
        var bytes = Encode(content);
        lock (_changes)
        {
            string full = WorkspacePaths.Resolve(catalog.Get(workspace), path);
            using var file = Open(full, FileAccess.Write, FileMode.CreateNew);
            file.Write(bytes);
            return new { path, version = Version(bytes) };
        }
    }

    public object Edit(string workspace, string path, string content, string expectedVersion)
    {
        if (string.IsNullOrWhiteSpace(expectedVersion)) throw new McpException("A file version is required.");
        var bytes = Encode(content);
        lock (_changes)
        {
            string full = WorkspacePaths.Resolve(catalog.Get(workspace), path);
            // One exclusive handle covers the version comparison and the write.
            using var file = Open(full, FileAccess.ReadWrite);
            var original = Read(file, expectedVersion);
            if (original.Bom) bytes = [.. Encoding.UTF8.Preamble, .. bytes];
            if (bytes.Length > MaxBytes) throw new McpException("File exceeds 256 KiB.");
            file.Position = 0;
            file.Write(bytes);
            file.SetLength(bytes.Length);
            return new { path, version = Version(bytes) };
        }
    }

    public object Move(string workspace, string path, string destination, string expectedVersion)
    {
        if (string.IsNullOrWhiteSpace(expectedVersion)) throw new McpException("A file version is required.");
        lock (_changes)
        {
            var item = catalog.Get(workspace);
            string from = WorkspacePaths.Resolve(item, path);
            string to = WorkspacePaths.Resolve(item, destination);
            using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Delete);
            WorkspacePaths.VerifyHandle(source);
            if (source.Length > MaxBytes) throw new McpException("File exceeds 256 KiB.");
            Read(source, expectedVersion);
            File.Move(from, to, overwrite: false);
            return new { path = destination, version = expectedVersion };
        }
    }

    public object CreateDirectory(string workspace, string path)
    {
        lock (_changes)
        {
            Directory.CreateDirectory(WorkspacePaths.Resolve(catalog.Get(workspace), path));
            return new { path };
        }
    }

    private static IEnumerable<(string Relative, bool Folder)> Children(Workspace item, string path)
    {
        string parent = WorkspacePaths.Resolve(item, path, allowRoot: true);
        foreach (var child in Directory.EnumerateFileSystemEntries(parent))
        {
            string relative = Path.GetRelativePath(item.Root, child).Replace('\\', '/');
            bool folder;
            try
            {
                WorkspacePaths.Resolve(item, relative);
                folder = Directory.Exists(child);
            }
            catch (Exception ex) when (ex is McpException or IOException or UnauthorizedAccessException) { continue; }
            yield return (relative, folder);
        }
    }

    public object List(string workspace, string path, int offset)
    {
        if (offset is < 0 or > 100000) throw new McpException("Invalid offset.");
        var page = Children(catalog.Get(workspace), path).Skip(offset).Take(201)
            .Select(c => new { path = c.Relative, directory = c.Folder }).ToArray();
        return new { entries = page.Take(200).ToArray(), hasMore = page.Length > 200 };
    }

    public object Search(string workspace, string query, string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(query) || query.Length > 256) throw new McpException("Use a literal query of 1–256 characters.");
        var item = catalog.Get(workspace);
        var pending = new Stack<string>();
        pending.Push(path);
        var matches = new List<object>();
        int visited = 0, skipped = 0;
        long bytes = 0;
        while (pending.TryPop(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var child in Children(item, folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++visited > 3000 || bytes >= 8 * 1024 * 1024 || matches.Count >= 100)
                    return new { matches, skipped, truncated = true };
                if (Path.GetFileName(child.Relative).Contains(query, StringComparison.OrdinalIgnoreCase))
                    matches.Add(new { path = child.Relative, line = 0 });
                if (child.Folder)
                {
                    pending.Push(child.Relative);
                    continue;
                }
                try
                {
                    using var file = Open(WorkspacePaths.Resolve(item, child.Relative), FileAccess.Read);
                    bytes += file.Length;
                    using var reader = new StringReader(Read(file).Text);
                    int lineNumber = 0;
                    while (matches.Count < 100 && reader.ReadLine() is { } line)
                    {
                        lineNumber++;
                        int index = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                        if (index < 0) continue;
                        int start = Math.Max(0, index - 40);
                        matches.Add(new { path = child.Relative, line = lineNumber, text = line.Substring(start, Math.Min(320, line.Length - start)) });
                    }
                    if (matches.Count >= 100) return new { matches, skipped, truncated = true };
                }
                catch (Exception ex) when (ex is IOException or McpException or UnauthorizedAccessException) { skipped++; }
            }
        }
        return new { matches, skipped, truncated = false };
    }
}
