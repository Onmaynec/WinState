$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$output = dotnet list (Join-Path $root 'WinState.sln') package --vulnerable --include-transitive --format json
if ($LASTEXITCODE -ne 0) { throw "Не удалось выполнить аудит NuGet." }
$report = ($output -join "`n") | ConvertFrom-Json
if ($null -eq $report.projects) { throw "Аудит не вернул список проектов." }
$output | Write-Host
$blocking = @(
    foreach ($project in $report.projects) {
        foreach ($framework in $project.frameworks) {
            foreach ($package in @($framework.topLevelPackages) + @($framework.transitivePackages)) {
                foreach ($vulnerability in $package.vulnerabilities) {
                    if ($vulnerability.severity -in 'High', 'Critical') {
                        "$($package.id) $($package.resolvedVersion): $($vulnerability.severity) $($vulnerability.advisoryurl)"
                    }
                }
            }
        }
    }
)
if ($blocking.Count -gt 0) {
    $blocking | Sort-Object -Unique | Write-Host
    throw "Обнаружены зависимости с уровнем High/Critical."
}
Write-Host "Аудит NuGet: High/Critical не обнаружены."
