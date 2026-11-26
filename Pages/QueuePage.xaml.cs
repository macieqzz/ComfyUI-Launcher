using ComfyLauncher.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ComfyLauncher.Pages;

public sealed partial class QueuePage : Page
{
    private readonly DispatcherQueueTimer _timer;
    private bool _loading;
    private bool _subscribed;

    public QueuePage()
    {
        InitializeComponent();
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += async (_, _) => await RefreshQueueAsync();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            AppServices.Current.StateChanged += OnStateChanged;
            _subscribed = true;
        }

        _timer.Start();
        await RefreshQueueAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        if (!_subscribed)
            return;
        AppServices.Current.StateChanged -= OnStateChanged;
        _subscribed = false;
    }

    private void OnStateChanged()
    {
        DispatcherQueue.TryEnqueue(async () => await RefreshQueueAsync());
    }

    private async Task RefreshQueueAsync()
    {
        if (_loading)
            return;

        var services = AppServices.Current;
        if (services.State is not (ServerState.Running or ServerState.Starting))
        {
            ServerText.Text = "ComfyUI is not running.";
            SummaryText.Text = string.Empty;
            RunningList.ItemsSource = null;
            PendingList.ItemsSource = null;
            RunningEmpty.Visibility = Visibility.Visible;
            PendingEmpty.Visibility = Visibility.Visible;
            return;
        }

        _loading = true;
        try
        {
            var snapshot = await services.Client.GetQueueAsync();
            if (snapshot is null)
            {
                ServerText.Text = "Queue is unavailable.";
                return;
            }

            ServerText.Text = services.ExternalServer
                ? $"External server :{services.Client.Port}"
                : $":{services.Client.Port}";
            SummaryText.Text = $"{snapshot.Running.Count} running · {snapshot.Pending.Count} pending";
            RunningList.ItemsSource = snapshot.Running.Select(entry => entry.Title).ToList();
            PendingList.ItemsSource = snapshot.Pending.Select(entry => entry.Title).ToList();
            RunningEmpty.Visibility = snapshot.Running.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PendingEmpty.Visibility = snapshot.Pending.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _loading = false;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshQueueAsync();

    private async void Interrupt_Click(object sender, RoutedEventArgs e)
    {
        if (!await AppServices.Current.Client.InterruptAsync())
        {
            AppServices.Current.Notify("Interrupt", "Server did not accept the request.", true);
            return;
        }
        await RefreshQueueAsync();
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        await AppServices.Current.ClearQueueAsync();
        await RefreshQueueAsync();
    }
}
