using System.Drawing;
using ComfyLauncher.Pages;
using ComfyLauncher.Services;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ComfyLauncher;

public sealed partial class MainWindow : Window
{
    private readonly Icon? _appIcon;
    private Icon? _dynamicIcon;
    private int _lastIconPercent = -1;
    private bool _trayReady;
    private bool _exiting;
    private bool _chatOpen = true;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico");
        if (File.Exists(iconPath))
            _appIcon = new Icon(iconPath);

        ApplyTheme();

        if (MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop();

        AppWindow.Resize(new SizeInt32(1180, 780));
        Center();

        TrayIcon.LeftClickCommand = new RelayCommand(ShowFromTray);
        AppWindow.Closing += OnClosing;

        AppServices.Current.StateChanged += OnStateChanged;
        AppServices.Current.SettingsChanged += OnSettingsChanged;
        AppServices.Current.ProgressChanged += OnProgressChanged;
        AppServices.Current.Notification += OnNotification;

        Nav.SelectedItem = DashboardItem;
        ContentFrame.Navigate(typeof(DashboardPage));

        RootGrid.Loaded += (_, _) =>
        {
            TrayIcon.ForceCreate();
            _trayReady = true;
            UpdateTray();
        };
    }

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = AppServices.Current.Settings.Theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void Center()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var x = area.WorkArea.X + (area.WorkArea.Width - 1180) / 2;
        var y = area.WorkArea.Y + (area.WorkArea.Height - 780) / 2;
        AppWindow.Move(new PointInt32(x, y));
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting)
            return;

        args.Cancel = true;
        if (AppServices.Current.Settings.MinimizeToTray)
        {
            HideToTray();
        }
        else
        {
            ExitApp();
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag)
            return;

        var page = tag switch
        {
            "dashboard" => typeof(DashboardPage),
            "terminal" => typeof(TerminalPage),
            "queue" => typeof(QueuePage),
            "models" => typeof(ModelsPage),
            "prompts" => typeof(PromptsPage),
            "workflows" => typeof(WorkflowsPage),
            "services" => typeof(ServicesPage),
            "settings" => typeof(SettingsPage),
            _ => null
        };

        if (page is null || ContentFrame.CurrentSourcePageType == page)
            return;
        ContentFrame.Navigate(page);
    }

    private void OnStateChanged()
    {
        DispatcherQueue.TryEnqueue(UpdateTray);
    }

    private void OnSettingsChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyTheme();
            UpdateTray();
        });
    }

    private void OnProgressChanged(int? progress)
    {
        DispatcherQueue.TryEnqueue(() => UpdateProgressIcon(progress));
    }

    private void UpdateProgressIcon(int? progress)
    {
        if (!_trayReady)
            return;

        if (progress is null or < 0)
        {
            RestoreTrayIcon();
            return;
        }

        var bucket = Math.Clamp(progress.Value / 5 * 5, 5, 100);
        if (bucket == _lastIconPercent)
            return;

        _lastIconPercent = bucket;
        var icon = TrayIconRenderer.CreateProgressIcon(bucket);
        TrayIcon.UpdateIcon(icon);
        _dynamicIcon?.Dispose();
        _dynamicIcon = icon;
        TrayIcon.ToolTipText = $"ComfyUI Launcher — Running {bucket}%";
    }

    private void RestoreTrayIcon()
    {
        _lastIconPercent = -1;
        _dynamicIcon?.Dispose();
        _dynamicIcon = null;
        if (_appIcon is not null)
            TrayIcon.UpdateIcon(_appIcon);
        UpdateTray();
    }

    private void UpdateTray()
    {
        var state = AppServices.Current.State;
        var label = state switch
        {
            ServerState.Running => "Running",
            ServerState.Starting => "Starting",
            ServerState.Stopping => "Stopping",
            ServerState.Error => "Error",
            _ => "Stopped"
        };

        TrayIcon.ToolTipText = $"ComfyUI Launcher — {label}";
        TrayToggleItem.Text = state is ServerState.Running or ServerState.Starting
            ? "Stop server"
            : "Start server";
    }

    private void OnNotification(string title, string message, bool warning)
    {
        if (!_trayReady)
            return;

        DispatcherQueue.TryEnqueue(() =>
        {
            TrayIcon.ShowNotification(title, message,
                warning ? NotificationIcon.Warning : NotificationIcon.Info);
        });
    }

    public void ShowFromTray()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(ShowFromTray);
            return;
        }

        this.Show();
        Activate();
    }

    public void HideToTray()
    {
        this.Hide();
    }

    private void TrayShow_Click(object sender, RoutedEventArgs e) => ShowFromTray();

    private void TrayOpen_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenBrowser();

    private void TrayOutput_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenOutputFolder();

    private void TrayLogs_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenLogs();

    private void TrayStartServices_Click(object sender, RoutedEventArgs e) =>
        AppServices.Current.StartAiServices();

    private async void TrayStopServices_Click(object sender, RoutedEventArgs e) =>
        await AppServices.Current.StopAiServicesAsync();

    private void ShowDashboard_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("dashboard");
    }

    private void ShowTerminal_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("terminal");
    }

    private void ShowQueue_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("queue");
    }

    private void ShowSettings_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("settings");
    }

    private void ShowServices_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("services");
    }

    private void ShowChat_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _chatOpen = !_chatOpen;
        ChatColumn.Width = _chatOpen ? new GridLength(380) : new GridLength(0);
        ChatHost.Visibility = _chatOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowModels_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("models");
    }

    private void ShowPrompts_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("prompts");
    }

    private void ShowWorkflows_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("workflows");
    }

    public void NavigateTo(string tag)
    {
        Nav.SelectedItem = tag switch
        {
            "dashboard" => DashboardItem,
            "terminal" => TerminalItem,
            "queue" => QueueItem,
            "models" => ModelsItem,
            "prompts" => PromptsItem,
            "workflows" => WorkflowsItem,
            "services" => ServicesItem,
            "settings" => SettingsItem,
            _ => Nav.SelectedItem
        };
    }

    private void OpenBrowser_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppServices.Current.OpenBrowser();
    }

    private async void Restart_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await AppServices.Current.RestartAsync();
    }

    private async void TrayToggle_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Current.State is ServerState.Running or ServerState.Starting)
            await AppServices.Current.StopAsync();
        else
            AppServices.Current.Start();
    }

    private void TrayExit_Click(object sender, RoutedEventArgs e) => ExitApp();

    private void ExitApp()
    {
        _exiting = true;
        AppServices.Current.Shutdown();
        TrayIcon.Dispose();
        _dynamicIcon?.Dispose();
        _appIcon?.Dispose();
        Close();
        Application.Current.Exit();
    }
}
