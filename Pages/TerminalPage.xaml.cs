using System.Text;
using System.Text.Json;
using ComfyLauncher.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.UI;

namespace ComfyLauncher.Pages;

public sealed partial class TerminalPage : Page
{
    private readonly StringBuilder _buffer = new();
    private readonly object _bufferLock = new();
    private readonly DispatcherQueueTimer _flush;
    private bool _ready;
    private bool _initialized;
    private bool _subscribed;

    public TerminalPage()
    {
        InitializeComponent();
        _flush = DispatcherQueue.CreateTimer();
        _flush.Interval = TimeSpan.FromMilliseconds(30);
        _flush.Tick += (_, _) => Flush();
        _flush.Start();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            AppServices.Current.Server.Output += OnOutput;
            AppServices.Current.StateChanged += OnStateChanged;
            _subscribed = true;
        }

        ApplyState();
        _flush.Start();

        if (_initialized)
            return;
        _initialized = true;

        await Terminal.EnsureCoreWebView2Async();
        Terminal.DefaultBackgroundColor = Color.FromArgb(255, 11, 15, 20);
        Terminal.CoreWebView2.Settings.AreDevToolsEnabled = false;
        Terminal.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        Terminal.CoreWebView2.Settings.IsStatusBarEnabled = false;

        var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        Terminal.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "comfy.launcher", assets, CoreWebView2HostResourceAccessKind.Allow);
        Terminal.CoreWebView2.WebMessageReceived += OnWebMessage;
        Terminal.Source = new Uri("https://comfy.launcher/terminal.html");
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _flush.Stop();
        if (!_subscribed)
            return;
        AppServices.Current.Server.Output -= OnOutput;
        AppServices.Current.StateChanged -= OnStateChanged;
        _subscribed = false;
    }

    private void OnOutput(string text)
    {
        lock (_bufferLock)
            _buffer.Append(text);
    }

    private void Flush()
    {
        string? chunk;
        lock (_bufferLock)
        {
            if (_buffer.Length == 0)
                return;
            chunk = _buffer.ToString();
            _buffer.Clear();
        }

        if (!_ready)
            return;
        Post(new { type = "data", data = chunk });
    }

    private void OnWebMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        var json = args.WebMessageAsJson;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type))
                return;

            switch (type.GetString())
            {
                case "ready":
                    _ready = true;
                    lock (_bufferLock)
                        _buffer.Clear();
                    var scrollback = AppServices.Current.Server.Scrollback;
                    if (scrollback.Length > 0)
                        Post(new { type = "data", data = scrollback });
                    break;
                case "navigate":
                    if (root.TryGetProperty("tag", out var tag) && tag.GetString() is { } target)
                        App.MainWindow?.NavigateTo(target);
                    break;
            }
        }
        catch (JsonException)
        {
        }
    }

    private void Post(object message)
    {
        if (!_ready || Terminal.CoreWebView2 is null)
            return;
        Terminal.CoreWebView2.PostWebMessageAsString(JsonSerializer.Serialize(message));
    }

    private void OnStateChanged()
    {
        DispatcherQueue.TryEnqueue(ApplyState);
    }

    private void ApplyState()
    {
        var services = AppServices.Current;
        var state = services.State;
        StateText.Text = state switch
        {
            ServerState.Running => services.ExternalServer
                ? $"running (external pid {services.ServerProcessId?.ToString() ?? "?"})"
                : "running",
            ServerState.Starting => "starting",
            ServerState.Stopping => "stopping",
            ServerState.Error => "error",
            _ => "stopped"
        };

        StartButton.IsEnabled = state is ServerState.Stopped or ServerState.Error && !services.ExternalServer;
        StopButton.IsEnabled = state is ServerState.Running or ServerState.Starting;
        RestartButton.IsEnabled = state is ServerState.Running or ServerState.Starting or ServerState.Error;
    }

    private void Start_Click(object sender, RoutedEventArgs e) => AppServices.Current.Start();

    private async void Stop_Click(object sender, RoutedEventArgs e) => await AppServices.Current.StopAsync();

    private async void Restart_Click(object sender, RoutedEventArgs e) => await AppServices.Current.RestartAsync();

    private void FixErrors_Click(object sender, RoutedEventArgs e) => AppServices.Current.FixTerminalErrors();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        lock (_bufferLock)
            _buffer.Clear();
        Post(new { type = "clear" });
    }
}
