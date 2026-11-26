# ComfyUI Launcher (WinUI 3)

A Windows tray launcher for ComfyUI with a real embedded terminal, live GPU/system telemetry,
queue controls, and launch presets. This is a native replacement for the PyQt tray launcher in
the repository root.

## Features

- WinUI 3 window with Mica backdrop, tray icon, and single-instance behavior.
- Embedded terminal: xterm.js view of the ComfyUI console output and live scrollback. The
  server runs detached from the launcher, so it keeps running when the launcher exits and is
  adopted again on the next launch. Terminal input is disabled.
- Start / Stop / Restart on the dashboard, terminal toolbar, and tray menu.
- Queue page: live running/pending prompts, `Interrupt current`, `Clear queue`, `Refresh`.
- Models page: local model library with a category sidebar (All models, checkpoints, LoRAs, VAE,
  ControlNet, embeddings, and every non-empty detected folder with file counts/sizes).
  Per-category filter, open folder, copy path, and delete. `Metadata` reads
  existing Civitai sidecars or hashes the model, fetches metadata from Civitai, saves a
  `.metadata.json` sidecar, caches example images under
  `%LOCALAPPDATA%\ComfyUILauncher\model-images`, and shows images plus example prompts/negative
  prompts/workflows with copy and export actions. Exports write prompts to
  `user/default/prompts/<model>` and workflow JSON to `user/default/workflows/<model>` so ComfyUI
  can browse them. `Fetch all metadata` processes the whole library with progress and cancel;
  `Export metadata` writes all fetched sidecars at once. `Organize...` moves the selected
  category (or all models) into subfolders: by Civitai base model (all of that base model's files
  directly in the base folder) or by model name (one folder per model). Sidecars and previews
  move with each file.
- Prompts page: reads `user/default/prompts/<model>/prompts.json` written by `Export metadata`
  and `Export prompts & workflows`. Shows image preview (local cache when available), prompt,
  negative prompt, model/base/version, per-model filter, text search, copy actions, and links to
  the full image or Civitai model page. `Open as workflow` writes the example's workflow into
  `user/default/workflows` (normalized to ComfyUI's API graph format) and opens ComfyUI; pick it
  from the Workflows panel.
- Workflows page: lists `user/default/workflows` recursively with filter, open, open folder,
  copy path, and delete actions.
- Comfys panel: a right-side streaming chat that stays open while the left nav switches main
  views (Ctrl+6 toggles it). It reads the OpenRouter connection from
  `custom_nodes/Comfyui-Deepseek/config.json` (`api_key`, `base_url`, `model`, optional
  `system_prompt`) and streams replies from the OpenAI-compatible chat completions endpoint with
  reasoning disabled. It can list, read, update single values, and write ComfyUI workflow JSON
  files in `user/default/workflows` through tool calls; writes stay inside that folder; each
  edit is saved as a new `-v1`, `-v2`, ... file, so originals are not overwritten.
- Services page: start/stop Ollama, FaceFusion, and SillyTavern, with health state, URL, per-service
  logs, `Open`, and `Start all` / `Stop all`. Tray actions start/stop the same set.
- Tray progress ring while generating, tray tooltip percentage, and a completion notification with duration.
- Live CPU, RAM, NVIDIA GPU utilization, VRAM, and temperature via `nvml.dll`.
- ComfyUI WebSocket progress and queue count.
- Clear queue (`POST /queue`) and free VRAM (`POST /free`).
- Quick folders: output, input, logs, custom nodes, models, workflows (dashboard and settings;
  output and logs also in the tray).
- Fix errors with omp: the terminal toolbar sends the most recent terminal error to a new `omp`
  session started in the ComfyUI folder. Requires `omp` on `PATH`.
- Theme (system/light/dark), run at Windows startup, and completion notifications.
- Keyboard shortcuts: Ctrl+1 dashboard, Ctrl+2 terminal, Ctrl+3 queue, Ctrl+4 settings,
  Ctrl+5 services, Ctrl+6 toggle Comfys panel, Ctrl+7 models, Ctrl+8 prompts, Ctrl+9 workflows,
  Ctrl+O open ComfyUI in the browser, Ctrl+R restart server. They also work while xterm has focus.
- External server detection: if ComfyUI is already listening, the launcher does not start a
  second copy and shows it as external. Stop and Restart terminate it by its listening port.
- Settings: ComfyUI folder, Python path, launch arguments, presets, start-on-launch,
  minimize-to-tray, open browser when ready.
- The ComfyUI server keeps running when the launcher exits. The next launcher start finds the
  listener PID, adopts that process, and keeps Stop/Restart working on it.
- No telemetry or update checks. Everything is local except explicit Civitai metadata requests
  made when you fetch model metadata in the Models page.

## Requirements

- Windows 10 1809+ (Mica backdrop needs Windows 11).
- NVIDIA driver for GPU telemetry; the rest works without it.
- Optional external services: Ollama, FaceFusion, SillyTavern. Paths and URLs are auto-detected
  and editable in Settings. FaceFusion is started through its `start_facefusion.bat` (conda env),
  SillyTavern through `node server.js` (run its `Start.bat` once if `node_modules` is missing).
- Microsoft Edge WebView2 Runtime (normally already installed).
- .NET 9 Desktop Runtime for the framework-dependent publish. The default self-contained
  publish needs no runtime installed.
- Build: local .NET 9 SDK (installed into `.dotnet`, no admin required).

## Build

```powershell
powershell -ExecutionPolicy Bypass -File tools\install-sdk.ps1
powershell -ExecutionPolicy Bypass -File build.ps1
```

The debug executable is at:

```
bin\Debug\net9.0-windows10.0.19041.0\win-x64\ComfyLauncher.exe
```

## Publish

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Publish
```

Output: `publish\ComfyLauncher.exe` (self-contained). Use `-FrameworkDependent` for a smaller
build that requires the .NET 9 Desktop Runtime.

The launcher finds ComfyUI by walking up from its own folder until it finds `main.py` and the
`comfy` folder. It also imports `python_path` / `main_script` from an existing
`launcher_config.json`. Settings are stored in `%LOCALAPPDATA%\ComfyUILauncher\settings.json`.

## Services

The Services page (Ctrl+5) and the tray menu start and stop three optional local services:

- **Ollama** — `ollama.exe serve`, `http://127.0.0.1:11434`, health at `/api/tags`.
- **FaceFusion** — `start_facefusion.bat` (activates its conda env), `http://127.0.0.1:7860`.
- **SillyTavern** — `node server.js` in its folder, `http://127.0.0.1:8000`.

Each card shows live health, external/owned state, `Start`, `Stop`, `Open`, and `Log`. The log file
is `%LOCALAPPDATA%\ComfyUILauncher\logs\<service>.log`. `Start all` / `Stop all` and the tray
`Start AI services` / `Stop AI services` act on all three.

Services started by the launcher are stopped when the launcher exits. Services already running are
detected as external, shown as `running (external)`, and are not stopped. Per-service auto-start is
configured in **Settings → Services**, along with executable, arguments, working folder, URL, and
health URL. **Detect paths** restores auto-detected defaults.

## Terminal

The terminal is a real pseudoconsole, not a log tail:

- The Python process is created with `CreatePseudoConsole` and `EXTENDED_STARTUPINFO_PRESENT`.
- Output is UTF-8 decoded and streamed to xterm.js over the WebView2 message bridge.
- Input from xterm is written back to the PTY. Ctrl+C reaches Python.
- Resizing the window resizes the pseudoconsole.
- The launcher keeps a 512 KB scrollback and replays it when the terminal page is reopened.

## Tray

Windows 11 hides newly registered tray icons by default. If the icon is not visible, open
**Settings > Personalization > Taskbar > Other system tray icons** and enable **ComfyUI
Launcher**. The window close button minimizes to the tray; use the tray menu to exit.

## Layout

- `App.xaml` / `MainWindow.xaml`: shell, navigation, tray icon, shortcuts, theme.
- `Pages/DashboardPage`: status, telemetry, generation progress, queue actions, quick folders.
- `Pages/TerminalPage`: WebView2 host and the console log view.
- `Pages/QueuePage`: running/pending prompts, interrupt, clear.
- `Pages/ModelsPage`: local model library.
- `Pages/PromptsPage`: exported prompt gallery filtered by model and text.
- `Pages/WorkflowsPage`: workflow file browser with open, copy, and delete actions.
- `Controls/ComfysChatPanel`: right-side Comfys chat backed by OpenRouter.
- `Pages/ServicesPage`: Ollama, FaceFusion, SillyTavern status and actions.
- `Pages/SettingsPage`: paths, presets, behavior, theme, startup, services, quick folders.
- `Services/ComfyProcess.cs`: detached server process, console log tail, scrollback, launcher messages.
- `Services/PortOwner.cs`: locates and stops the process listening on the ComfyUI port.
- `Services/OmpFixer.cs`: extracts the latest terminal error and launches `omp` with it.
- `Services/ModelLibrary.cs`: scans installed model files by model folder and size.
- `Services/ModelMetadataService.cs`: hash lookup, sidecar fetch/save, and example image extraction.
- `Services/ComfyClient.cs`: HTTP, WebSocket, queue, and user-settings client.
- `Services/ComfysChatService.cs`: streaming OpenRouter chat completions client with workflow list/read/set/write tools.
- `Services/Nvml.cs`, `StatsService.cs`: GPU and system telemetry.
- `Services/AppServices.cs`: state machine, monitor loop, notifications, coordination.
- `Services/TrayIconRenderer.cs`: progress ring icon.
- `Services/StartupRegistration.cs`: HKCU Run key.
- `Services/ExternalService.cs`, `ExternalServiceManager.cs`, `ExternalServiceCatalog.cs`:
  external service lifecycle, health probes, logs, and auto-detection.
- `Assets/terminal.html`, `Assets/xterm/`: xterm.js front end (MIT).

## Third-party

- xterm.js 6.0.0 — MIT, `Assets/xterm/LICENSE`.
- H.NotifyIcon.WinUI 2.3.2 — MIT.
- Windows App SDK 1.8 — Microsoft.
- WebView2 — Microsoft Edge WebView2 Runtime.
