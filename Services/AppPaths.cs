namespace ComfyLauncher.Services;

public static class AppPaths
{
    public static string BaseDirectory => AppContext.BaseDirectory;

    public static string DataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ComfyUILauncher");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static bool IsComfyRoot(string path) =>
        File.Exists(Path.Combine(path, "main.py")) && Directory.Exists(Path.Combine(path, "comfy"));

    public static string FindComfyRoot()
    {
        var directory = new DirectoryInfo(BaseDirectory);
        for (var i = 0; i < 10 && directory is not null; i++, directory = directory.Parent)
        {
            if (IsComfyRoot(directory.FullName))
                return directory.FullName;
        }

        return IsComfyRoot(Environment.CurrentDirectory) ? Environment.CurrentDirectory : BaseDirectory;
    }

    public static string FindMainScript(string comfyRoot)
    {
        var rootScript = Path.Combine(comfyRoot, "main.py");
        if (File.Exists(rootScript))
            return rootScript;

        var portableScript = Path.Combine(comfyRoot, "ComfyUI", "main.py");
        return File.Exists(portableScript) ? portableScript : rootScript;
    }

    public static string FindPython(string comfyRoot)
    {
        var candidates = new List<string>
        {
            Path.Combine(comfyRoot, "python_embeded", "python.exe"),
            Path.Combine(comfyRoot, ".venv", "Scripts", "python.exe"),
            Path.Combine(comfyRoot, "venv", "Scripts", "python.exe")
        };

        var condaPrefix = Environment.GetEnvironmentVariable("CONDA_PREFIX");
        if (!string.IsNullOrEmpty(condaPrefix))
            candidates.Add(Path.Combine(condaPrefix, "python.exe"));

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(profile, ".conda", "envs", "comfyui", "python.exe"));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim(), "python.exe");
            if (File.Exists(candidate))
                return candidate;
        }

        return "python.exe";
    }
}
