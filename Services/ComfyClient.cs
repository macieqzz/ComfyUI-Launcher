using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ComfyLauncher.Services;

public sealed class ComfyClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly object _sync = new();
    private CancellationTokenSource? _socketCancellation;

    public event Action<int?>? ProgressChanged;
    public event Action<int?>? QueueChanged;
    public event Action? ExecutionFinished;

    public string Host { get; private set; } = "127.0.0.1";
    public int Port { get; private set; } = 8188;

    public Uri WebUri => new($"http://{Host}:{Port}/");

    public ComfyClient()
    {
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
    }

    public void UpdateEndpoint(string arguments)
    {
        var host = "127.0.0.1";
        var port = 8188;
        var parts = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i] == "--port" && i + 1 < parts.Length && int.TryParse(parts[i + 1], out var parsedPort))
                port = parsedPort;
            if (parts[i] == "--listen" && i + 1 < parts.Length)
                host = parts[i + 1];
        }

        if (host is "0.0.0.0" or "::" or "[::]")
            host = "127.0.0.1";

        if (host == Host && port == Port)
            return;

        Host = host;
        Port = port;
        StopWebSocket();
    }

    public async Task<bool> PingAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        try
        {
            using var response = await _http.GetAsync(new Uri(WebUri, "system_stats"), timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<bool> PathAvailableAsync(string relativePath)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await _http.GetAsync(new Uri(WebUri, relativePath), timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<bool> ClearQueueAsync()
    {
        return await PostAsync("queue", new { clear = true });
    }

    public async Task<bool> FreeMemoryAsync()
    {
        return await PostAsync("free", new { unload_models = true, free_memory = true });
    }

    private async Task<bool> PostAsync(string path, object body)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(new Uri(WebUri, path), body);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    public void StartWebSocket()
    {
        lock (_sync)
        {
            if (_socketCancellation is not null)
                return;
            _socketCancellation = new CancellationTokenSource();
            var token = _socketCancellation.Token;
            _ = Task.Run(() => RunWebSocketAsync(token), token);
        }
    }

    public void StopWebSocket()
    {
        CancellationTokenSource? cancellation;
        lock (_sync)
        {
            cancellation = _socketCancellation;
            _socketCancellation = null;
        }

        if (cancellation is null)
            return;

        cancellation.Cancel();
        cancellation.Dispose();
        ProgressChanged?.Invoke(null);
    }

    private async Task RunWebSocketAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                await socket.ConnectAsync(
                    new Uri($"ws://{Host}:{Port}/ws?clientId={Guid.NewGuid()}"), cancellationToken);

                var buffer = new byte[64 * 1024];
                using var message = new MemoryStream();
                while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
                {
                    var result = await socket.ReceiveAsync(buffer, cancellationToken);
                    if (result.MessageType == WebSocketMessageType.Close)
                        break;
                    if (result.MessageType == WebSocketMessageType.Binary)
                        continue;

                    message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage)
                        continue;

                    var json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                    message.SetLength(0);
                    HandleMessage(json);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (WebSocketException)
            {
            }
            catch (HttpRequestException)
            {
            }

            ProgressChanged?.Invoke(null);
            try
            {
                await Task.Delay(3000, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void HandleMessage(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type))
                return;
            if (!root.TryGetProperty("data", out var data))
                return;

            switch (type.GetString())
            {
                case "progress":
                    if (data.TryGetProperty("value", out var value) && data.TryGetProperty("max", out var max) &&
                        max.GetInt32() > 0)
                        ProgressChanged?.Invoke(value.GetInt32() * 100 / max.GetInt32());
                    break;
                case "executing":
                    if (!data.TryGetProperty("node", out var node) || node.ValueKind == JsonValueKind.Null)
                    {
                        ProgressChanged?.Invoke(null);
                        ExecutionFinished?.Invoke();
                    }
                    break;
                case "status":
                    if (data.TryGetProperty("status", out var status) &&
                        status.TryGetProperty("exec_info", out var info) &&
                        info.TryGetProperty("queue_remaining", out var remaining))
                        QueueChanged?.Invoke(remaining.GetInt32());
                    break;
            }
        }
        catch (JsonException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    public async Task<bool> InterruptAsync()
    {
        return await PostAsync("interrupt", new { });
    }

    public async Task<QueueSnapshot?> GetQueueAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var response = await _http.GetAsync(new Uri(WebUri, "queue"), timeout.Token);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            if (!document.RootElement.TryGetProperty("queue_running", out var running) ||
                !document.RootElement.TryGetProperty("queue_pending", out var pending))
                return null;

            return new QueueSnapshot(ParseEntries(running), ParseEntries(pending));
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<QueueEntry> ParseEntries(JsonElement array)
    {
        var entries = new List<QueueEntry>();
        if (array.ValueKind != JsonValueKind.Array)
            return entries;

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 3)
                continue;

            var number = item[0].ValueKind == JsonValueKind.Number && item[0].TryGetInt32(out var parsed)
                ? parsed
                : 0;
            var id = item[1].ValueKind == JsonValueKind.String ? item[1].GetString() ?? string.Empty : string.Empty;
            var nodes = item[2].ValueKind == JsonValueKind.Object ? item[2].EnumerateObject().Count() : 0;
            entries.Add(new QueueEntry(number, id, nodes));
        }

        return entries;
    }

    public void Dispose()
    {
        StopWebSocket();
        _http.Dispose();
    }
}
