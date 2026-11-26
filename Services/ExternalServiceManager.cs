namespace ComfyLauncher.Services;

public sealed class ExternalServiceManager : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    private readonly List<ExternalService> _services = [];
    private CancellationTokenSource? _monitor;

    public IReadOnlyList<ExternalService> Services => _services;

    public event Action? Changed;
    public event Action<string, string>? ServiceFailed;

    public void Initialize(IReadOnlyList<ExternalServiceSettings> settings)
    {
        foreach (var service in settings)
            AddService(service);

        _monitor = new CancellationTokenSource();
        _ = MonitorAsync(_monitor.Token);
        _ = StartAutoServicesAsync(_monitor.Token);
    }

    public void ApplySettings(IReadOnlyList<ExternalServiceSettings> settings)
    {
        foreach (var service in settings)
        {
            var existing = _services.FirstOrDefault(item => item.Settings.Key == service.Key);
            if (existing is null)
                AddService(service);
            else
                existing.UpdateSettings(service);
        }
    }

    private void AddService(ExternalServiceSettings settings)
    {
        var service = new ExternalService(settings, _http);
        service.Changed += () => Changed?.Invoke();
        service.Failed += (name, message) => ServiceFailed?.Invoke(name, message);
        _services.Add(service);
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            foreach (var service in _services)
                await service.RefreshAsync();

            try
            {
                await Task.Delay(2000, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task StartAutoServicesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(3000, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        foreach (var service in _services.Where(service => service.Settings.AutoStart))
            service.Start();
    }

    public void StartAll()
    {
        foreach (var service in _services)
            service.Start();
    }

    public async Task StopAllAsync()
    {
        foreach (var service in _services)
            await service.StopAsync();
    }

    public void StopAll()
    {
        foreach (var service in _services)
            service.Stop();
    }

    public void Dispose()
    {
        _monitor?.Cancel();
        foreach (var service in _services)
            service.Dispose();
        _http.Dispose();
    }
}
