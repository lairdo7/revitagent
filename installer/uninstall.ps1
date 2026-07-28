# Removes the RevitAgent add-in for the current user. Logs/audit/config are kept
# unless -PurgeData is passed (audit records may be subject to retention policy).
param(
    [string]$RevitVersion = "2026",
    [switch]$PurgeData
)
$ErrorActionPreference = "Stop"
$addinTarget = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$RevitVersion"

Remove-Item (Join-Path $addinTarget "RevitAgent.addin") -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $addinTarget "RevitAgent") -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Add-in removed for Revit $RevitVersion."

if ($PurgeData) {
    Remove-Item (Join-Path $env:LOCALAPPDATA "RevitAgent") -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "User data (config, logs, audit) purged."
} else {
    Write-Host "User data kept at $env:LOCALAPPDATA\RevitAgent (use -PurgeData to remove)."
}
Write-Host "Remember to remove the 'revit' entry from your Claude MCP configuration."
