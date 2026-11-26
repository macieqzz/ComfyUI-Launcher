using ComfyLauncher.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ComfyLauncher.Pages;

public sealed partial class DashboardPage : Page
{
    private readonly DispatcherQueueTimer _tick;
    private readonly List<GpuRow> _gpuRows = [];
    private bool _subscribed;
    private bool _hasGpus;

    public DashboardPage()
    {
        InitializeComponent();
        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromSeconds(1);
        _tick.Tick += (_, _) => UpdateUptime();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            var services = AppServices.Current;
            services.StateChanged += OnStateChanged;
            services.StatsChanged += OnStatsChanged;
            services.ProgressChanged += OnProgressChanged;
            services.QueueChanged += OnQueueChanged;
            _subscribed = true;
        }

        _tick.Start();
        ApplyState();
        if (AppServices.Current.LatestStats is { } stats)
            ApplyStats(stats);
        ApplyProgress(AppServices.Current.Progress);
        ApplyQueue(AppServices.Current.QueueRemaining);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _tick.Stop();
        if (!_subscribed)
            return;
        var services = AppServices.Current;
        services.StateChanged -= OnStateChanged;
        services.StatsChanged -= OnStatsChanged;
        services.ProgressChanged -= OnProgressChanged;
        services.QueueChanged -= OnQueueChanged;
        _subscribed = false;
    }

    private void OnStateChanged() => DispatcherQueue.TryEnqueue(ApplyState);

    private void OnStatsChanged(StatsSnapshot snapshot) => DispatcherQueue.TryEnqueue(() => ApplyStats(snapshot));

    private void OnProgressChanged(int? progress) => DispatcherQueue.TryEnqueue(() => ApplyProgress(progress));

    private void OnQueueChanged(int? remaining) => DispatcherQueue.TryEnqueue(() => ApplyQueue(remaining));

    private void ApplyState()
    {
        var services = AppServices.Current;
        var state = services.State;
        var external = services.ExternalServer;

        StatusText.Text = state switch
        {
            ServerState.Running => external ? "Running (external)" : "Running",
            ServerState.Starting => "Starting",
            ServerState.Stopping => "Stopping",
            ServerState.Error => "Error",
            _ => "Stopped"
        };

        StatusDot.Fill = new SolidColorBrush(state switch
        {
            ServerState.Running => Color.FromArgb(255, 46, 204, 113),
            ServerState.Starting or ServerState.Stopping => Color.FromArgb(255, 241, 196, 15),
            ServerState.Error => Color.FromArgb(255, 231, 76, 60),
            _ => Color.FromArgb(255, 158, 158, 158)
        });

        StartButton.IsEnabled = state is ServerState.Stopped or ServerState.Error && !external;
        StopButton.IsEnabled = state is ServerState.Running or ServerState.Starting;
        RestartButton.IsEnabled = state is ServerState.Running or ServerState.Starting or ServerState.Error;

        ServerValue.Text = state switch
        {
            ServerState.Running => external
                ? $"external :{services.Client.Port} (pid {services.ServerProcessId?.ToString() ?? "?"})"
                : $":{services.Client.Port} (pid {services.ServerProcessId?.ToString() ?? "?"})",
            ServerState.Starting => $"pid {services.Server.ProcessId?.ToString() ?? "?"}",
            ServerState.Stopping => "stopping",
            ServerState.Error => "error",
            _ => "—"
        };

        if (state is not (ServerState.Running or ServerState.Starting))
            GenerationProgress.Value = 0;

        UpdateUptime();
    }

    private void UpdateUptime()
    {
        var services = AppServices.Current;
        if (services.State is ServerState.Running or ServerState.Starting && services.StartedAt != default)
        {
            var elapsed = DateTime.UtcNow - services.StartedAt;
            UptimeText.Text = $"· {elapsed:hh\\:mm\\:ss}";
        }
        else
        {
            UptimeText.Text = string.Empty;
        }
    }

    private void ApplyStats(StatsSnapshot stats)
    {
        CpuValue.Text = $"{stats.CpuPercent:0}%";
        CpuBar.Value = stats.CpuPercent;

        var ramPercent = stats.RamTotalGb > 0 ? stats.RamUsedGb * 100 / stats.RamTotalGb : 0;
        RamValue.Text = $"{stats.RamUsedGb:0.0} / {stats.RamTotalGb:0.0} GB";
        RamBar.Value = ramPercent;

        var gpu = stats.Gpus.FirstOrDefault();
        if (gpu is null)
        {
            GpuLabel.Text = "GPU";
            GpuValue.Text = "—";
            GpuBar.Value = 0;
            VramValue.Text = "—";
            VramBar.Value = 0;
            TempValue.Text = "—";
        }
        else
        {
            GpuLabel.Text = $"GPU {gpu.Index}";
            GpuValue.Text = $"{gpu.Utilization:0}%";
            GpuBar.Value = gpu.Utilization;
            var vramPercent = gpu.MemoryTotalGb > 0 ? gpu.MemoryUsedGb * 100 / gpu.MemoryTotalGb : 0;
            VramValue.Text = $"{gpu.MemoryUsedGb:0.0} / {gpu.MemoryTotalGb:0.0} GB";
            VramBar.Value = vramPercent;
            TempValue.Text = $"{gpu.Temperature} °C";
        }

        UpdateGpuRows(stats.Gpus);
    }

    private void UpdateGpuRows(IReadOnlyList<GpuStats> gpus)
    {
        while (_gpuRows.Count < gpus.Count)
        {
            var title = new TextBlock { FontWeight = FontWeights.SemiBold };
            var detail = new TextBlock
            {
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            };
            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(title);
            panel.Children.Add(detail);
            var border = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16),
                Child = panel
            };
            GpuPanel.Children.Add(border);
            _gpuRows.Add(new GpuRow(title, detail));
        }

        while (_gpuRows.Count > gpus.Count)
        {
            _gpuRows.RemoveAt(_gpuRows.Count - 1);
            GpuPanel.Children.RemoveAt(GpuPanel.Children.Count - 1);
        }

        if (gpus.Count == 0)
        {
            if (!_hasGpus && GpuPanel.Children.Count == 0)
            {
                GpuPanel.Children.Add(new TextBlock
                {
                    Text = "No NVIDIA GPU detected.",
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                });
                _hasGpus = true;
            }
            return;
        }

        if (_hasGpus)
        {
            GpuPanel.Children.Clear();
            _gpuRows.Clear();
            _hasGpus = false;
        }

        for (var i = 0; i < gpus.Count; i++)
        {
            var gpu = gpus[i];
            _gpuRows[i].Title.Text = $"GPU {gpu.Index} · {gpu.Name}";
            _gpuRows[i].Detail.Text =
                $"Utilization {gpu.Utilization:0}%    VRAM {gpu.MemoryUsedGb:0.0} / {gpu.MemoryTotalGb:0.0} GB    {gpu.Temperature} °C";
        }
    }

    private void ApplyProgress(int? progress)
    {
        if (progress is null)
        {
            GenerationLabel.Text = "Idle";
            GenerationProgress.Value = 0;
            return;
        }

        GenerationLabel.Text = "Generating";
        GenerationProgress.Value = progress.Value;
    }

    private void ApplyQueue(int? remaining)
    {
        QueueText.Text = remaining is null ? string.Empty : $"{remaining} in queue";
    }

    private void Start_Click(object sender, RoutedEventArgs e) => AppServices.Current.Start();

    private async void Stop_Click(object sender, RoutedEventArgs e) => await AppServices.Current.StopAsync();

    private async void Restart_Click(object sender, RoutedEventArgs e) => await AppServices.Current.RestartAsync();

    private void OpenBrowser_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenBrowser();

    private void OpenOutput_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenOutputFolder();

    private void OpenInput_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenInputFolder();

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenLogs();

    private void OpenNodes_Click(object sender, RoutedEventArgs e) =>
        AppServices.Current.OpenCustomNodesFolder();

    private void OpenModels_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenModelsFolder();

    private void OpenWorkflows_Click(object sender, RoutedEventArgs e) => AppServices.Current.OpenWorkflowsFolder();

    private async void ClearQueue_Click(object sender, RoutedEventArgs e) =>
        await AppServices.Current.ClearQueueAsync();

    private async void Free_Click(object sender, RoutedEventArgs e) => await AppServices.Current.FreeMemoryAsync();

    private sealed record GpuRow(TextBlock Title, TextBlock Detail);
}
