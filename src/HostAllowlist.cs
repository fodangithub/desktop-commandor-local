namespace DesktopCommanderLocal;

/// <summary>One exact HTTPS proxy hostname per line. Existing single-host profiles are already valid.</summary>
internal sealed class HostAllowlist(LocalSettings settings)
{
    private readonly string _path = Path.Combine(settings.DataDirectory, "proxy-host.txt");

    public string ReadText()
    {
        try
        {
            // A replacement may occur while this request reads the previous complete file.
            using var stream = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException) { return ""; }
        catch (DirectoryNotFoundException) { return ""; }
    }

    public static string[] Parse(string text) =>
        Normalize(text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    private static string[] Normalize(IEnumerable<string> hosts)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int position = 0;
        foreach (string input in hosts)
        {
            position++;
            string host = input.Trim();
            if (host.Length is 0 or > 253 || !host.Contains('.') || Uri.CheckHostName(host) != UriHostNameType.Dns ||
                host.Split('.').Any(label => label.Length is 0 or > 63 || label.StartsWith('-') || label.EndsWith('-') ||
                    label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
                throw new InvalidDataException($"Host {position} must be an exact DNS name without a scheme, port, path or wildcard.");
            if (seen.Add(host)) result.Add(host.ToLowerInvariant());
        }
        return result.ToArray();
    }

    public void SaveEditor(string originalText, string editedText)
    {
        string[] hosts = Parse(editedText);
        Update(current =>
        {
            if (current != originalText)
                throw new InvalidOperationException("The host list changed elsewhere. Cancel and reopen Settings to load it.");
            return hosts;
        });
    }

    public string[] Edit(string operation, string[] arguments)
    {
        string[] requested = Normalize(arguments);
        return Update(current => operation switch
        {
            "add" => Parse(current).Union(requested, StringComparer.OrdinalIgnoreCase).ToArray(),
            "remove" => Parse(current).Except(requested, StringComparer.OrdinalIgnoreCase).ToArray(),
            "set" => requested,
            "clear" => [],
            _ => throw new ArgumentException("Unknown host operation.")
        });
    }

    private string[] Update(Func<string, string[]> change)
    {
        if (!settings.Service) Directory.CreateDirectory(settings.DataDirectory);
        // Serialize read-modify-write operations across the GUI and CLI, without locking readers.
        using var guard = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        string current = ReadText();
        var hosts = change(current);
        string next = string.Join(Environment.NewLine, hosts);
        if (next == current) return hosts;
        string temp = _path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, next);
            File.Move(temp, _path, overwrite: true);
        }
        finally { File.Delete(temp); }
        return hosts;
    }
}
