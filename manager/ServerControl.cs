global using System.IO;
global using DesktopCommanderLocal;
global using Entry = DesktopCommanderLocal.WorkspaceCatalog.Entry;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;

namespace CommanderManager;

internal enum Profile { Local, Demo, Service }
internal record ServerState(int? Pid = null, bool Conflict = false)
{
    public bool Running => Pid.HasValue && !Conflict;
}

internal sealed class ServerControl
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _executable;
    private string _snapshot = "";
    public string Root { get; }
    public LocalSettings Settings { get; private set; }
    public Profile Mode { get; }
    public string Endpoint => $"http://127.0.0.1:{Settings.Port}/mcp";
    public Entry[] Entries { get; private set; } = [];
    public string ProfileName => Mode switch
    {
        Profile.Service => "Windows Service",
        Profile.Demo => "Demo",
        _ => "Local session"
    };

    public ServerControl(string root, Profile mode, LocalSettings? testSettings = null)
    {
        Root = root;
        Mode = mode;
        Settings = testSettings ?? mode switch
        {
            Profile.Service => LocalSettings.Parse(["--service"]).Settings,
            Profile.Demo => new LocalSettings(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DesktopCommanderLocalDemo"), 19999, false),
            _ => LocalSettings.Parse([]).Settings
        };
        _executable = mode == Profile.Service
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), LocalSettings.ServiceName, "DesktopCommanderLocal.exe")
            : Path.Combine(root, "artifacts", "publish", "DesktopCommanderLocal.exe");
        if (!File.Exists(_executable)) throw new FileNotFoundException("Server not found. Run scripts\\Build.ps1 first.", _executable);
        if (!Settings.Service) Settings.Initialize();
        Reload();
    }

    public void Reload()
    {
        var contents = File.ReadAllText(Settings.WorkspaceFile);
        Entries = WorkspaceCatalog.Parse(contents);
        _snapshot = contents;
    }

    public void Validate(Entry[] entries) =>
        WorkspaceCatalog.Validate(Settings, entries, Path.GetDirectoryName(_executable)!);

    private static void WriteAtomically(string path, string contents)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, contents);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public void Save(Entry[] entries)
    {
        Validate(entries);
        if (_snapshot != File.ReadAllText(Settings.WorkspaceFile))
            throw new InvalidOperationException("The workspace list changed elsewhere. Refresh before editing.");
        var contents = JsonSerializer.Serialize(new WorkspaceCatalog.Configuration(entries), Json) + "\n";
        WriteAtomically(Settings.WorkspaceFile, contents);
        _snapshot = contents;
        Entries = entries;
    }

    public void ChangeEndpoint(int port, string originalHosts, string editedHosts)
    {
        bool changePort = port != Settings.Port;
        if (changePort)
        {
            if (Mode != Profile.Local || port is < 1 or > 65535) throw new InvalidOperationException("Invalid local port.");
            if (State().Running) throw new InvalidOperationException("Stop the server before changing its port.");
            if (Listener.Owner(port) is not null) throw new InvalidOperationException($"Port {port} is in use. Choose a different port.");
        }
        Settings.Hosts.SaveEditor(originalHosts, editedHosts);
        if (changePort)
        {
            WriteAtomically(Settings.PortFile, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Settings = Settings with { Port = port };
        }
    }

    public ServerState State()
    {
        int? owner = Listener.Owner(Settings.Port);
        if (owner is null) return new();
        try
        {
            using var p = Process.GetProcessById(owner.Value);
            return new(owner, !string.Equals(p.MainModule?.FileName, _executable, StringComparison.OrdinalIgnoreCase));
        }
        catch (ArgumentException) { return new(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(owner, true);
        }
    }

    public async Task StartAsync()
    {
        var state = State();
        if (state.Running) return;
        if (state.Conflict) throw new InvalidOperationException($"Another application owns port {Settings.Port}.");
        _ = WorkspaceCatalog.Validate(Settings, WorkspaceCatalog.Parse(File.ReadAllText(Settings.WorkspaceFile)),
            Path.GetDirectoryName(_executable)!);
        _ = Settings.ReadToken();
        if (Settings.Service)
        {
            using var service = new ServiceController(LocalSettings.ServiceName);
            service.Start();
            await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15)));
        }
        using var process = Settings.Service ? null : Process.Start(new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_executable)!,
            ArgumentList = { "serve", "--port", Settings.Port.ToString(), "--data", Settings.DataDirectory }
        });
        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(120);
            if (process is { HasExited: true })
                throw new InvalidOperationException("Server exited during startup. Check the workspace paths, token and port.");
            state = State();
            if (state.Running && (process is null || state.Pid == process.Id)) return;
        }
        throw new System.TimeoutException("The server did not start within 12 seconds.");
    }

    public async Task StopAsync()
    {
        var state = State();
        if (!state.Running) return;
        if (Settings.Service)
        {
            using var service = new ServiceController(LocalSettings.ServiceName);
            service.Stop();
            await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20)));
            return;
        }
        using var process = Process.GetProcessById(state.Pid!.Value);
        await using var pipe = new NamedPipeClientStream(".", $"DesktopCommanderLocal.{Settings.Port}.stop",
            PipeDirection.Out, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        await pipe.ConnectAsync(3000);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }

    public async Task<int> CheckAsync()
    {
        // Never send a local credential to an arbitrary process, proxy, or redirect.
        if (!State().Running) throw new InvalidOperationException("Start this server before testing its connection.");
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(5),
            MaxResponseContentBufferSize = 1024 * 1024
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Settings.ReadToken());
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        client.DefaultRequestHeaders.Add("MCP-Protocol-Version", "2025-11-25");
        const string body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";
        using var response = await client.PostAsync(Endpoint, new StringContent(body, Encoding.UTF8, "application/json"));
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Token rejected. Check that the server uses this profile.");
        response.EnsureSuccessStatusCode();
        string text = await response.Content.ReadAsStringAsync();
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            text = text.Split('\n').First(line => line.StartsWith("data:", StringComparison.Ordinal))[5..].Trim();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength();
    }
}

// Consult the Windows IPv4 owner table before sending a bearer or stop signal.
internal static class Listener
{
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);

    public static int? Owner(int port)
    {
        const int ipv4 = 2, listenersWithPid = 3, rowBytes = 24, insufficientBuffer = 122;
        int bytes = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref bytes, false, ipv4, listenersWithPid, 0);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var data = Marshal.AllocHGlobal(bytes);
            try
            {
                uint status = GetExtendedTcpTable(data, ref bytes, false, ipv4, listenersWithPid, 0);
                if (status == insufficientBuffer) continue;
                if (status != 0) throw new System.ComponentModel.Win32Exception((int)status);
                int rows = Marshal.ReadInt32(data);
                for (int i = 0; i < rows; i++)
                {
                    int offset = 4 + i * rowBytes;
                    int local = Marshal.ReadInt32(data, offset + 4);
                    int bound = (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(data, offset + 8));
                    if (bound == port && local is 0 or 0x0100007f)
                        return Marshal.ReadInt32(data, offset + 20);
                }
                return null;
            }
            finally { Marshal.FreeHGlobal(data); }
        }
        throw new IOException("Could not check the listening port. Try again.");
    }
}
