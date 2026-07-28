# RevitAgent per-user installer.
#   .\installer\install.ps1                  -> build + install for Revit 2026
#   .\installer\install.ps1 -RevitVersion 2025
#   .\installer\install.ps1 -SkipBuild       -> reuse existing build output
# Machine-wide deployment: run the same file copy into
#   C:\ProgramData\Autodesk\Revit\Addins\<version>\ from an elevated shell, and place
#   the machine config in C:\ProgramData\RevitAgent\config.json (see docs/admin-guide.md).
param(
    [string]$RevitVersion = "2026",
    [switch]$SkipBuild
)
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent

if (-not (Test-Path "C:\Program Files\Autodesk\Revit $RevitVersion\RevitAPI.dll")) {
    throw "Revit $RevitVersion is not installed (RevitAPI.dll not found)."
}

if (-not $SkipBuild) {
    Write-Host "Building RevitAgent (RevitVersion=$RevitVersion)..." -ForegroundColor Cyan
    dotnet build "$repo\RevitAgent.sln" -c Release -p:RevitVersion=$RevitVersion
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
    dotnet publish "$repo\src\RevitAgent.McpServer\RevitAgent.McpServer.csproj" -c Release -o "$repo\artifacts\mcp-server"
    if ($LASTEXITCODE -ne 0) { throw "MCP server publish failed." }
}

# --- Add-in files ---
$addinTarget = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$RevitVersion"
$addinDir = Join-Path $addinTarget "RevitAgent"
New-Item -ItemType Directory -Force $addinDir | Out-Null
$buildOut = Join-Path $repo "src\RevitAgent.Addin\bin\Release"
Copy-Item "$buildOut\*" $addinDir -Recurse -Force

# --- Manifest (points at the copied assembly) ---
$manifest = Get-Content (Join-Path $PSScriptRoot "RevitAgent.addin") -Raw
$manifest = $manifest.Replace("ADDIN_DIR", $addinDir)
Set-Content -Path (Join-Path $addinTarget "RevitAgent.addin") -Value $manifest -Encoding utf8

# --- Data directory + default user config (safe defaults: Preview mode) ---
$dataDir = Join-Path $env:LOCALAPPDATA "RevitAgent"
New-Item -ItemType Directory -Force $dataDir | Out-Null
$userConfig = Join-Path $dataDir "config.user.json"
if (-not (Test-Path $userConfig)) {
    @'
{
  "schemaVersion": 1,
  "permissionMode": "Preview",
  "dataPolicy": "MetadataOnly",
  "logLevel": "INF"
}
'@ | Set-Content $userConfig -Encoding utf8
}

$mcpServer = Join-Path $repo "artifacts\mcp-server\RevitAgent.McpServer.exe"
Write-Host ""
Write-Host "Installed." -ForegroundColor Green
Write-Host "  Add-in:     $addinDir"
Write-Host "  Manifest:   $addinTarget\RevitAgent.addin"
Write-Host "  MCP server: $mcpServer"
Write-Host "  Config:     $userConfig"
Write-Host "  Logs/audit: $dataDir\logs, $dataDir\audit"
Write-Host ""
Write-Host "Register the MCP server with your Claude host:" -ForegroundColor Cyan
Write-Host "  Claude Code :  claude mcp add revit -- `"$mcpServer`""
Write-Host "  Claude Desktop (claude_desktop_config.json):"
Write-Host "    { `"mcpServers`": { `"revit`": { `"command`": `"$($mcpServer.Replace('\','\\'))`" } } }"
Write-Host ""
Write-Host "Then start Revit $RevitVersion, open a model, and ask Claude to run revit_health_check."
