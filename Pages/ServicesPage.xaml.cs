using ComfyLauncher.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace ComfyLauncher.Pages;

public sealed partial class ServicesPage : Page
{
    private readonly List<ServiceRow> _rows = [];
    private bool _subscribed;

    public ServicesPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
            BuildRows();

        if (!_subscribed)
        {
            AppServices.Current.ExternalServices.Changed += OnChanged;
            _subscribed = true;
        }

        UpdateRows();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
            return;
        AppServices.Current.ExternalServices.Changed -= OnChanged;
        _subscribed = false;
    }

    private void BuildRows()
    {
        foreach (var service in AppServices.Current.ExternalServices.Services)
        {
            var name = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold };
            var detail = new TextBlock
            {
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap
            };
            var info = new StackPanel { Spacing = 4 };
            info.Children.Add(name);
            info.Children.Add(detail);

            var dot = new Ellipse { Width = 10, Height = 10 };
            var state = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var status = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            status.Children.Add(dot);
            status.Children.Add(state);

            var start = new Button { Content = "Start" };
            var stop = new Button { Content = "Stop" };
            var open = new Button { Content = "Open" };
            var log = new Button { Content = "Log" };
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            actions.Children.Add(start);
            actions.Children.Add(stop);
            actions.Children.Add(open);
            actions.Children.Add(log);

            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(info);
            Grid.SetColumn(status, 1);
            grid.Children.Add(status);
            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16),
                Child = grid
            };
            ServicesPanel.Children.Add(card);

            var row = new ServiceRow(service, name, detail, dot, state, start, stop, open, log);
            start.Click += (_, _) =>
            {
                service.Start();
                UpdateRows();
            };
            stop.Click += async (_, _) =>
            {
                await service.StopAsync();
                UpdateRows();
            };
            open.Click += (_, _) =>
            {
                if (!service.Open())
                    AppServices.Current.Notify("Cannot open service", service.Settings.Url, true);
            };
            log.Click += (_, _) => service.OpenLog();
            _rows.Add(row);
        }
    }

    private void OnChanged() => DispatcherQueue.TryEnqueue(UpdateRows);

    private void UpdateRows()
    {
        foreach (var row in _rows)
        {
            var service = row.Service;
            row.Name.Text = service.Settings.Name;
            row.Detail.Text = service.Settings.Url +
                              (service.Settings.AutoStart ? "  ·  auto-start" : string.Empty);

            var (text, color) = service.State switch
            {
                ExternalServiceState.Running => (service.External ? "running (external)" : "running",
                    Color.FromArgb(255, 46, 204, 113)),
                ExternalServiceState.Starting => ("starting", Color.FromArgb(255, 241, 196, 15)),
                ExternalServiceState.Error => (service.LastError is null ? "error" : $"error: {service.LastError}",
                    Color.FromArgb(255, 231, 76, 60)),
                _ => ("stopped", Color.FromArgb(255, 158, 158, 158))
            };

            row.State.Text = text;
            row.Dot.Fill = new SolidColorBrush(color);
            row.Start.IsEnabled = service.State is ExternalServiceState.Stopped or ExternalServiceState.Error;
            row.Stop.IsEnabled = (service.State is ExternalServiceState.Running or ExternalServiceState.Starting) &&
                                 !service.External;
            row.Open.IsEnabled = service.State == ExternalServiceState.Running;
            row.Log.IsEnabled = File.Exists(service.LogPath);
        }
    }

    private void StartAll_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Current.StartAiServices();
        UpdateRows();
    }

    private async void StopAll_Click(object sender, RoutedEventArgs e)
    {
        await AppServices.Current.StopAiServicesAsync();
        UpdateRows();
    }

    private sealed record ServiceRow(
        ExternalService Service,
        TextBlock Name,
        TextBlock Detail,
        Ellipse Dot,
        TextBlock State,
        Button Start,
        Button Stop,
        Button Open,
        Button Log);
}
