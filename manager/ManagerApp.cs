using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace CommanderManager;

internal static class ManagerApp
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application();
        try
        {
            SetUpResources(app);
            var mode = args.Contains("--service") ? Profile.Service : args.Contains("--demo") ? Profile.Demo : Profile.Local;
            if (mode == Profile.Service && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new InvalidOperationException("Open Windows Service management through Settings as an administrator.");
            var root = FindRoot();
            using var mutex = new Mutex(true, $@"Local\DesktopCommander.Manager.{mode}.{WindowsIdentity.GetCurrent().User}", out bool first);
            if (!first)
            {
                foreach (var existing in Process.GetProcessesByName("DesktopCommander.Manager"))
                {
                    using (existing)
                    {
                        if (existing.MainWindowTitle == MainWindow.Caption(mode))
                        {
                            ShowWindow(existing.MainWindowHandle, 9);
                            SetForegroundWindow(existing.MainWindowHandle);
                            break;
                        }
                    }
                }
                return 0;
            }
            return app.Run(new MainWindow(new ServerControl(root, mode)));
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.GetBaseException().Message, "Desktop Commander", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr handle, int command);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "DesktopCommanderLocal.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("Run the manager from this project's artifacts folder.");
    }

    public static void SetUpResources(Application app)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DesktopCommander.Manager;component/ManagerStyles.xaml", UriKind.Relative)
        });
        bool dark = File.Exists(PreferenceFile) ? File.ReadAllText(PreferenceFile).Trim() == "dark" :
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        SetPalette(dark);
    }

    private static string PreferenceFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LocalSettings.ServiceName, "appearance.txt");
    public static bool Dark { get; private set; }

    public static void SetPalette(bool dark, bool persist = false)
    {
        if (persist)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreferenceFile)!);
            File.WriteAllText(PreferenceFile, dark ? "dark" : "light");
        }
        Dark = dark;
        void Brush(string name, string light, string night)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
            brush.Freeze();
            Application.Current.Resources["Kb" + name + "Brush"] = brush;
        }
        Brush("WindowBackground", "#F4F6F9", "#131B25");
        Brush("Surface", "#FFFFFF", "#1B2532");
        Brush("Text", "#17243A", "#F0F5FA");
        Brush("SubtleText", "#55657C", "#A6B6CC");
        Brush("Border", "#DAE1EA", "#364558");
        Brush("Chip", "#F6F8FB", "#131D2A");
        Brush("Hover", "#EAF0F6", "#303F51");
        Brush("Accent", "#106B68", "#64DBCA");
        Brush("AccentHover", "#095654", "#8FE6D9");
        Brush("AccentForeground", "#FFFFFF", "#0D292B");
        Brush("Selection", "#E5F5F2", "#1A3F43");
        Brush("Success", "#14704D", "#6EDBAD");
        Brush("SuccessBackground", "#E5F6ED", "#173C33");
        Brush("Danger", "#AF3540", "#FFA4AB");
        Brush("DangerBackground", "#FFF1F1", "#46272E");
    }
}
