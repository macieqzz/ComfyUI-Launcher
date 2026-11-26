using System.Text;
using System.Text.Json;
using ComfyLauncher.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.UI.Core;

namespace ComfyLauncher.Controls;

public sealed partial class ComfysChatPanel : UserControl
{
    private const int HistoryLimit = 200;
    private const int ContextCharLimit = 40000;
    private static readonly string HistoryFile = Path.Combine(AppPaths.DataDirectory, "comfys-chat.json");

    private readonly List<ChatMessage> _history = [];
    private ComfysChatService? _service;
    private CancellationTokenSource? _sendCancellation;
    private bool _busy;
    private bool _loadingModels;

    public ComfysChatPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_service is null)
        {
            _service = new ComfysChatService(AppServices.Current.Settings.ComfyRoot ?? "");
            LoadHistory();
        }

        LoadModels();
    }

    private void LoadHistory()
    {
        if (File.Exists(HistoryFile))
        {
            try
            {
                var messages = JsonSerializer.Deserialize<List<ChatMessage>>(File.ReadAllText(HistoryFile));
                if (messages is not null)
                {
                    foreach (var message in messages.TakeLast(HistoryLimit))
                    {
                        if (string.IsNullOrWhiteSpace(message.Content))
                            continue;
                        _history.Add(message);
                        AddBubble(message.Role == "user" ? "You" : "Comfys", message.Content, false);
                    }
                }
            }
            catch (JsonException)
            {
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        if (_history.Count == 0)
            AddBubble("Comfys", "How can I help you?", false);
    }

    private void SaveHistory()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            File.WriteAllText(HistoryFile,
                JsonSerializer.Serialize(_history.TakeLast(HistoryLimit).ToList()));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private List<ChatMessage> RecentHistory()
    {
        var selected = new List<ChatMessage>();
        var chars = 0;
        for (var index = _history.Count - 1; index >= 0; index--)
        {
            var message = _history[index];
            chars += message.Content.Length;
            if (selected.Count > 0 && chars > ContextCharLimit)
                break;
            selected.Add(message);
        }

        selected.Reverse();
        return selected;
    }

    private void LoadModels()
    {
        if (_service is null || _loadingModels)
            return;

        _loadingModels = true;
        try
        {
            var models = _service.GetModels();
            ModelBox.ItemsSource = models;
            ModelBox.PlaceholderText = models.Count == 0 ? "OpenRouter not configured" : "Model";
            ModelBox.SelectedItem = models.FirstOrDefault();
        }
        finally
        {
            _loadingModels = false;
        }
    }

    private void Model_GotFocus(object sender, RoutedEventArgs e) => LoadModels();

    private async Task SendAsync()
    {
        if (_busy || _service is null)
            return;

        var model = ModelBox.SelectedItem as string;
        if (string.IsNullOrEmpty(model))
        {
            AddBubble("Error",
                "OpenRouter is not configured. Set api_key and model in custom_nodes/Comfyui-Deepseek/config.json.",
                true);
            return;
        }

        var text = InputBox.Text.Trim();
        if (text.Length == 0)
            return;

        InputBox.Text = string.Empty;
        AddBubble("You", text, false);
        _history.Add(new ChatMessage("user", text));
        SaveHistory();

        _busy = true;
        SendButton.IsEnabled = false;
        var bubble = AddStreamingBubble("Comfys", out var body);
        var streamed = new StringBuilder();
        _sendCancellation = new CancellationTokenSource();

        try
        {
            var reply = await _service.CompleteAsync(
                RecentHistory(),
                model,
                action => DispatcherQueue.TryEnqueue(() => AddAction(action)),
                delta => DispatcherQueue.TryEnqueue(() =>
                {
                    streamed.Append(delta);
                    body.Text = streamed.ToString();
                    ScrollToEnd();
                }),
                _sendCancellation.Token);

            body.Text = reply.Length == 0 ? "(empty reply)" : reply;
            _history.Add(new ChatMessage("assistant", reply));
            SaveHistory();
        }
        catch (OperationCanceledException)
        {
            AddAction("Stopped.");
        }
        catch (Exception ex)
        {
            MessagesPanel.Children.Remove(bubble);
            AddBubble("Error", ex.Message, true);
        }
        finally
        {
            _sendCancellation?.Dispose();
            _sendCancellation = null;
            _busy = false;
            SendButton.IsEnabled = true;
        }
    }

    private Border AddStreamingBubble(string role, out TextBlock body)
    {
        var panel = new StackPanel { Spacing = 5 };
        panel.Children.Add(new TextBlock { Text = role, Style = (Style)Resources["RoleText"] });
        body = new TextBlock { Style = (Style)Resources["MessageText"] };
        panel.Children.Add(body);

        var border = new Border { Style = (Style)Resources["Bubble"], Child = panel };
        MessagesPanel.Children.Add(border);
        ScrollToEnd();
        return border;
    }

    private Border AddBubble(string role, string text, bool error)
    {
        var panel = new StackPanel { Spacing = 5 };
        panel.Children.Add(new TextBlock { Text = role, Style = (Style)Resources["RoleText"] });
        panel.Children.Add(new TextBlock
        {
            Text = text,
            Style = (Style)Resources[error ? "ErrorText" : "MessageText"]
        });

        var border = new Border { Style = (Style)Resources["Bubble"], Child = panel };
        MessagesPanel.Children.Add(border);
        ScrollToEnd();
        return border;
    }

    private void AddAction(string text)
    {
        MessagesPanel.Children.Add(new TextBlock
        {
            Text = text,
            Style = (Style)Resources["ActionText"]
        });
        ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        DispatcherQueue.TryEnqueue(() => ChatScroll.ChangeView(null, ChatScroll.ScrollableHeight, null));
    }

    private void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

    private void Input_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            _sendCancellation?.Cancel();
            return;
        }

        if (e.Key != Windows.System.VirtualKey.Enter)
            return;

        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift);
        if (shift.HasFlag(CoreVirtualKeyStates.Down))
            return;

        e.Handled = true;
        _ = SendAsync();
    }
}
