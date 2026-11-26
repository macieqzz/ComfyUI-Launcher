$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$installer = Join-Path $root "tools\dotnet-install.ps1"
if (-not (Test-Path $installer)) {
    throw "tools\dotnet-install.ps1 is missing."
}
& $installer -InstallDir (Join-Path $root ".dotnet") -Version 9.0.321 -NoPath
