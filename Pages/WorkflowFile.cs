using ComfyLauncher.Services;

namespace ComfyLauncher.Pages;

public sealed record WorkflowFile(
    string Name,
    string RelativePath,
    string FullPath,
    long Size,
    DateTime Modified)
{
    public string Details =>
        $"{RelativePath} · {ModelLibrary.FormatSize(Size)} · {Modified:yyyy-MM-dd HH:mm}";
}
