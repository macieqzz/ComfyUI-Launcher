param(
    [switch]$Publish,
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dotnet = Join-Path $root ".dotnet\dotnet.exe"
$project = Join-Path $root "ComfyLauncher.csproj"

if (-not (Test-Path $dotnet)) {
    throw "Local .NET SDK not found. Run: powershell -ExecutionPolicy Bypass -File tools\install-sdk.ps1"
}

if ($Publish) {
    $selfContained = if ($FrameworkDependent) { "false" } else { "true" }
    $output = Join-Path $root "publish"
    & $dotnet publish $project -c Release -r win-x64 --self-contained $selfContained -o $output
    if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)" }
    Write-Host "Published to $output"
} else {
    & $dotnet build $project -c Debug
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
}
