using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CommanderManager;

public partial class MainWindow : Window
{
    private readonly ServerControl _server;
    private readonly DispatcherTimer _monitor = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(15) };
    private ServerState? _state;
    private bool _working;

    private sealed record Row(int Index, string Name, string Path, string Permissions);

    internal static string Caption(Profile profile) => profile switch
    {
        Profile.Demo => "Desktop Commander • Demo",
        Profile.Service => "Desktop Commander • Windows Service",
        _ => "Desktop Commander"
    };

    internal MainWindow(ServerControl server)
    {
        _server = server;
        InitializeComponent();
        Title = Caption(_server.Mode);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        ProfileText.Text = _server.Mode switch
        {
            Profile.Demo => "Demo MCP server",
            Profile.Service => "MCP server  /  Windows Service",
            _ => "Local MCP server"
        };
        ThemeGlyph.Text = ManagerApp.Dark ? "\uE706" : "\uE708";
        FolderButton.ToolTip = _server.Settings.DataDirectory;
        RenderRows();
        _hide.Tick += (_, _) => HideToken();
        _monitor.Tick += (_, _) =>
        {
            if (!_working) Try(UpdateStatus);
        };
        Deactivated += (_, _) => HideToken();
        Closing += (_, e) =>
        {
            if (_working) { e.Cancel = true; Message("Wait for the current action to finish."); }
        };
        Closed += (_, _) => { _monitor.Stop(); HideToken(); };
        Loaded += (_, _) =>
        {
            Try(UpdateStatus);
            _monitor.Start();
        };
    }

    private void RenderRows()
    {
        Endpoint.Text = _server.Endpoint;
        var entries = _server.Entries;
        CountLabel.Text = entries.Length.ToString();
        EmptyState.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Workspaces.ItemsSource = entries.Select((entry, i) =>
        {
            string[] commands = entry.Commands ?? ["diagnostics"];
            string permissions = commands.Length == 0 ? "Files only" : "Files  ·  " +
                string.Join("  ·  ", commands.Select(c => c switch { "build" => "Build", "test" => "Test", _ => "Diagnostics" }));
            return new Row(i, entry.Name, entry.Path, permissions);
        }).ToArray();
    }

    internal void UpdateStatus()
    {
        var state = _server.State();
        Endpoint.Text = _server.Endpoint;
        if (_state == state) return;
        _state = state;
        StatusLabel.Text = state.Conflict ? "Port busy" : state.Running ? "Running" : "Stopped";
        StatusLabel.SetResourceReference(ForegroundProperty, state.Conflict ? "KbDangerBrush" : state.Running ? "KbSuccessBrush" : "KbSubtleTextBrush");
        StatusBadge.SetResourceReference(Border.BackgroundProperty, state.Conflict ? "KbDangerBackgroundBrush" :
            state.Running ? "KbSuccessBackgroundBrush" : "KbHoverBrush");
        ProcessText.Text = $"{_server.ProfileName}  ·  Loopback only" + (state.Running ? $"  ·  PID {state.Pid}" : "");
        PowerButton.IsEnabled = !state.Conflict;
        PowerLabel.Text = state.Running ? "Stop server" : "Start server";
        AutomationProperties.SetName(PowerButton, PowerLabel.Text);
        PowerGlyph.Text = state.Running ? "\uE71A" : "\uE768";
        PowerButton.Style = (Style)FindResource(state.Running ? "FbFlatButton" : "FbAccentButton");
        PowerButton.SetResourceReference(ForegroundProperty, state.Running ? "KbDangerBrush" : "KbAccentForegroundBrush");
        RestartButton.Visibility = state.Running ? Visibility.Visible : Visibility.Collapsed;
        CheckButton.IsEnabled = state.Running;
        if (state.Conflict) Message($"Port {_server.Settings.Port} is in use by another application. No token was sent.", true);
        else Message(state.Running ? "Server is running. Closing this window leaves it running." : "Start the server to accept MCP requests.");
    }

    private void Message(string text, bool error = false, bool success = false)
    {
        MessageText.Text = text;
        MessageGlyph.Text = error ? "\uE783" : success ? "\uE73E" : "\uE946";
        string brush = error ? "KbDangerBrush" : success ? "KbSuccessBrush" : "KbSubtleTextBrush";
        MessageGlyph.SetResourceReference(ForegroundProperty, brush);
        MessageText.SetResourceReference(ForegroundProperty, brush);
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { Message(ex.GetBaseException().Message, true); }
    }

    private async Task RunAsync(string progress, Func<Task<string>> action)
    {
        if (_working) return;
        _working = true;
        Panel.IsEnabled = false;
        HideToken();
        Message(progress);
        try
        {
            var result = await action();
            UpdateStatus();
            Message(result, success: true);
        }
        catch (Exception ex)
        {
            Try(UpdateStatus);
            Message(ex.GetBaseException().Message, error: true);
        }
        finally
        {
            _working = false;
            Panel.IsEnabled = true;
        }
    }

    private async void ToggleServer(object sender, RoutedEventArgs e)
    {
        bool stop = _state?.Running == true;
        await RunAsync(stop ? "Stopping server…" : "Starting server…", async () =>
        {
            if (stop)
            {
                await _server.StopAsync();
                return "Server stopped.";
            }
            _server.Reload();
            RenderRows();
            await _server.StartAsync();
            return await VerifyAsync();
        });
    }

    private async Task<string> VerifyAsync() =>
        $"Connection verified. The token was accepted and {await _server.CheckAsync()} MCP tools are available.";

    private async void CheckConnection(object sender, RoutedEventArgs e) =>
        await RunAsync("Checking authentication and tool discovery…", VerifyAsync);

    private async void Restart(object sender, RoutedEventArgs e) =>
        await RunAsync("Restarting server…", async () =>
        {
            _server.Reload();
            _server.Validate(_server.Entries);
            RenderRows();
            await _server.StopAsync();
            await _server.StartAsync();
            return await VerifyAsync();
        });

    private void CopyUrl(object sender, RoutedEventArgs e) => Try(() =>
    {
        Clipboard.SetText(_server.Endpoint);
        Message("MCP endpoint copied.", success: true);
    });

    private void CopyToken(object sender, RoutedEventArgs e) => Try(() =>
    {
        Clipboard.SetText(_server.Settings.ReadToken());
        HideToken();
        Message("Token copied. Clear your clipboard after configuring the client.", success: true);
    });

    private void HideToken()
    {
        _hide.Stop();
        TokenText.Text = "••••••••••••••••••••";
        RevealGlyph.Text = "\uE7B3";
        RevealButton.ToolTip = "Show for 15 seconds";
    }

    private void ToggleToken(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (_hide.IsEnabled) { HideToken(); return; }
        TokenText.Text = _server.Settings.ReadToken();
        RevealGlyph.Text = "\uED1A";
        RevealButton.ToolTip = "Hide token";
        _hide.Start();
    });

    private void RotateToken(object sender, RoutedEventArgs e) => Try(() =>
    {
        HideToken();
        var prompt = new Editor(this, _server, "Rotate bearer token?",
            "Clients using the current token will lose access immediately. Copy the new token to reconnect them. Jobs already running will continue.", "Rotate token");
        if (prompt.ShowDialog() != true) return;
        _server.Settings.WriteToken(overwrite: true);
        Message("Token rotated. Copy the new token to your client.", success: true);
    });

    private void Refresh(object sender, RoutedEventArgs e) => Try(() =>
    {
        _server.Reload();
        RenderRows();
        Message(_state?.Running == true ? "Settings reloaded. Restart to apply any changes made outside the manager." : "Workspace list refreshed.");
    });

    private async void AddWorkspace(object sender, RoutedEventArgs e) => await EditAsync(-1);

    private async void EditWorkspace(object sender, RoutedEventArgs e) =>
        await EditAsync(((Row)((Button)sender).Tag).Index);

    private async Task EditAsync(int index)
    {
        bool running = _state?.Running == true;
        var editor = new Editor(this, _server, index < 0 ? "Add workspace" : "Edit workspace",
            "Clients can read, create, edit and move files in this folder." + (running ? " Saving restarts the server and stops active jobs." : ""),
            running ? "Save and restart" : "Save workspace");
        editor.ConfigureWorkspace(index);
        if (editor.ShowDialog() == true) await SaveAsync(editor.Proposed!, running);
    }

    private async void RemoveWorkspace(object sender, RoutedEventArgs e)
    {
        var row = (Row)((Button)sender).Tag;
        bool running = _state?.Running == true;
        var prompt = new Editor(this, _server, $"Remove {row.Name}?",
            "This revokes access to the workspace. Files on disk stay in place." + (running ? " The server will restart and stop active jobs." : ""),
            running ? "Remove and restart" : "Remove workspace");
        if (prompt.ShowDialog() == true)
            await SaveAsync(_server.Entries.Where((_, index) => index != row.Index).ToArray(), running);
    }

    private Task SaveAsync(Entry[] entries, bool restart) => RunAsync("Applying workspace permissions…", async () =>
    {
        if (!restart && _server.State().Running)
            throw new InvalidOperationException("The server started while you were editing. Retry to confirm the restart.");
        _server.Save(entries);
        RenderRows();
        if (!restart) return "Workspace settings saved.";
        try
        {
            await _server.StopAsync();
            await _server.StartAsync();
            return "Workspaces updated. " + await VerifyAsync();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Saved, but restart failed. Check server access immediately. " + ex.Message);
        }
    });



    private void SwitchTheme(object sender, RoutedEventArgs e) => Try(() =>
    {
        ManagerApp.SetPalette(!ManagerApp.Dark, persist: true);
        ThemeGlyph.Text = ManagerApp.Dark ? "\uE706" : "\uE708";
    });

    private void OpenFolder(object sender, RoutedEventArgs e) => Try(() =>
        Process.Start(new ProcessStartInfo(_server.Settings.DataDirectory) { UseShellExecute = true }));

    private async void OpenSettings(object sender, RoutedEventArgs e)
    {
        Editor? editor = null;
        Try(() =>
        {
            var dialog = new Editor(this, _server, "Server settings", "Loopback hosts are always allowed. Every client must send the bearer token.", "Save settings");
            dialog.ConfigureSettings();
            editor = dialog;
        });
        if (editor == null || editor.ShowDialog() != true) return;
        if (editor.Action == EditorAction.Endpoint)
        {
            Try(UpdateStatus);
            Message("Settings saved. The host list applies to the next request.", success: true);
            return;
        }
        if (editor.Action == EditorAction.Install)
        {
            if (_state?.Running == true) { Message("Stop the local server before installing the Windows Service.", error: true); return; }
            var prompt = new Editor(this, _server, "Install Windows Service?",
                "Windows will ask for administrator permission. The service starts automatically on port 9999 with its own new token and no approved folders.", "Install service");
            if (prompt.ShowDialog() != true) return;
        }
        await RunAsync("Opening manager…", () => OpenProfileAsync(editor.Action));
    }

    private async Task<string> OpenProfileAsync(EditorAction action)
    {
        bool demo = action == EditorAction.Demo;
        if (demo || action == EditorAction.Install)
        {
            var script = Path.Combine(_server.Root, "scripts", demo ? "Start-Demo.ps1" : "Install-Service.ps1");
            var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "PowerShell", "7", "pwsh.exe"))
            {
                UseShellExecute = !demo,
                CreateNoWindow = demo,
                WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { "-NoProfile", "-File", script }
            };
            if (demo) info.ArgumentList.Add("-PrepareOnly");
            else info.Verb = "runas";
            using var process = Process.Start(info) ?? throw new IOException("Could not run setup.");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException($"Setup failed. Check {Path.GetFileName(script)} and its prerequisites.");
        }
        var open = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            ArgumentList = { demo ? "--demo" : "--service" }
        };
        if (!demo) open.Verb = "runas";
        Process.Start(open);
        return demo ? "Opened the demo profile. Start its server to try it." : "Opened Windows Service management.";
    }
}
