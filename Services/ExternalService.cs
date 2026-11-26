using System.Diagnostics;
using System.Text;

namespace ComfyLauncher.Services;

public sealed class ExternalService : IDisposable
{
    private const long MaxLogBytes = 5 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly object _logLock = new();
    private Process? _process;
    private StreamWriter? _log;
    private bool _stopRequested;
    private int? _exitCode;

    public ExternalService(ExternalServiceSettings settings, HttpClient http)
    {
        Settings = settings;
        _http = http;
    }

    public ExternalServiceSettings Settings { get; private set; }
    public ExternalServiceState State { get; private set; } = ExternalServiceState.Stopped;
    public bool External { get; private set; }
    public string? LastError { get; private set; }

    public event Action? Changed;
    public event Action<string, string>? Failed;

    public string LogPath => Path.Combine(AppPaths.DataDirectory, "logs", $"{Settings.Key}.log");

    public void UpdateSettings(ExternalServiceSettings settings)
    {
        Settings = settings;
        Changed?.Invoke();
    }

    public void Start()
    {
        if (_process is { HasExited: false })
            return;
        if (State == ExternalServiceState.Running && External)
            return;

        var executable = Settings.Executable;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            SetState(ExternalServiceState.Error, $"Executable or script not found: {executable}");
            return;
        }

        var workingDirectory = Settings.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
            workingDirectory = Path.GetDirectoryName(executable) ?? AppPaths.BaseDirectory;

        var isBatch = executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
                      executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

        var startInfo = new ProcessStartInfo
        {
            FileName = isBatch ? "cmd.exe" : executable,
            Arguments = isBatch ? BuildBatchArguments(executable, Settings.Arguments) : Settings.Arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (Path.GetFileName(executable).Equals("node.exe", StringComparison.OrdinalIgnoreCase))
            startInfo.Environment["NODE_ENV"] = "production";

        try
        {
            PrepareLog(startInfo);
            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, args) => WriteLog(args.Data);
            process.ErrorDataReceived += (_, args) => WriteLog(args.Data);
            process.Exited += (_, _) =>
            {
                _exitCode = process.ExitCode;
                WriteLog($"[launcher] exited with code {process.ExitCode}");
                CloseLog();
                Changed?.Invoke();
            };

            process.Start();
            _process = process;
            _stopRequested = false;
            _exitCode = null;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            SetState(ExternalServiceState.Starting);
        }
        catch (Exception ex)
        {
            CloseLog();
            SetState(ExternalServiceState.Error, ex.Message);
        }
    }

    public Task StopAsync() => Task.Run(Stop);

    public void Stop()
    {
        if (_process is null && External)
            return;

        _stopRequested = true;
        var process = _process;
        if (process is { HasExited: false })
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }

        _process = null;
        CloseLog();
        SetState(ExternalServiceState.Stopped);
    }

    public async Task RefreshAsync()
    {
        var reachable = await ProbeAsync();
        var process = _process;
        var alive = process is { HasExited: false };

        if (reachable)
        {
            if (!alive && process is not null)
            {
                CloseLog();
                _process = null;
            }

            External = !alive;
            SetState(ExternalServiceState.Running);
            return;
        }

        External = false;
        if (alive)
        {
            SetState(ExternalServiceState.Starting);
            return;
        }

        if (process is not null)
        {
            var code = 0;
            try
            {
                code = process.ExitCode;
            }
            catch (InvalidOperationException)
            {
            }

            CloseLog();
            _process = null;
            if (!_stopRequested && code != 0)
                SetState(ExternalServiceState.Error, $"Exited with code {code}.");
            else
                SetState(ExternalServiceState.Stopped);
            return;
        }

        SetState(ExternalServiceState.Stopped);
    }

    public bool Open()
    {
        if (string.IsNullOrWhiteSpace(Settings.Url))
            return false;
        try
        {
            Process.Start(new ProcessStartInfo(Settings.Url) { UseShellExecute = true });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void OpenLog()
    {
        var path = LogPath;
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        else if (Directory.Exists(Path.GetDirectoryName(path)))
            Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true });
    }

    private async Task<bool> ProbeAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.HealthUrl))
            return false;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await _http.GetAsync(Settings.HealthUrl, timeout.Token);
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

    private void SetState(ExternalServiceState state, string? error = null)
    {
        if (State == state && LastError == error)
            return;

        State = state;
        LastError = error;
        Changed?.Invoke();
        if (state == ExternalServiceState.Error && error is not null)
            Failed?.Invoke(Settings.Name, error);
    }

    private void PrepareLog(ProcessStartInfo startInfo)
    {
        var path = LogPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var info = new FileInfo(path);
        if (info.Exists && info.Length > MaxLogBytes)
            info.Delete();

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        lock (_logLock)
        {
            _log = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            _log.WriteLine();
            _log.WriteLine($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====");
            _log.WriteLine($"[launcher] {startInfo.FileName} {startInfo.Arguments}");
        }
    }

    private void WriteLog(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return;
        lock (_logLock)
            _log?.WriteLine(line);
    }

    private void CloseLog()
    {
        lock (_logLock)
        {
            _log?.Dispose();
            _log = null;
        }
    }

    private static string BuildBatchArguments(string script, string arguments)
    {
        var command = $"/c \"\"{script}\"";
        if (!string.IsNullOrWhiteSpace(arguments))
            command += " " + arguments;
        return command + "\"";
    }

    public void Dispose()
    {
        CloseLog();
    }
}
