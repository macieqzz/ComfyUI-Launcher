using System.Text.Json;

namespace ComfyLauncher.Services;

public sealed class LauncherSettings
{
    public string? ComfyRoot { get; set; }
    public string? PythonPath { get; set; }
    public string Arguments { get; set; } = "--fast fp16_accumulation";
    public string Theme { get; set; } = "system";
    public bool StartOnLaunch { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool OpenBrowserOnStart { get; set; }
    public bool RunAtStartup { get; set; }
    public bool NotifyOnComplete { get; set; } = true;
    public string CivitaiApiKey { get; set; } = string.Empty;
    public List<ExternalServiceSettings> Services { get; set; } = [];

    public static LauncherSettings Load()
    {
        var settings = LoadStored();
        settings.RunAtStartup = StartupRegistration.IsEnabled();
        var root = settings.ComfyRoot;
        if (string.IsNullOrWhiteSpace(root) || !AppPaths.IsComfyRoot(root))
            root = AppPaths.FindComfyRoot();
        ExternalServiceCatalog.EnsureDefaults(settings, root);
        return settings;
    }

    private static LauncherSettings LoadStored()
    {
        if (File.Exists(AppPaths.SettingsFile))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(AppPaths.SettingsFile));
                if (loaded is not null)
                    return loaded;
            }
            catch (JsonException)
            {
            }
            catch (IOException)
            {
            }
        }

        return ImportLegacy();
    }

    private static LauncherSettings ImportLegacy()
    {
        var settings = new LauncherSettings();
        var root = AppPaths.FindComfyRoot();
        var legacyFile = Path.Combine(root, "launcher_config.json");
        if (!File.Exists(legacyFile))
            return settings;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(legacyFile));
            var json = document.RootElement;
            if (json.TryGetProperty("python_path", out var python) && python.GetString() is { Length: > 0 } pythonPath)
                settings.PythonPath = pythonPath;
            if (json.TryGetProperty("main_script", out var main) && main.GetString() is { Length: > 0 } mainScript)
                settings.ComfyRoot = Path.GetDirectoryName(mainScript);
            if (json.TryGetProperty("last_args", out var args) && args.GetString() is { Length: > 0 } arguments)
                settings.Arguments = arguments;
        }
        catch (JsonException)
        {
        }
        catch (IOException)
        {
        }

        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true
        }));
    }
}
