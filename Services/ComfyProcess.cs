using System.Diagnostics;
using System.Text;

namespace ComfyLauncher.Services;

public enum ServerState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Error
}

public sealed class ComfyProcess : IDisposable
{
    private const int ScrollbackLimit = 512 * 1024;
    private const int AttachTailLimit = 64 * 1024;

    private readonly object _sync = new();
    private readonly StringBuilder _scrollback = new();
    private Process? _process;
    private CancellationTokenSource? _tail;
    private bool _stopRequested;

    public event Action<string>? Output;
    public event Action? Changed;

    public ServerState State { get; private set; } = ServerState.Stopped;
    public int? ProcessId => _process?.Id;
    public bool IsAlive => _process is { HasExited: false };

    public static string LogPath { get; } =
        Path.Combine(AppPaths.DataDirectory, "logs", "comfyui-console.log");

    public string Scrollback
    {
        get
        {
            lock (_sync)
                return _scrollback.ToString();
        }
    }

    public void Start(string python, string mainScript, string arguments, string workingDirectory)
    {
        if (IsAlive)
            return;

        _stopRequested = false;
        var command = BuildCommandLine(python, mainScript, arguments);
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/d /s /c \"{command} > \"{LogPath}\" 2>&1\"",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        SetState(ServerState.Starting);
        Append($"\r\n\u001b[36m[launcher]\u001b[0m starting \u001b[1m{python}\u001b[0m\r\n");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            if (File.Exists(LogPath))
                File.Delete(LogPath);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.Exited += (sender, _) => OnExited(sender as Process);
            process.Start();
            _process = process;
            Append($"\r\n\u001b[36m[launcher]\u001b[0m process id {process.Id}\r\n");
            Append("\r\n\u001b[36m[launcher]\u001b[0m output only; server keeps running after the launcher exits\r\n");
            StartTailing(0);
        }
        catch (Exception ex)
        {
            Append($"\r\n\u001b[31m[launcher] failed to start: {ex.Message}\u001b[0m\r\n");
            _process?.Dispose();
            _process = null;
            SetState(ServerState.Error);
        }
    }

    private void OnExited(Process? process)
    {
        StopTailing();
        if (_stopRequested)
        {
            SetState(ServerState.Stopped);
            return;
        }

        var exitCode = 0;
        try
        {
            if (process is not null)
                exitCode = process.ExitCode;
        }
        catch (InvalidOperationException)
        {
        }

        Append(exitCode == 0
            ? "\r\n\u001b[36m[launcher]\u001b[0m process exited\r\n"
            : $"\r\n\u001b[31m[launcher] process exited with code 0x{exitCode:X8}\u001b[0m\r\n");
        SetState(exitCode == 0 ? ServerState.Stopped : ServerState.Error);
    }

    public void Stop()
    {
        var process = _process;
        _stopRequested = true;
        if (process is null)
        {
            StopTailing();
            SetState(ServerState.Stopped);
            return;
        }

        SetState(ServerState.Stopping);
        Append("\r\n\u001b[36m[launcher]\u001b[0m stopping\r\n");
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            StopTailing();
            process.Dispose();
            _process = null;
            SetState(ServerState.Stopped);
        }
    }

    public void AttachLog()
    {
        if (_tail is not null || IsAlive || !File.Exists(LogPath))
            return;

        StartTailing(AttachTailLimit);
    }

    public void Detach()
    {
        StopTailing();
        var process = _process;
        _process = null;
        process?.Dispose();
    }

    private void StartTailing(long fromEnd)
    {
        StopTailing();
        var tail = new CancellationTokenSource();
        _tail = tail;
        _ = Task.Run(() => TailAsync(fromEnd, tail.Token));
    }

    private void StopTailing()
    {
        var tail = _tail;
        _tail = null;
        tail?.Cancel();
        tail?.Dispose();
    }

    private async Task TailAsync(long fromEnd, CancellationToken token)
    {
        FileStream? stream = null;
        var buffer = new byte[8192];
        var decoder = new UTF8Encoding(false).GetDecoder();
        var chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (stream is null)
                {
                    try
                    {
                        stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete);
                        if (fromEnd > 0)
                            stream.Seek(-Math.Min(fromEnd, stream.Length), SeekOrigin.End);
                    }
                    catch (IOException)
                    {
                        await Task.Delay(50, token);
                        continue;
                    }
                }

                var read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    await Task.Delay(100, token);
                    continue;
                }

                var count = decoder.GetChars(buffer, 0, read, chars, 0);
                if (count > 0)
                    Append(new string(chars, 0, count));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private void SetState(ServerState state)
    {
        if (State == state)
            return;
        State = state;
        Changed?.Invoke();
    }

    private void Append(string text)
    {
        lock (_sync)
        {
            _scrollback.Append(text);
            if (_scrollback.Length > ScrollbackLimit)
                _scrollback.Remove(0, _scrollback.Length - ScrollbackLimit);
        }
        Output?.Invoke(text);
    }

    private static string BuildCommandLine(string python, string mainScript, string arguments)
    {
        var command = $"\"{python}\" -u \"{mainScript}\"";
        if (!string.IsNullOrWhiteSpace(arguments))
            command += " " + arguments.Trim();
        return command;
    }

    public void Dispose()
    {
        StopTailing();
        _process?.Dispose();
        _process = null;
    }
}
