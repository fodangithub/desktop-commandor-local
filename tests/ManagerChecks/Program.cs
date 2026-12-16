using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommanderManager;
using DesktopCommanderLocal;

internal static class Program
{
    private static string _artifacts = "";

    [STAThread]
    public static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ManagerApp.SetUpResources(app);
        app.Startup += async (_, _) =>
        {
            try { await CheckAsync(); app.Shutdown(0); }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static void Require(bool assertion, string message)
    {
        if (!assertion) throw new InvalidOperationException(message);
    }

    private static void Press(Button button)
    {
        Require(button.IsEnabled, "Disabled control: " + button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        for (int i = 0; i < 200; i++)
        {
            if (ready()) return;
            await Task.Delay(100);
        }
        throw new TimeoutException("Window action timed out.");
    }

    private static void Render(Window window, string name, int scale = 1)
    {
        window.UpdateLayout();
        var target = (FrameworkElement)window.Content;
        var image = new RenderTargetBitmap((int)target.ActualWidth * scale, (int)target.ActualHeight * scale,
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(target);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(_artifacts, name + ".png"));
        png.Save(output);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void Dialog(Button trigger, Action<Editor> interaction)
    {
        Exception? error = null;
        var app = Application.Current;
        app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var editor = app.Windows.OfType<Editor>().Single();
            try { interaction(editor); }
            catch (Exception ex) { error = ex; }
            finally { if (editor.IsVisible) editor.Close(); }
        });
        Press(trigger);
        if (error != null) throw error;
    }

    private static IEnumerable<T> Children<T>(DependencyObject node) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T hit) yield return hit;
            foreach (var match in Children<T>(child)) yield return match;
        }
    }

    private static async Task CheckAsync()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        _artifacts = Path.Combine(root, "artifacts");
        var run = Path.Combine(_artifacts, $"ui-check-{Guid.NewGuid():N}");
        var project = Directory.CreateDirectory(Path.Combine(run, "Sample project")).FullName;
        var settings = new LocalSettings(Path.Combine(run, "data"), FreePort(), false);
        var server = new ServerControl(root, Profile.Local, settings);
        var main = new MainWindow(server) { ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -11000, Top = 0 };
        try
        {
            ManagerApp.SetPalette(false);
            main.Show();
            await Task.Delay(150);
            Require(main.StatusLabel.Text == "Stopped" && main.EmptyState.IsVisible, "New server state");
            string token = settings.ReadToken();
            Require(!main.TokenText.Text.Contains(token), "Initial masking");
            Press(main.RevealButton);
            Require(main.TokenText.Text == token, "Reveal token");
            Press(main.RevealButton);
            Require(!main.TokenText.Text.Contains(token), "Hide token");
            Dialog(main.RotateButton, d => d.Close());
            Require(token == settings.ReadToken(), "Cancelled rotation");
            Dialog(main.RotateButton, d => Press(d.ApplyButton));
            Require(token != settings.ReadToken(), "Rotation");
            Console.WriteLine("PASS  Masking, reveal, cancel and replace using a temporary DPAPI token");

            int port = FreePort();
            Dialog(main.SettingsButton, d =>
            {
                d.PortInput.Text = "0";
                Press(d.ApplyButton);
                Require(d.IsVisible && d.ErrorLabel.IsVisible, "Bad port must leave the editor open");
                d.PortInput.Text = port.ToString();
                Require(d.ProxyHostInput.AcceptsReturn, "Multiline host editor");
                d.ProxyHostInput.Text = "pc.example.invalid\r\n*.example.invalid";
                Press(d.ApplyButton);
                Require(d.IsVisible && d.ErrorLabel.IsVisible, "Reject wildcard proxy");
                d.ProxyHostInput.Text = "Pc.Example.Invalid\r\nbuild.example.invalid\r\npc.example.invalid";
                Render(d, "manager-settings");
                Press(d.ApplyButton);
            });
            Require(server.Settings.Port == port && LocalSettings.Parse(["--data", settings.DataDirectory]).Settings.Port == port,
                "Port persisted");
            Require(HostAllowlist.Parse(settings.Hosts.ReadText()).SequenceEqual(["pc.example.invalid", "build.example.invalid"]),
                "Multiple proxy hostnames saved and deduplicated");
            Press(main.PowerButton);
            await UntilAsync(() => main.Panel.IsEnabled);
            Require(server.State().Running && main.MessageText.Text.Contains("12 MCP tools"), "Start: " + main.MessageText.Text);
            Press(main.CheckButton);
            await UntilAsync(() => main.Panel.IsEnabled);
            Require(main.MessageText.Text.Contains("verified"), "Connection test");
            int? runningPid = server.State().Pid;
            Dialog(main.SettingsButton, d =>
            {
                Require(d.ProxyHostInput.IsEnabled && !d.PortInput.IsEnabled, "Only hosts can change during operation");
                Require(d.ProxyHostInput.Text.Contains("build.example.invalid"), "Settings reload both hosts");
                d.ProxyHostInput.Text = "pc.example.invalid";
                Press(d.ApplyButton);
            });
            Require(server.State().Pid == runningPid && settings.Hosts.ReadText() == "pc.example.invalid",
                "Live GUI host change without a restart");
            Dialog(main.SettingsButton, d =>
            {
                settings.Hosts.Edit("add", ["concurrent.example.invalid"]);
                d.ProxyHostInput.Text = "stale.example.invalid";
                Press(d.ApplyButton);
                Require(d.IsVisible && d.ErrorLabel.Text.Contains("changed elsewhere"), "Reject stale host edit");
                d.Close();
            });
            Require(settings.Hosts.ReadText().Contains("concurrent.example.invalid"), "Preserve concurrent CLI edits");
            Dialog(main.SettingsButton, d =>
            {
                Press(d.ClearHostsButton);
                d.Close();
            });
            Require(settings.Hosts.ReadText().Contains("concurrent.example.invalid"), "Cancel discards clear");
            Console.WriteLine("PASS  Live multi-host GUI, conflict detection and cancelled changes");
            Render(main, "manager-main");
            Console.WriteLine("PASS  Saved port, server startup, authenticated tool discovery");

            Dialog(main.AddButton, d =>
            {
                d.NameInput.Text = "Demo";
                d.PathInput.Text = settings.DataDirectory;
                Press(d.ApplyButton);
                Require(d.IsVisible && d.ErrorLabel.IsVisible, "Reject protected folder");
                d.PathInput.Text = project;
                d.Build.IsChecked = d.Test.IsChecked = true;
                Require(d.CodeWarning.IsVisible, "Command warning");
                Press(d.ApplyButton);
            });
            await UntilAsync(() => main.Panel.IsEnabled);
            Require(server.State().Running && server.Entries.Single().Commands!.Length == 3, "Add and restart");
            main.UpdateLayout();
            var edit = Children<Button>(main.Workspaces).Single(b => b.ClickMarker() == "Edit workspace");
            Dialog(edit, d =>
            {
                Render(d, "manager-edit");
                d.NameInput.Text = "Edited";
                d.Diagnostics.IsChecked = d.Test.IsChecked = d.Build.IsChecked = false;
                Press(d.ApplyButton);
            });
            await UntilAsync(() => main.Panel.IsEnabled);
            Require(server.Entries.Single().Name == "Edited" && server.Entries.Single().Commands!.Length == 0, "Edit saved");
            ManagerApp.SetPalette(true);
            main.Width = main.MinWidth;
            await Task.Delay(150);
            Render(main, "manager-dark", 2);
            ManagerApp.SetPalette(false);
            main.UpdateLayout();
            var remove = Children<Button>(main.Workspaces).Single(b => b.ClickMarker() == "Remove workspace");
            Dialog(remove, d => Press(d.ApplyButton));
            await UntilAsync(() => main.Panel.IsEnabled);
            Require(server.Entries.Length == 0 && Directory.Exists(project), "Remove must retain the folder");
            Console.WriteLine("PASS  Folder checks, add, edit commands, removal, restart, light/dark rendering");

            int? oldPid = server.State().Pid;
            Press(main.RestartButton);
            await UntilAsync(() => main.Panel.IsEnabled);
            Require(server.State().Running && server.State().Pid != oldPid, "Restart");
            Press(main.PowerButton);
            await UntilAsync(() => main.Panel.IsEnabled);
            Require(!server.State().Running, "Stop");
            Dialog(main.SettingsButton, d =>
            {
                Require(d.ProxyHostInput.Text.Contains("pc.example.invalid"), "Proxy hostname loaded");
                Press(d.ClearHostsButton);
                Press(d.ApplyButton);
            });
            Require(settings.Hosts.ReadText() == "", "Proxy hostnames cleared");
            using var other = new TcpListener(IPAddress.Loopback, port);
            other.Start();
            main.UpdateStatus();
            Require(!main.PowerButton.IsEnabled && !main.CheckButton.IsEnabled && server.State().Conflict, "Port conflict");
            other.Stop();
            Console.WriteLine("PASS  Restart, stop and refuse unrelated listener");
        }
        finally
        {
            main.Close();
            if (server.State().Running) await server.StopAsync();
            if (Directory.GetParent(run)?.FullName == _artifacts && Path.GetFileName(run).StartsWith("ui-check-"))
                Directory.Delete(run, true);
        }
    }

    private static string ClickMarker(this Button button) => System.Windows.Automation.AutomationProperties.GetName(button);
}
