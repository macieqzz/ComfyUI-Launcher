using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ComfyLauncher.Services;

public sealed record PromptExample(
    string ImageUrl,
    string LocalPath,
    string Prompt,
    string NegativePrompt,
    string Workflow);

public sealed record PromptCollection(
    string Folder,
    string Name,
    string Type,
    string BaseModel,
    string VersionName,
    string PageUrl,
    IReadOnlyList<PromptExample> Examples);

internal static class PromptLibrary
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static List<PromptCollection> Scan(string comfyRoot)
    {
        var promptsRoot = Path.Combine(comfyRoot, "user", "default", "prompts");
        if (!Directory.Exists(promptsRoot))
            return [];

        var modelsByName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ModelLibrary.Scan(Path.Combine(comfyRoot, "models"))
                     .SelectMany(category => category.Files))
        {
            var key = ModelMetadataService.SanitizeFileName(Path.GetFileNameWithoutExtension(file.FullPath));
            if (!modelsByName.TryGetValue(key, out var paths))
                modelsByName[key] = paths = [];
            paths.Add(file.FullPath);
        }

        var collections = new List<PromptCollection>();
        foreach (var directory in Directory.EnumerateDirectories(promptsRoot))
        {
            var jsonPath = Path.Combine(directory, "prompts.json");
            if (!File.Exists(jsonPath))
                continue;

            PromptFile? file;
            try
            {
                file = JsonSerializer.Deserialize<PromptFile>(File.ReadAllText(jsonPath), JsonOptions);
            }
            catch (IOException)
            {
                continue;
            }
            catch (JsonException)
            {
                continue;
            }

            if (file?.Images is null || file.Images.Count == 0)
                continue;

            var folder = Path.GetFileName(directory);
            var cacheFolders = modelsByName.TryGetValue(folder, out var modelPaths)
                ? modelPaths.Select(CacheFolder).Where(Directory.Exists).ToList()
                : [];

            var examples = new List<PromptExample>();
            for (var i = 0; i < file.Images.Count; i++)
            {
                var image = file.Images[i];
                var prompt = image.Prompt ?? string.Empty;
                var negative = image.NegativePrompt ?? string.Empty;
                if (prompt.Length == 0 && negative.Length == 0)
                    continue;

                examples.Add(new PromptExample(
                    image.ImageUrl ?? string.Empty,
                    FindLocalImage(cacheFolders, i + 1),
                    prompt,
                    negative,
                    image.Workflow ?? string.Empty));
            }

            if (examples.Count == 0)
                continue;

            collections.Add(new PromptCollection(
                folder,
                file.Name ?? folder,
                file.Type ?? string.Empty,
                file.BaseModel ?? string.Empty,
                file.VersionName ?? string.Empty,
                file.PageUrl ?? string.Empty,
                examples));
        }

        return collections
            .OrderBy(collection => collection.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsVideo(string path) =>
        Extension(path) is ".mp4" or ".webm" or ".mov" or ".mkv";

    public static bool IsImage(string path) =>
        Extension(path) is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp";

    public static string Thumbnail(string url)
    {
        if (!url.Contains("civitai.com", StringComparison.OrdinalIgnoreCase))
            return url;

        const string original = "/original=true/";
        var index = url.IndexOf(original, StringComparison.Ordinal);
        if (index >= 0)
            return url[..index] + "/width=450/" + url[(index + original.Length)..];

        index = url.IndexOf("/width=", StringComparison.Ordinal);
        if (index >= 0)
        {
            var end = url.IndexOf('/', index + 1);
            if (end > 0)
                return url[..index] + "/width=450" + url[end..];
        }

        return url;
    }

    public static string WorkflowFileName(string modelName, int example)
    {
        var name = $"Prompt - {modelName} - Example {example}";
        return ModelMetadataService.SanitizeFileName(name) + ".json";
    }

    public static string NormalizeWorkflow(string workflow)
    {
        try
        {
            using var document = JsonDocument.Parse(workflow);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return workflow;
            if (root.TryGetProperty("prompt", out var prompt) && prompt.ValueKind == JsonValueKind.Object)
                return prompt.GetRawText();
            if (root.TryGetProperty("workflow", out var inner) && inner.ValueKind == JsonValueKind.Object)
                return inner.GetRawText();
        }
        catch (JsonException)
        {
        }

        return workflow;
    }

    private static string Extension(string path)
    {
        var query = path.IndexOf('?');
        if (query >= 0)
            path = path[..query];
        return Path.GetExtension(path).ToLowerInvariant();
    }

    private static string CacheFolder(string modelPath)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(modelPath))).ToLowerInvariant();
        return Path.Combine(AppPaths.DataDirectory, "model-images", key);
    }

    private static string FindLocalImage(IReadOnlyList<string> cacheFolders, int number)
    {
        var prefix = $"{number:00}.";
        foreach (var folder in cacheFolders)
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (Path.GetFileName(file).StartsWith(prefix, StringComparison.Ordinal))
                    return file;
            }
        }

        return string.Empty;
    }

    private sealed record PromptFile(
        string? Name,
        string? Type,
        string? BaseModel,
        string? VersionName,
        string? PageUrl,
        List<PromptImage>? Images);

    private sealed record PromptImage(
        string? ImageUrl,
        string? LocalPath,
        string? Prompt,
        string? NegativePrompt,
        string? Workflow);
}
