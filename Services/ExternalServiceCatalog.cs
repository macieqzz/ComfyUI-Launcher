namespace ComfyLauncher.Services;

public static class ExternalServiceCatalog
{
    public static List<ExternalServiceSettings> CreateDefaults(string comfyRoot)
    {
        var ollama = FindOllama();
        var faceFusion = FindFaceFusion(comfyRoot);
        var sillyTavern = FindSillyTavern(comfyRoot);
        var node = FindNode();

        return
        [
            new ExternalServiceSettings
            {
                Key = "ollama",
                Name = "Ollama",
                Executable = ollama,
                Arguments = "serve",
                WorkingDirectory = string.IsNullOrEmpty(ollama) ? string.Empty : Path.GetDirectoryName(ollama)!,
                Url = "http://127.0.0.1:11434",
                HealthUrl = "http://127.0.0.1:11434/api/tags"
            },
            new ExternalServiceSettings
            {
                Key = "facefusion",
                Name = "FaceFusion",
                Executable = faceFusion,
                Arguments = string.Empty,
                WorkingDirectory = string.IsNullOrEmpty(faceFusion)
                    ? string.Empty
                    : Path.GetDirectoryName(faceFusion)!,
                Url = "http://127.0.0.1:7860",
                HealthUrl = "http://127.0.0.1:7860/"
            },
            new ExternalServiceSettings
            {
                Key = "sillytavern",
                Name = "SillyTavern",
                Executable = node,
                Arguments = "server.js",
                WorkingDirectory = sillyTavern,
                Url = "http://127.0.0.1:8000",
                HealthUrl = "http://127.0.0.1:8000/"
            }
        ];
    }

    public static ExternalServiceSettings? CreateDefault(string key, string comfyRoot) =>
        CreateDefaults(comfyRoot).FirstOrDefault(service => service.Key == key);

    public static void EnsureDefaults(LauncherSettings settings, string comfyRoot)
    {
        settings.Services ??= [];
        foreach (var fallback in CreateDefaults(comfyRoot))
        {
            var existing = settings.Services.FirstOrDefault(service => service.Key == fallback.Key);
            if (existing is null)
            {
                settings.Services.Add(fallback);
                continue;
            }

            if (string.IsNullOrWhiteSpace(existing.Name))
                existing.Name = fallback.Name;
            if (string.IsNullOrWhiteSpace(existing.Executable))
                existing.Executable = fallback.Executable;
            if (string.IsNullOrWhiteSpace(existing.WorkingDirectory))
                existing.WorkingDirectory = fallback.WorkingDirectory;
            if (string.IsNullOrWhiteSpace(existing.Url))
                existing.Url = fallback.Url;
            if (string.IsNullOrWhiteSpace(existing.HealthUrl))
                existing.HealthUrl = fallback.HealthUrl;
        }
    }

    private static string FindOllama()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama.exe");
        if (File.Exists(local))
            return local;

        var programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Ollama", "ollama.exe");
        if (File.Exists(programFiles))
            return programFiles;

        return FindOnPath("ollama.exe");
    }

    private static string FindNode()
    {
        var programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "nodejs", "node.exe");
        if (File.Exists(programFiles))
            return programFiles;
        return FindOnPath("node.exe");
    }

    private static string FindFaceFusion(string comfyRoot)
    {
        foreach (var root in CandidateRoots(comfyRoot))
        {
            var directory = Path.GetFullPath(Path.Combine(root, "facefusion"));
            var script = Path.Combine(directory, "start_facefusion.bat");
            if (File.Exists(script))
                return script;
        }

        return string.Empty;
    }

    private static string FindSillyTavern(string comfyRoot)
    {
        foreach (var root in CandidateRoots(comfyRoot))
        {
            var directory = Path.GetFullPath(Path.Combine(root, "SillyTavern"));
            if (File.Exists(Path.Combine(directory, "server.js")))
                return directory;
        }

        return string.Empty;
    }

    private static IEnumerable<string> CandidateRoots(string comfyRoot)
    {
        yield return Path.Combine(comfyRoot, "..", "AI");
        yield return Path.Combine(comfyRoot, "..");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AI");
        yield return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private static string FindOnPath(string executable)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim(), executable);
            if (File.Exists(candidate))
                return candidate;
        }

        return string.Empty;
    }
}
