using ComfyLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace ComfyLauncher.Pages;

public sealed partial class SettingsPage : Page
{
    private readonly List<ServiceEditor> _serviceEditors = [];

    private static readonly Preset[] Presets =
    [
        new("Default (FP16 fast)", "--fast fp16_accumulation"),
        new("Low VRAM", "--lowvram"),
        new("Normal VRAM", "--normalvram"),
        new("High VRAM", "--highvram"),
        new("CPU only", "--cpu"),
        new("Custom", string.Empty)
    ];

    public SettingsPage()
    {
        InitializeComponent();
        PresetBox.ItemsSource = Presets;
        Loaded += (_, _) =>
        {
            LoadSettings();
            BuildServiceEditors();
        };
    }

    private void LoadSettings()
    {
        var settings = AppServices.Current.Settings;
        RootBox.Text = settings.ComfyRoot ?? string.Empty;
        PythonBox.Text = settings.PythonPath ?? string.Empty;
        ArgsBox.Text = settings.Arguments;
        StartOnLaunchSwitch.IsOn = settings.StartOnLaunch;
        MinimizeSwitch.IsOn = settings.MinimizeToTray;
        OpenBrowserSwitch.IsOn = settings.OpenBrowserOnStart;
        StartupSwitch.IsOn = settings.RunAtStartup;
        NotifySwitch.IsOn = settings.NotifyOnComplete;
        CivitaiApiKeyBox.Password = settings.CivitaiApiKey;

        foreach (var item in ThemeBox.Items.OfType<ComboBoxItem>())
        {
            if ((string?)item.Tag == settings.Theme)
            {
                ThemeBox.SelectedItem = item;
                break;
            }
        }

        if (ThemeBox.SelectedItem is null)
            ThemeBox.SelectedIndex = 0;

        var preset = Presets.FirstOrDefault(p => p.Arguments == settings.Arguments);
        PresetBox.SelectedItem = preset ?? Presets[^1];
    }

    private void Preset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetBox.SelectedItem is Preset { Arguments.Length: > 0 } preset)
            ArgsBox.Text = preset.Arguments;
    }

    private void Detect_Click(object sender, RoutedEventArgs e)
    {
        var root = AppPaths.FindComfyRoot();
        RootBox.Text = root;
        PythonBox.Text = AppPaths.FindPython(root);
    }

    private async void BrowseRoot_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is null)
            return;
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker,
            WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            RootBox.Text = folder.Path;
    }

    private async void BrowsePython_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is null)
            return;
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker,
            WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add(".exe");
        var file = await picker.PickSingleFileAsync();
        if (file is not null)
            PythonBox.Text = file.Path;
    }

    private void BuildServiceEditors()
    {
        ServicesPanel.Children.Clear();
        _serviceEditors.Clear();

        foreach (var service in AppServices.Current.Settings.Services)
        {
            var autoStart = new ToggleSwitch
            {
                Header = "Start with launcher",
                IsOn = service.AutoStart
            };
            var executable = new TextBox { Header = "Executable or script", Text = service.Executable };
            var arguments = new TextBox { Header = "Arguments", Text = service.Arguments };
            var workingDirectory = new TextBox { Header = "Working folder", Text = service.WorkingDirectory };
            var url = new TextBox { Header = "URL", Text = service.Url };
            var healthUrl = new TextBox { Header = "Health URL", Text = service.HealthUrl };
            var detect = new Button { Content = "Detect paths", HorizontalAlignment = HorizontalAlignment.Left };
            detect.Click += (_, _) =>
            {
                var fallback = ExternalServiceCatalog.CreateDefault(service.Key, RootBox.Text.Trim());
                if (fallback is null)
                    return;
                executable.Text = fallback.Executable;
                arguments.Text = fallback.Arguments;
                workingDirectory.Text = fallback.WorkingDirectory;
                url.Text = fallback.Url;
                healthUrl.Text = fallback.HealthUrl;
            };

            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(autoStart);
            panel.Children.Add(executable);
            panel.Children.Add(arguments);
            panel.Children.Add(workingDirectory);
            panel.Children.Add(url);
            panel.Children.Add(healthUrl);
            panel.Children.Add(detect);

            var expander = new Expander { Header = service.Name, Content = panel };
            ServicesPanel.Children.Add(expander);
            _serviceEditors.Add(new ServiceEditor(service, autoStart, executable, arguments, workingDirectory, url,
                healthUrl));
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var settings = AppServices.Current.Settings;
        settings.ComfyRoot = RootBox.Text.Trim();
        settings.PythonPath = PythonBox.Text.Trim();
        settings.Arguments = ArgsBox.Text.Trim();
        settings.StartOnLaunch = StartOnLaunchSwitch.IsOn;
        settings.MinimizeToTray = MinimizeSwitch.IsOn;
        settings.OpenBrowserOnStart = OpenBrowserSwitch.IsOn;
        settings.RunAtStartup = StartupSwitch.IsOn;
        settings.NotifyOnComplete = NotifySwitch.IsOn;
        settings.CivitaiApiKey = CivitaiApiKeyBox.Password.Trim();
        settings.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "system";

        foreach (var editor in _serviceEditors)
            editor.Apply();

        AppServices.Current.ApplySettings(settings);
        SaveStatus.Text = "Saved. Restart the server or service to apply changes.";
    }

    private void OpenOutput_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenOutputFolder();

    private void OpenInput_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenInputFolder();

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenLogs();

    private void OpenNodes_Click(object sender, RoutedEventArgs e) =>
        AppServices.Current.OpenCustomNodesFolder();

    private void OpenModels_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenModelsFolder();

    private void OpenWorkflows_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenWorkflowsFolder();

    private sealed record Preset(string Name, string Arguments)
    {
        public override string ToString() => Name;
    }

    private sealed record ServiceEditor(
        ExternalServiceSettings Settings,
        ToggleSwitch AutoStart,
        TextBox Executable,
        TextBox Arguments,
        TextBox WorkingDirectory,
        TextBox Url,
        TextBox HealthUrl)
    {
        public void Apply()
        {
            Settings.AutoStart = AutoStart.IsOn;
            Settings.Executable = Executable.Text.Trim();
            Settings.Arguments = Arguments.Text.Trim();
            Settings.WorkingDirectory = WorkingDirectory.Text.Trim();
            Settings.Url = Url.Text.Trim();
            Settings.HealthUrl = HealthUrl.Text.Trim();
        }
    }
}
