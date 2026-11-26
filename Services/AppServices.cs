using System.Diagnostics;

namespace ComfyLauncher.Services;

public sealed class AppServices
{
    public static AppServices Current { get; } = new();

    public LauncherSettings Settings { get; private set; } = new();
    public ComfyProcess Server { get; } = new();
    public ComfyClient Client { get; } = new();
    public StatsService Stats { get; } = new();
    public ExternalServiceManager ExternalServices { get; } = new();

    public ServerState State { get; private set; } = ServerState.Stopped;
    public bool ExternalServer { get; private set; }
    public int? ServerProcessId => _listenerPid ?? Server.ProcessId;
    public int? Progress { get; private set; }
    public int? QueueRemaining { get; private set; }
    public StatsSnapshot? LatestStats { get; private set; }
    public DateTime StartedAt { get; private set; }

    public event Action? StateChanged;
    public event Action? SettingsChanged;
    public event Action<StatsSnapshot>? StatsChanged;
    public event Action<int?>? ProgressChanged;
    public event Action<int?>? QueueChanged;
    public event Action<string, string, bool>? Notification;

    private CancellationTokenSource? _monitor;
    private int? _listenerPid;
    private bool _socketOn;
    private bool _initialized;
    private bool _wasGenerating;
    private DateTime _generationStarted;

    public void Initialize()
    {
        if (_initialized)
            return;
        _initialized = true;

        Environment.SetEnvironmentVariable("TERM", "xterm-256color");
        Environment.SetEnvironmentVariable("COLORTERM", "truecolor");
        Environment.SetEnvironmentVariable("PYTHONIOENCODING", "utf-8");

        Settings = LauncherSettings.Load();
        var root = Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root) || !AppPaths.IsComfyRoot(root))
            root = AppPaths.FindComfyRoot();
        Settings.ComfyRoot = root;

        if (string.IsNullOrWhiteSpace(Settings.PythonPath) || !File.Exists(Settings.PythonPath))
            Settings.PythonPath = AppPaths.FindPython(root);

        Client.UpdateEndpoint(Settings.Arguments);
        Server.Changed += OnServerChanged;
        Stats.Updated += OnStats;
        Client.ProgressChanged += OnProgress;
        Client.QueueChanged += OnQueue;
        Client.ExecutionFinished += OnExecutionFinished;
        ExternalServices.Initialize(Settings.Services);
        ExternalServices.ServiceFailed += (name, message) => Notify($"{name} failed", message, true);

        _monitor = new CancellationTokenSource();
        _ = MonitorAsync(_monitor.Token);

        if (Settings.StartOnLaunch)
            _ = StartOnLaunchAsync();
    }

    private async Task StartOnLaunchAsync()
    {
        await Task.Delay(2500);
        if (State == ServerState.Stopped && !ExternalServer)
            Start();
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var alive = await Client.PingAsync();
            RefreshState(alive);
            try
            {
                await Task.Delay(1000, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void RefreshState(bool httpAlive)
    {
        var processAlive = Server.IsAlive;
        var wasExternal = ExternalServer;
        ExternalServer = !processAlive && httpAlive;
        _listenerPid = httpAlive ? PortOwner.FindListener(Client.Port) : null;
        if (ExternalServer && !wasExternal)
            Server.AttachLog();
        else if (!ExternalServer && wasExternal && !processAlive)
            Server.Detach();

        var state = State == ServerState.Stopping
            ? ServerState.Stopping
            : processAlive
                ? httpAlive ? ServerState.Running : ServerState.Starting
                : httpAlive
                    ? ServerState.Running
                    : Server.State == ServerState.Error ? ServerState.Error : ServerState.Stopped;

        if (state == ServerState.Running && !_socketOn)
        {
            Client.StartWebSocket();
            _socketOn = true;
        }
        else if (state != ServerState.Running && _socketOn)
        {
            Client.StopWebSocket();
            _socketOn = false;
            _wasGenerating = false;
        }

        if (state == State)
            return;
        State = state;
        StateChanged?.Invoke();
    }

    private void OnServerChanged()
    {
        if (Server.State is not (ServerState.Error or ServerState.Stopped))
            return;
        if (Server.State == ServerState.Error)
            Notify("ComfyUI stopped", "The server exited unexpectedly. Check the terminal for details.", true);
        State = Server.State;
        StateChanged?.Invoke();
    }

    private void OnStats(StatsSnapshot snapshot)
    {
        LatestStats = snapshot;
        StatsChanged?.Invoke(snapshot);
    }

    private void OnProgress(int? progress)
    {
        if (progress is not null && !_wasGenerating)
        {
            _wasGenerating = true;
            _generationStarted = DateTime.UtcNow;
        }

        Progress = progress;
        ProgressChanged?.Invoke(progress);
    }

    private void OnExecutionFinished()
    {
        if (!_wasGenerating)
            return;

        _wasGenerating = false;
        if (!Settings.NotifyOnComplete)
            return;

        var elapsed = DateTime.UtcNow - _generationStarted;
        var duration = elapsed.TotalHours >= 1 ? $"{elapsed:hh\\:mm\\:ss}" : $"{elapsed:mm\\:ss}";
        Notify("Generation complete", $"Finished in {duration}.", false);
    }

    private void OnQueue(int? remaining)
    {
        QueueRemaining = remaining;
        QueueChanged?.Invoke(remaining);
    }

    public void Start()
    {
        if (State is ServerState.Running or ServerState.Starting or ServerState.Stopping)
            return;

        var root = Settings.ComfyRoot;
        var python = Settings.PythonPath;
        if (string.IsNullOrWhiteSpace(root) || !AppPaths.IsComfyRoot(root))
        {
            Notify("ComfyUI folder not found",
                "Set the ComfyUI folder in Settings. It must contain main.py and the comfy folder.", true);
            return;
        }

        var mainScript = AppPaths.FindMainScript(root);
        if (!File.Exists(mainScript))
        {
            Notify("main.py not found", $"Expected {mainScript}", true);
            return;
        }

        if (string.IsNullOrWhiteSpace(python) || (!File.Exists(python) && python != "python.exe"))
        {
            Notify("Python not found", "Set the Python executable in Settings.", true);
            return;
        }

        Client.UpdateEndpoint(Settings.Arguments);
        _listenerPid = null;
        StartedAt = DateTime.UtcNow;
        State = ServerState.Starting;
        StateChanged?.Invoke();
        Server.Start(python, mainScript, Settings.Arguments, root);

        if (Settings.OpenBrowserOnStart)
            _ = OpenBrowserWhenReadyAsync();
    }

    private async Task OpenBrowserWhenReadyAsync()
    {
        for (var i = 0; i < 120; i++)
        {
            if (State == ServerState.Running)
            {
                OpenBrowser();
                return;
            }
            if (State is ServerState.Stopped or ServerState.Error)
                return;
            await Task.Delay(1000);
        }
    }

    public async Task StopAsync()
    {
        if (ExternalServer)
        {
            State = ServerState.Stopping;
            StateChanged?.Invoke();
            var result = await Task.Run(() => PortOwner.TryStop(Client.Port));
            if (result == PortStopResult.Stopped || result == PortStopResult.NotFound)
            {
                ExternalServer = false;
                _listenerPid = null;
                State = ServerState.Stopped;
            }
            else
            {
                State = ServerState.Running;
                Notify("ComfyUI", "Could not stop the external server process.", true);
            }
            StateChanged?.Invoke();
            return;
        }

        State = ServerState.Stopping;
        StateChanged?.Invoke();
        await Task.Run(() =>
        {
            Server.Stop();
            State = ServerState.Stopped;
            StateChanged?.Invoke();
        });
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await Task.Delay(400);
        Start();
    }

    public void OpenBrowser()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Client.WebUri.ToString()) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Notify("Cannot open browser", ex.Message, true);
        }
    }

    public async Task ClearQueueAsync()
    {
        if (!await Client.ClearQueueAsync())
            Notify("Queue", "Server did not accept the request.", true);
    }

    public async Task FreeMemoryAsync()
    {
        if (!await Client.FreeMemoryAsync())
            Notify("VRAM", "Server did not accept the request.", true);
    }

    public void ApplySettings(LauncherSettings settings)
    {
        Settings = settings;
        settings.Save();
        StartupRegistration.Set(settings.RunAtStartup);
        Client.UpdateEndpoint(settings.Arguments);
        ExternalServices.ApplySettings(settings.Services);
        SettingsChanged?.Invoke();
    }

    public void StartAiServices() => ExternalServices.StartAll();

    public Task StopAiServicesAsync() => ExternalServices.StopAllAsync();

    public void OpenOutputFolder() => OpenFolder("output");

    public void OpenInputFolder() => OpenFolder("input");

    public void OpenCustomNodesFolder() => OpenFolder("custom_nodes");

    public void OpenModelsFolder() => OpenFolder("models");

    public void OpenWorkflowsFolder() => OpenFolder("user/default/workflows");

    public void FixTerminalErrors()
    {
        var root = Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root) || !AppPaths.IsComfyRoot(root))
        {
            Notify("ComfyUI folder not found", "Set the ComfyUI folder in Settings.", true);
            return;
        }

        var error = OmpFixer.Launch(root, Server.Scrollback);
        if (error is not null)
            Notify("Fix with omp", error, true);
    }

    public void OpenFolder(string relativePath)
    {
        var root = Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            Notify("ComfyUI folder not found", "Set the ComfyUI folder in Settings.", true);
            return;
        }

        var path = Path.Combine(root, relativePath);
        if (!Directory.Exists(path))
        {
            Notify("Folder not found", path, true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Notify("Cannot open folder", ex.Message, true);
        }
    }

    public void OpenLogs()
    {
        var root = Settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            Notify("ComfyUI folder not found", "Set the ComfyUI folder in Settings.", true);
            return;
        }

        var log = Path.Combine(root, "user", "comfyui.log");
        if (!File.Exists(log))
        {
            OpenFolder("user");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(log) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Notify("Cannot open log", ex.Message, true);
        }
    }

    public void Notify(string title, string message, bool warning)
    {
        Notification?.Invoke(title, message, warning);
    }

    public void Shutdown()
    {
        _monitor?.Cancel();
        Server.Detach();
        Client.Dispose();
        Stats.Dispose();
        ExternalServices.StopAll();
        ExternalServices.Dispose();
    }
}
