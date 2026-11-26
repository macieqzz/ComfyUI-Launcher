using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace ComfyLauncher.Services;

public sealed record ModelImageMetadata(
    string ImageUrl,
    string Prompt,
    string NegativePrompt,
    string Workflow,
    string LocalPath);

public sealed record ModelMetadataInfo(
    string Name,
    string Type,
    string BaseModel,
    string VersionName,
    string PageUrl,
    IReadOnlyList<ModelImageMetadata> Images);

public sealed record ModelMetadataExport(
    string PromptFolder,
    string WorkflowFolder,
    int Prompts,
    int Workflows);

internal static class ModelMetadataService
{
    private static readonly HttpClient Http = CreateHttp();

    public static async Task<(ModelMetadataInfo? Info, bool Saved)> LoadOrFetchAsync(
        string modelPath,
        string apiKey,
        Action<string> status,
        CancellationToken cancellationToken)
    {
        var sidecarPath = SidecarPath(modelPath);
        string? hash = null;

        if (File.Exists(sidecarPath))
        {
            try
            {
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(sidecarPath, cancellationToken));
                var root = document.RootElement;
                if (root.TryGetProperty("sha256", out var hashElement) &&
                    hashElement.ValueKind == JsonValueKind.String)
                    hash = hashElement.GetString();

                if (root.TryGetProperty("civitai", out var civitai) && civitai.ValueKind == JsonValueKind.Object)
                {
                    var info = Parse(civitai, modelPath);
                    if (info.Images.Count > 0)
                        return (await CacheImagesAsync(info, modelPath, status, cancellationToken), false);
                }
            }
            catch (IOException)
            {
            }
            catch (JsonException)
            {
            }
        }

        if (string.IsNullOrWhiteSpace(hash))
        {
            status("Hashing model...");
            hash = await ComputeHashAsync(modelPath, status, cancellationToken);
        }

        status("Fetching Civitai metadata...");
        var json = await FetchByHashAsync(hash, apiKey, cancellationToken);
        if (json is null)
            return (null, false);

        using var fetched = JsonDocument.Parse(json);
        var fetchedRoot = fetched.RootElement;
        var saved = SaveSidecar(sidecarPath, modelPath, hash, fetchedRoot);
        var fetchedInfo = Parse(fetchedRoot, modelPath);
        return (await CacheImagesAsync(fetchedInfo, modelPath, status, cancellationToken), saved);
    }

    public static string SidecarPath(string modelPath) => Path.ChangeExtension(modelPath, ".metadata.json");

    public static ModelMetadataInfo? LoadFromSidecar(string modelPath)
    {
        var sidecarPath = SidecarPath(modelPath);
        if (!File.Exists(sidecarPath))
            return null;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(sidecarPath));
            return document.RootElement.TryGetProperty("civitai", out var civitai) &&
                   civitai.ValueKind == JsonValueKind.Object
                ? Parse(civitai, modelPath)
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static ModelMetadataExport Export(ModelMetadataInfo info, string modelPath, string comfyRoot)
    {
        var key = Convert.ToHexString(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(modelPath))).ToLowerInvariant()[..8];
        var name = SanitizeFileName(Path.GetFileNameWithoutExtension(modelPath));
        string promptFolder;
        string workflowFolder;
        if (!string.IsNullOrWhiteSpace(comfyRoot) && Directory.Exists(comfyRoot))
        {
            promptFolder = Path.Combine(comfyRoot, "user", "default", "prompts", name);
            workflowFolder = Path.Combine(comfyRoot, "user", "default", "workflows", name);
        }
        else
        {
            var folder = Path.Combine(AppPaths.DataDirectory, "exports", $"{name}-{key}");
            promptFolder = folder;
            workflowFolder = Path.Combine(folder, "workflows");
        }

        Directory.CreateDirectory(promptFolder);

        var promptImages = info.Images
            .Where(image => image.Prompt.Length > 0 || image.NegativePrompt.Length > 0)
            .ToList();
        var text = new System.Text.StringBuilder();
        text.AppendLine($"Model: {info.Name}");
        text.AppendLine($"Type: {info.Type} | Base: {info.BaseModel} | Version: {info.VersionName}");
        if (info.PageUrl.Length > 0)
            text.AppendLine($"Page: {info.PageUrl}");
        text.AppendLine();

        for (var i = 0; i < promptImages.Count; i++)
        {
            var image = promptImages[i];
            text.AppendLine($"=== Example {i + 1} ===");
            if (image.ImageUrl.Length > 0)
                text.AppendLine($"Image: {image.ImageUrl}");
            if (image.Prompt.Length > 0)
            {
                text.AppendLine("Prompt:");
                text.AppendLine(image.Prompt);
            }
            if (image.NegativePrompt.Length > 0)
            {
                text.AppendLine("Negative prompt:");
                text.AppendLine(image.NegativePrompt);
            }
            text.AppendLine();
        }

        File.WriteAllText(Path.Combine(promptFolder, "prompts.txt"), text.ToString());
        File.WriteAllText(Path.Combine(promptFolder, "prompts.json"), JsonSerializer.Serialize(new
        {
            info.Name,
            info.Type,
            info.BaseModel,
            info.VersionName,
            info.PageUrl,
            Images = info.Images.Select(image => new
            {
                image.ImageUrl,
                image.LocalPath,
                image.Prompt,
                image.NegativePrompt,
                image.Workflow
            })
        }, new JsonSerializerOptions { WriteIndented = true }));

        var workflowCount = 0;
        foreach (var image in info.Images.Where(image => image.Workflow.Length > 0))
        {
            workflowCount++;
            var extension = IsJson(image.Workflow) ? ".json" : ".txt";
            Directory.CreateDirectory(workflowFolder);
            File.WriteAllText(Path.Combine(workflowFolder, $"workflow-{workflowCount:00}{extension}"),
                image.Workflow);
        }

        return new ModelMetadataExport(promptFolder, workflowFolder, promptImages.Count, workflowCount);
    }

    private static bool IsJson(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
    }

    private static async Task<string> ComputeHashAsync(
        string path,
        Action<string> status,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        var length = stream.Length;
        long total = 0;
        var lastReport = -1;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            total += read;
            var percent = length > 0 ? (int)(total * 100 / length) : 0;
            if (percent != lastReport)
            {
                lastReport = percent;
                status($"Hashing model... {percent}%");
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static async Task<string?> FetchByHashAsync(
        string hash,
        string apiKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://civitai.red/api/v1/model-versions/by-hash/{hash}");
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var response = await Http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static bool SaveSidecar(
        string sidecarPath,
        string modelPath,
        string hash,
        JsonElement civitai)
    {
        try
        {
            var directory = Path.GetDirectoryName(sidecarPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using var stream = File.Create(sidecarPath);
            using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
            writer.WriteStartObject();
            writer.WriteString("file_name", Path.GetFileNameWithoutExtension(modelPath));
            writer.WriteString("model_name",
                ReadString(civitai, "model", "name") ?? Path.GetFileNameWithoutExtension(modelPath));
            writer.WriteString("sha256", hash);
            writer.WritePropertyName("civitai");
            civitai.WriteTo(writer);
            writer.WriteEndObject();
            writer.Flush();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<ModelMetadataInfo> CacheImagesAsync(
        ModelMetadataInfo info,
        string modelPath,
        Action<string> status,
        CancellationToken cancellationToken)
    {
        if (info.Images.Count == 0)
            return info;

        var key = Convert.ToHexString(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(modelPath))).ToLowerInvariant();
        var folder = Path.Combine(AppPaths.DataDirectory, "model-images", key);
        Directory.CreateDirectory(folder);

        var images = new List<ModelImageMetadata>(info.Images.Count);
        for (var i = 0; i < info.Images.Count; i++)
        {
            var image = info.Images[i];
            if (string.IsNullOrWhiteSpace(image.ImageUrl) ||
                !Uri.TryCreate(image.ImageUrl, UriKind.Absolute, out var uri))
            {
                images.Add(image);
                continue;
            }

            var extension = Path.GetExtension(uri.AbsolutePath);
            if (extension.Length is < 2 or > 5)
                extension = ".jpg";
            var path = Path.Combine(folder, $"{i + 1:00}{extension}");

            try
            {
                if (!File.Exists(path))
                {
                    status($"Downloading image {i + 1}/{info.Images.Count}...");
                    using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken);
                    response.EnsureSuccessStatusCode();
                    await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                    await using var target = new FileStream(path, FileMode.Create, FileAccess.Write,
                        FileShare.None, 81920, useAsync: true);
                    await source.CopyToAsync(target, cancellationToken);
                }

                images.Add(image with { LocalPath = path });
            }
            catch (HttpRequestException)
            {
                images.Add(image);
            }
            catch (IOException)
            {
                images.Add(image);
            }
        }

        return info with { Images = images };
    }

    private static ModelMetadataInfo Parse(JsonElement root, string modelPath)
    {
        var name = ReadString(root, "model", "name")
                   ?? ReadString(root, "name")
                   ?? Path.GetFileNameWithoutExtension(modelPath);
        var type = ReadString(root, "model", "type") ?? ReadString(root, "type") ?? string.Empty;
        var baseModel = ReadString(root, "baseModel") ?? string.Empty;
        var versionName = ReadString(root, "name") ?? string.Empty;
        var modelId = root.TryGetProperty("modelId", out var idElement) && idElement.TryGetInt64(out var id)
            ? id
            : 0;
        var pageUrl = modelId > 0 ? $"https://civitai.red/models/{modelId}" : string.Empty;

        var images = new List<ModelImageMetadata>();
        if (root.TryGetProperty("images", out var imageArray) && imageArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var image in imageArray.EnumerateArray())
            {
                if (image.ValueKind != JsonValueKind.Object ||
                    !image.TryGetProperty("meta", out var meta) ||
                    meta.ValueKind != JsonValueKind.Object)
                    continue;

                var prompt = ReadString(meta, "prompt") ?? string.Empty;
                var negative = ReadString(meta, "negativePrompt") ?? string.Empty;
                var workflow = ReadString(meta, "workflow") ?? ReadString(meta, "comfy") ?? string.Empty;
                if (prompt.Length == 0 && negative.Length == 0 && workflow.Length == 0)
                    continue;

                images.Add(new ModelImageMetadata(
                    ReadString(image, "url") ?? string.Empty,
                    prompt,
                    negative,
                    workflow,
                    string.Empty));
            }
        }

        return new ModelMetadataInfo(name, type, baseModel, versionName, pageUrl, images);
    }

    private static string? ReadString(JsonElement element, params string[] path)
    {
        var current = element;
        foreach (var segment in path)
        {
            if (current.ValueKind != JsonValueKind.Object ||
                !current.TryGetProperty(segment, out current))
                return null;
        }

        return current.ValueKind == JsonValueKind.String ? current.GetString() : null;
    }

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ComfyLauncher/1.0");
        return client;
    }
}
