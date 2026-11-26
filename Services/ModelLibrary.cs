namespace ComfyLauncher.Services;

internal sealed record ModelFile(
    string Category,
    string Name,
    string RelativePath,
    string FullPath,
    long Size,
    DateTime Modified)
{
    public string Details =>
        $"{Category} · {RelativePath} · {ModelLibrary.FormatSize(Size)} · {Modified:yyyy-MM-dd}";
}

internal sealed record ModelCategory(string Name, string Path, IReadOnlyList<ModelFile> Files)
{
    public int Count => Files.Count;
    public long Size => Files.Sum(file => file.Size);
    public string Summary => $"{Count} files · {ModelLibrary.FormatSize(Size)}";
    public bool HasFiles => Count > 0;
}

internal static class ModelLibrary
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".safetensors", ".ckpt", ".pt", ".pth", ".bin", ".gguf", ".onnx", ".sft"
    };

    public static List<ModelCategory> Scan(string modelsRoot)
    {
        if (!Directory.Exists(modelsRoot))
            return [];

        var categories = new List<ModelCategory>();
        foreach (var directory in Directory.EnumerateDirectories(modelsRoot))
        {
            var name = Prettify(Path.GetFileName(directory));
            var files = new List<ModelFile>();
            try
            {
                foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    if (!Extensions.Contains(Path.GetExtension(path)))
                        continue;

                    try
                    {
                        var info = new FileInfo(path);
                        files.Add(new ModelFile(name, info.Name, Path.GetRelativePath(directory, path),
                            info.FullName, info.Length, info.LastWriteTime));
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            files.Sort((left, right) =>
                string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase));
            categories.Add(new ModelCategory(name, directory, files));
        }

        return categories
            .OrderByDescending(category => category.Size)
            .ThenBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    private static string Prettify(string name) => name switch
    {
        "vae" => "VAE",
        "loras" => "LoRAs",
        "controlnet" => "ControlNet",
        "clip" => "CLIP",
        "clip_vision" => "CLIP Vision",
        "unet" => "UNet",
        "diffusion_models" => "Diffusion models",
        "text_encoders" => "Text encoders",
        "upscale_models" => "Upscale models",
        "latent_upscale_models" => "Latent upscale",
        "audio_encoders" => "Audio encoders",
        "background_removal" => "Background removal",
        "frame_interpolation" => "Frame interpolation",
        "geometry_estimation" => "Geometry estimation",
        "optical_flow" => "Optical flow",
        _ => name
    };
}
