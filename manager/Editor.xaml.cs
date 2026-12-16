using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;

namespace CommanderManager;

internal enum EditorAction { Confirm, Workspace, Endpoint, Demo, Service, Install }

public partial class Editor : Window
{
    private readonly ServerControl _server;
    private int _index;
    internal EditorAction Action { get; private set; }
    internal Entry[]? Proposed { get; private set; }
    private string _originalHosts = "";

    internal Editor(Window owner, ServerControl server, string heading, string description, string button)
    {
        InitializeComponent();
        Owner = owner;
        MaxHeight = SystemParameters.WorkArea.Height * .94;
        _server = server;
        Heading.Text = Title = heading;
        Explanation.Text = description;
        ApplyButton.Content = button;
        ApplyButton.IsDefault = false;
        CancelButton.IsDefault = true;
        ContentRendered += (_, _) =>
        {
            if (WorkspaceForm.IsVisible) PathInput.Focus();
            else if (SettingsForm.IsVisible) ProxyHostInput.Focus();
            else CancelButton.Focus();
        };
    }

    internal void ConfigureWorkspace(int index)
    {
        Action = EditorAction.Workspace;
        _index = index;
        Entry? current = index < 0 ? null : _server.Entries[index];
        WorkspaceForm.Visibility = Visibility.Visible;
        PathInput.Text = current?.Path ?? "";
        NameInput.Text = current?.Name ?? "";
        string[] commands = current?.Commands ?? ["diagnostics"];
        Diagnostics.IsChecked = commands.Contains("diagnostics");
        Build.IsChecked = commands.Contains("build");
        Test.IsChecked = commands.Contains("test");
        CancelButton.IsDefault = false;
        ApplyButton.IsDefault = true;
    }

    internal void ConfigureSettings()
    {
        Action = EditorAction.Endpoint;
        SettingsForm.Visibility = Visibility.Visible;
        bool running = _server.State().Running;
        PortInput.Text = _server.Settings.Port.ToString();
        bool local = _server.Mode == Profile.Local;
        PortInput.IsEnabled = local && !running;
        _originalHosts = _server.Settings.Hosts.ReadText();
        ProxyHostInput.Text = _originalHosts;
        ClearHostsButton.IsEnabled = !string.IsNullOrWhiteSpace(ProxyHostInput.Text);
        ServiceSection.Visibility = DemoSection.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        PortHint.Text = !local ? $"The {_server.ProfileName} profile uses a fixed port." :
            running ? "Stop the server to change its port. You can edit the host list while it runs." :
            "Use a free port from 1 to 65535. Update connected clients after a change.";
        bool installed = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            LocalSettings.ServiceName, "DesktopCommanderLocal.exe"));
        ServiceButton.Tag = installed;
        ServiceButton.Content = installed ? "Manage Windows Service" : "Install Windows Service…";
        ServiceHint.Text = installed ? "Open the service profile as an administrator to manage its token, workspaces and status." :
            "Optional automatic startup with a dedicated Windows account, separate token and empty workspace list. Administrator access required.";
        CancelButton.IsDefault = false;
        ApplyButton.IsDefault = true;
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Choose a project folder", Multiselect = false };
        if (Directory.Exists(PathInput.Text)) picker.InitialDirectory = PathInput.Text;
        if (picker.ShowDialog(this) != true) return;
        PathInput.Text = picker.FolderName;
        if (string.IsNullOrWhiteSpace(NameInput.Text))
        {
            var suggested = Regex.Replace(Path.GetFileName(picker.FolderName), @"[^A-Za-z0-9_-]+", "-");
            NameInput.Text = suggested[..Math.Min(64, suggested.Length)];
        }
    }

    private void UpdateWarning(object sender, RoutedEventArgs e)
    {
        if (CodeWarning != null)
            CodeWarning.Visibility = Build.IsChecked == true || Test.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearHosts(object sender, RoutedEventArgs e)
    {
        ProxyHostInput.Clear();
        ProxyHostInput.Focus();
    }

    private void ClearError(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ErrorLabel.Visibility = Visibility.Collapsed;
        if (sender == ProxyHostInput) ClearHostsButton.IsEnabled = !string.IsNullOrWhiteSpace(ProxyHostInput.Text);
    }

    private void Error(string message)
    {
        ErrorLabel.Text = message;
        ErrorLabel.Visibility = Visibility.Visible;
    }

    private void Submit(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Action == EditorAction.Workspace)
            {
                List<string> commands = [];
                if (Diagnostics.IsChecked == true) commands.Add("diagnostics");
                if (Build.IsChecked == true) commands.Add("build");
                if (Test.IsChecked == true) commands.Add("test");
                var item = new Entry(NameInput.Text.Trim(), PathInput.Text.Trim(), commands.ToArray());
                var entries = _server.Entries.ToList();
                if (_index < 0) entries.Add(item);
                else entries[_index] = item;
                Proposed = entries.ToArray();
                _server.Validate(Proposed);
            }
            if (Action == EditorAction.Endpoint)
            {
                if (!int.TryParse(PortInput.Text, out int number) || number is < 1 or > 65535)
                    throw new InvalidDataException("Enter a port from 1 to 65535.");
                _server.ChangeEndpoint(number, _originalHosts, ProxyHostInput.Text);
            }
            DialogResult = true;
        }
        catch (Exception ex) { Error(ex.Message); }
    }

    private void SelectService(object sender, RoutedEventArgs e)
    {
        Action = ServiceButton.Tag is true ? EditorAction.Service : EditorAction.Install;
        DialogResult = true;
    }

    private void SelectDemo(object sender, RoutedEventArgs e)
    {
        Action = EditorAction.Demo;
        DialogResult = true;
    }
}
