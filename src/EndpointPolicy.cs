using Microsoft.Extensions.Primitives;

namespace DesktopCommanderLocal;

/// <summary>Only trust the HTTP Host and Origin pair. Forwarded headers never confer access.</summary>
internal sealed class EndpointPolicy(LocalSettings settings)
{
    private readonly string[] _localHosts = [$"127.0.0.1:{settings.Port}", $"localhost:{settings.Port}"];
    private readonly HostAllowlist _hosts = new(settings);
    private sealed record Snapshot(string Text, HashSet<string> Names);
    private volatile Snapshot _last = new("", new(StringComparer.OrdinalIgnoreCase));

    private bool IsAllowed(string name)
    {
        // Read the current policy on every proxy request. Cache parsing, never an authorization decision.
        try
        {
            string text = _hosts.ReadText();
            var snapshot = _last;
            if (text != snapshot.Text)
            {
                snapshot = new(text, new(HostAllowlist.Parse(text), StringComparer.OrdinalIgnoreCase));
                _last = snapshot;
            }
            return snapshot.Names.Contains(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    public string? RejectReason(string? host, StringValues origin)
    {
        const string badHost = "Unrecognized MCP host.";
        const string badOrigin = "Unrecognized MCP origin.";
        if (string.IsNullOrEmpty(host)) return badHost;
        if (_localHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
            return origin.Count == 0 || (origin.Count == 1 && _localHosts.Any(h =>
                string.Equals(origin[0], "http://" + h, StringComparison.OrdinalIgnoreCase))) ? null : badOrigin;

        string name = host.EndsWith(":443", StringComparison.Ordinal) ? host[..^4] : host;
        if (!IsAllowed(name)) return badHost;
        if (origin.Count == 0) return null;
        string expected = "https://" + name;
        return origin.Count == 1 &&
            (string.Equals(origin[0], expected, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(origin[0], expected + ":443", StringComparison.OrdinalIgnoreCase))
            ? null : badOrigin;
    }
}
