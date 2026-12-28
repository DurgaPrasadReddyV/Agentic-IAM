# Starts every Agentic IAM demo service in its own console window, then the dashboard and chat web app (:5160).
# Usage: .\run-demo.ps1 [-SkipChat]
param([switch]$SkipChat)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

$services = @(
    "AgenticIam.Demo.Identity",
    "AgenticIam.Demo.Lifecycle",
    "AgenticIam.Demo.AppCatalog",
    "AgenticIam.Demo.EntitlementCatalog",
    "AgenticIam.Demo.Policy",
    "AgenticIam.Demo.AccessRequest",
    "AgenticIam.Demo.Approval",
    "AgenticIam.Demo.Provisioning",
    "AgenticIam.Demo.Connectors",
    "AgenticIam.Demo.Certification",
    "AgenticIam.Demo.Reconciliation",
    "AgenticIam.Demo.AuditRisk",
    "AgenticIam.Demo.Pam",
    "AgenticIam.Demo.MachineIdentity",
    "AgenticIam.PlatformCore.Host",
    "AgenticIam.Demo.Dashboard"
)

foreach ($s in $services) {
    $proj = Join-Path $root "src\$s\$s.csproj"
    Write-Host "Starting $s ..."
    Start-Process powershell -ArgumentList "-NoExit", "-Command", "dotnet run --project `"$proj`"" -WorkingDirectory $root
    Start-Sleep -Seconds 2
}

Write-Host ""
Write-Host "Dashboard: http://localhost:5199"
Write-Host "State resets on restart (in-memory seed). Close a window to stop that service."
Write-Host ""

if (-not $SkipChat) {
    $chatProj = Join-Path $root "src\AgenticIam.Demo.Chat\AgenticIam.Demo.Chat.csproj"
    Write-Host "Starting chat web app (:5160) ..."
    Start-Process powershell -ArgumentList "-NoExit", "-Command", "dotnet run --project `"$chatProj`"" -WorkingDirectory $root
}
