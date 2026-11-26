using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ComfyLauncher.Services;

public sealed record ChatMessage(string Role, string Content);

public sealed class ComfysChatService
{
    private const string ToolPrompt =
        "You are Comfys inside the ComfyUI Launcher.\n" +
        "You can inspect and edit ComfyUI workflow files in the user workflows folder with " +
        "list_workflows, read_workflow, set_workflow_value, and write_workflow.\n" +
        "Workflow files are ComfyUI JSON with \"nodes\" and \"links\". Always read a workflow before " +
        "editing it and preserve unrelated nodes.\n" +
        "Never overwrite a workflow: each write creates a new file with -v1, -v2, ... and returns " +
        "the new file name. Report that name.\n" +
        "Prefer set_workflow_value for small edits (one field at a time). Use write_workflow only " +
        "when creating a workflow or fully replacing it.\n" +
        "You have live web access through the openrouter:web_search and openrouter:web_fetch " +
        "server tools. Use them whenever the user asks for current information, prompt examples " +
        "for a model or LoRA, or anything you cannot answer from the workflows. Cite the source " +
        "URLs you used.\n" +
        "Use the tools for any workflow change. Only report a change after a successful tool result. " +
        "Keep replies short.";

    private sealed class ToolCall
    {
        public string Id = "";
        public string Name = "";
        public string ArgumentsText = "";
    }

    private sealed class ChatConfig
    {
        public string ApiKey { get; set; } = "";
        public string BaseUrl { get; set; } = "https://openrouter.ai/api/v1";
        public string Model { get; set; } = "deepseek/deepseek-v4.1-flash-1017";
        public string SystemPrompt { get; set; } = "";
    }

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    private readonly string _configPath;
    private readonly string _workflowsRoot;

    public ComfysChatService(string comfyRoot)
    {
        _configPath = Path.Combine(comfyRoot ?? "", "custom_nodes", "Comfyui-Deepseek", "config.json");
        _workflowsRoot = Path.Combine(comfyRoot ?? "", "user", "default", "workflows");
    }

    public IReadOnlyList<string> GetModels()
    {
        var config = LoadConfig();
        return string.IsNullOrWhiteSpace(config.Model) ? [] : [config.Model];
    }

    public async Task<string> CompleteAsync(
        IReadOnlyList<ChatMessage> history,
        string model,
        Action<string>? onAction,
        Action<string>? onDelta,
        CancellationToken cancellationToken)
    {
        var config = LoadConfig();
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException(
                "OpenRouter is not configured. Set api_key in custom_nodes/Comfyui-Deepseek/config.json.");

        var messages = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "system",
                ["content"] = SystemText(config.SystemPrompt)
            }
        };

        foreach (var message in history)
        {
            messages.Add(new JsonObject
            {
                ["role"] = message.Role,
                ["content"] = message.Content
            });
        }

        var payload = new JsonObject
        {
            ["model"] = string.IsNullOrWhiteSpace(model) ? config.Model : model,
            ["messages"] = messages,
            ["temperature"] = 0.7,
            ["max_tokens"] = 8192,
            ["stream"] = true,
            ["tools"] = BuildTools(),
            ["reasoning"] = new JsonObject { ["enabled"] = false }
        };

        var total = new StringBuilder();

        for (var round = 0; round < 6; round++)
        {
            var (content, calls) = await StreamAsync(config, payload, onDelta, cancellationToken)
                .ConfigureAwait(false);
            total.Append(content);

            if (calls.Count == 0)
                return total.ToString();

            var assistant = new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = content.Length == 0 ? null : content
            };
            var callArray = new JsonArray();
            foreach (var call in calls)
            {
                callArray.Add(new JsonObject
                {
                    ["id"] = call.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = call.Name,
                        ["arguments"] = call.ArgumentsText
                    }
                });
            }

            assistant["tool_calls"] = callArray;
            messages.Add(assistant);

            foreach (var call in calls)
            {
                string result;
                try
                {
                    result = ExecuteTool(call.Name, ParseArguments(call.ArgumentsText));
                }
                catch (Exception ex)
                {
                    result = "Tool failed: " + ex.Message;
                }

                onAction?.Invoke(DescribeAction(call.Name, ParseArguments(call.ArgumentsText)));
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = call.Id,
                    ["content"] = result
                });
            }
        }

        return total.Length > 0
            ? total.ToString()
            : "The model did not produce a final answer after several tool calls.";
    }

    private async Task<(string Content, List<ToolCall> Calls)> StreamAsync(
        ChatConfig config,
        JsonObject payload,
        Action<string>? onDelta,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(config.BaseUrl))
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        request.Headers.TryAddWithoutValidation("HTTP-Referer", "https://github.com/comfyanonymous/ComfyUI");
        request.Headers.TryAddWithoutValidation("X-Title", "ComfyUI Launcher");

        using var response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"OpenRouter {(int)response.StatusCode}: {ReadError(body)}");
        }

        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream",
                StringComparison.OrdinalIgnoreCase))
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ReadCompletion(body, onDelta);
        }

        var content = new StringBuilder();
        var calls = new Dictionary<int, ToolCall>();

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var data = line[5..].Trim();
            if (data == "[DONE]")
                break;

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(data);
            }
            catch (JsonException)
            {
                continue;
            }

            var delta = node?["choices"]?[0]?["delta"];
            if (delta is null)
                continue;

            if (delta["content"] is JsonNode piece)
            {
                var text = piece.ToString();
                if (text.Length > 0)
                {
                    content.Append(text);
                    onDelta?.Invoke(text);
                }
            }

            if (delta["tool_calls"] is not JsonArray toolDeltas)
                continue;

            foreach (var part in toolDeltas)
            {
                var index = int.TryParse(part?["index"]?.ToString(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : 0;
                if (!calls.TryGetValue(index, out var call))
                {
                    call = new ToolCall();
                    calls[index] = call;
                }

                var id = part?["id"]?.ToString();
                if (!string.IsNullOrEmpty(id))
                    call.Id = id;
                var name = part?["function"]?["name"]?.ToString();
                if (!string.IsNullOrEmpty(name))
                    call.Name = name;
                var arguments = part?["function"]?["arguments"]?.ToString();
                if (!string.IsNullOrEmpty(arguments))
                    call.ArgumentsText += arguments;
            }
        }

        return (content.ToString(),
            calls.OrderBy(entry => entry.Key).Select(entry => entry.Value)
                .Where(call => call.Name.Length > 0).ToList());
    }

    private static (string Content, List<ToolCall> Calls) ReadCompletion(
        string body, Action<string>? onDelta)
    {
        var message = JsonNode.Parse(body)?["choices"]?[0]?["message"];
        var content = message?["content"]?.ToString() ?? "";
        if (content.Length > 0)
            onDelta?.Invoke(content);

        var calls = new List<ToolCall>();
        if (message?["tool_calls"] is JsonArray array)
        {
            foreach (var node in array)
            {
                var call = new ToolCall
                {
                    Id = node?["id"]?.ToString() ?? "",
                    Name = node?["function"]?["name"]?.ToString() ?? "",
                    ArgumentsText = node?["function"]?["arguments"]?.ToString() ?? ""
                };
                calls.Add(call);
            }
        }

        return (content, calls);
    }

    private ChatConfig LoadConfig()
    {
        var config = new ChatConfig();
        if (!File.Exists(_configPath))
            return config;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(_configPath)) is not JsonObject root)
                return config;

            config.ApiKey = Str(root["api_key"]) ?? config.ApiKey;
            config.BaseUrl = Str(root["base_url"]) ?? config.BaseUrl;
            config.Model = Str(root["model"]) ?? config.Model;
            config.SystemPrompt = Str(root["system_prompt"]) ?? config.SystemPrompt;
        }
        catch (JsonException)
        {
        }
        catch (IOException)
        {
        }

        return config;
    }

    private static string SystemText(string customPrompt) =>
        string.IsNullOrWhiteSpace(customPrompt)
            ? ToolPrompt
            : customPrompt.Trim() + "\n\n" + ToolPrompt;

    private string ExecuteTool(string name, JsonObject arguments) => name switch
    {
        "list_workflows" => ListWorkflows(),
        "read_workflow" => ReadWorkflow(arguments["name"]?.ToString() ?? ""),
        "set_workflow_value" => SetWorkflowValue(
            arguments["name"]?.ToString() ?? "",
            arguments["path"]?.ToString() ?? "",
            arguments["value"]),
        "write_workflow" => WriteWorkflow(
            arguments["name"]?.ToString() ?? "",
            ContentText(arguments["content"])),
        _ => $"Unknown tool: {name}"
    };

    private string ListWorkflows()
    {
        if (!Directory.Exists(_workflowsRoot))
            return "Workflows folder not found.";

        try
        {
            var files = Directory.EnumerateFiles(_workflowsRoot, "*.json", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(_workflowsRoot, path).Replace('\\', '/'))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Take(200)
                .ToList();

            return files.Count == 0 ? "No workflows found." : string.Join("\n", files);
        }
        catch (IOException ex)
        {
            return ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ex.Message;
        }
    }

    private string ReadWorkflow(string name)
    {
        var path = ResolveWorkflowPath(name);
        if (path is null)
            return "Invalid workflow name. Use a .json path inside the workflows folder.";
        if (!File.Exists(path))
            return "Workflow not found: " + name;

        try
        {
            var text = File.ReadAllText(path);
            return text.Length <= 100_000 ? text : text[..100_000] + "\n… (truncated)";
        }
        catch (IOException ex)
        {
            return ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ex.Message;
        }
    }

    private string SetWorkflowValue(string name, string path, JsonNode? value)
    {
        var file = ResolveWorkflowPath(name);
        if (file is null)
            return "Invalid workflow name. Use a .json path inside the workflows folder.";
        if (!File.Exists(file))
            return "Workflow not found: " + name;
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/'))
            return "Invalid path. Use a JSON Pointer like /nodes/3/widgets_values/text.";

        var (output, outputName) = VersionedPath(name);
        if (output is null)
            return "Could not create a versioned workflow name.";

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(file));
        }
        catch (JsonException ex)
        {
            return "Invalid workflow JSON: " + ex.Message;
        }

        if (root is null)
            return "Workflow is empty.";

        var segments = path.Split('/').Skip(1).Select(UnescapePointer).ToArray();
        if (segments.Length == 0)
            return "Invalid path.";

        var parent = Traverse(root, segments[..^1], out var error);
        if (parent is null)
            return error ?? "Path not found.";

        var key = segments[^1];
        if (parent is JsonObject obj)
        {
            obj[key] = value?.DeepClone();
        }
        else if (parent is JsonArray array)
        {
            if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ||
                index < 0 || index >= array.Count)
                return "Array index out of range.";
            array[index] = value?.DeepClone();
        }
        else
        {
            return "Path does not point into an object or array.";
        }

        try
        {
            var directory = Path.GetDirectoryName(output);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(output, root.ToJsonString());
            return $"Updated {name} -> {outputName} at {path}.";
        }
        catch (IOException ex)
        {
            return ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ex.Message;
        }
    }

    private static JsonNode? Traverse(JsonNode root, string[] segments, out string? error)
    {
        error = null;
        var current = root;
        foreach (var segment in segments)
        {
            if (current is JsonObject obj)
            {
                if (!obj.TryGetPropertyValue(segment, out var child) || child is null)
                {
                    error = "Path not found: " + segment;
                    return null;
                }

                current = child;
            }
            else if (current is JsonArray array)
            {
                if (!int.TryParse(segment, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ||
                    index < 0 || index >= array.Count)
                {
                    error = "Array index out of range: " + segment;
                    return null;
                }

                current = array[index];
            }
            else
            {
                error = "Path does not point into an object or array.";
                return null;
            }
        }

        return current;
    }

    private static string UnescapePointer(string segment) =>
        segment.Replace("~1", "/").Replace("~0", "~");

    private string WriteWorkflow(string name, string content)
    {
        var (path, outputName) = VersionedPath(name);
        if (path is null)
            return "Invalid workflow name. Use a .json path inside the workflows folder.";

        try
        {
            JsonNode.Parse(content);
        }
        catch (JsonException ex)
        {
            return "Invalid workflow JSON: " + ex.Message;
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, content);
            return $"Wrote {outputName} ({content.Length} chars).";
        }
        catch (IOException ex)
        {
            return ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ex.Message;
        }
    }

    private (string? Path, string Name) VersionedPath(string name)
    {
        var requested = ResolveWorkflowPath(name);
        if (requested is null)
            return (null, "");

        var directory = Path.GetDirectoryName(requested);
        if (string.IsNullOrEmpty(directory))
            return (null, "");

        var fileName = Path.GetFileNameWithoutExtension(requested);
        var baseName = Regex.Replace(fileName, @"-v\d+$", "", RegexOptions.IgnoreCase);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = fileName;

        for (var version = 1; ; version++)
        {
            var candidate = Path.Combine(directory, $"{baseName}-v{version}.json");
            if (File.Exists(candidate))
                continue;

            return (candidate, Path.GetRelativePath(_workflowsRoot, candidate).Replace('\\', '/'));
        }
    }

    private string? ResolveWorkflowPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        try
        {
            var root = Path.GetFullPath(_workflowsRoot);
            var candidate = Path.GetFullPath(Path.Combine(root, name.Replace('\\', '/')));
            var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;
            if (!candidate.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return null;
            return candidate;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static JsonObject ParseArguments(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    private static string ContentText(JsonNode? node) => node switch
    {
        JsonObject or JsonArray => node.ToJsonString(),
        _ => node?.ToString() ?? ""
    };

    private static string DescribeAction(string name, JsonObject arguments) => name switch
    {
        "list_workflows" => "Listed workflows",
        "read_workflow" => "Read " + (arguments["name"]?.ToString() ?? "workflow"),
        "set_workflow_value" => "Updated " + (arguments["name"]?.ToString() ?? "workflow") + " (new version)",
        "write_workflow" => "Wrote " + (arguments["name"]?.ToString() ?? "workflow") + " (new version)",
        _ => name
    };

    private static JsonArray BuildTools()
    {
        static JsonObject EmptyParameters() => new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(),
            ["required"] = new JsonArray()
        };

        return
        [
            new JsonObject
            {
                ["type"] = "openrouter:web_search",
                ["parameters"] = new JsonObject
                {
                    ["max_results"] = 5
                }
            },
            new JsonObject
            {
                ["type"] = "openrouter:web_fetch",
                ["parameters"] = new JsonObject
                {
                    ["max_uses"] = 5
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = "list_workflows",
                    ["description"] = "List ComfyUI workflow JSON files in user/default/workflows.",
                    ["parameters"] = EmptyParameters()
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = "read_workflow",
                    ["description"] = "Read one ComfyUI workflow JSON file. Returns the raw JSON.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["name"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Workflow path relative to user/default/workflows, ending in .json."
                            }
                        },
                        ["required"] = new JsonArray { "name" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = "set_workflow_value",
                    ["description"] = "Set one value in an existing workflow using a JSON Pointer path. Use this for small edits instead of rewriting the whole workflow.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["name"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Workflow path relative to user/default/workflows, ending in .json."
                            },
                            ["path"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "JSON Pointer to the value, for example /nodes/3/widgets_values/text."
                            },
                            ["value"] = new JsonObject
                            {
                                ["description"] = "New value: string, number, boolean, array, or object."
                            }
                        },
                        ["required"] = new JsonArray { "name", "path", "value" }
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = "write_workflow",
                    ["description"] = "Write a complete ComfyUI workflow JSON file. The JSON is validated before saving.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["name"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Workflow path relative to user/default/workflows, ending in .json."
                            },
                            ["content"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["description"] = "Complete workflow object with \"nodes\" and \"links\"."
                            }
                        },
                        ["required"] = new JsonArray { "name", "content" }
                    }
                }
            }
        ];
    }

    private static string Endpoint(string baseUrl)
    {
        var root = string.IsNullOrWhiteSpace(baseUrl) ? "https://openrouter.ai/api/v1" : baseUrl.Trim();
        return root.TrimEnd('/') + "/chat/completions";
    }

    private static string ReadError(string body)
    {
        try
        {
            if (JsonNode.Parse(body)?["error"]?["message"]?.ToString() is { Length: > 0 } message)
                return Truncate(message, 400);
        }
        catch (JsonException)
        {
        }

        return Truncate(body, 400);
    }

    private static string Truncate(string text, int limit) =>
        text.Length <= limit ? text : text[..limit] + "…";

    private static string? Str(JsonNode? node)
    {
        if (node is null)
            return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
            return text;
        return node.ToString();
    }
}
