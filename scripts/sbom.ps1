param(
    [Parameter(Mandatory = $true)][string]$PublishDirectory,
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][ValidateSet('win-x64','win-arm64')][string]$Runtime,
    [Parameter(Mandatory = $true)][string]$SourceCommit,
    [Parameter(Mandatory = $true)][string]$OutputPath
)

$ErrorActionPreference = 'Stop'
if ($SourceCommit -cnotmatch '^[0-9a-f]{40}$') { throw 'Некорректный source commit SBOM.' }
$root = (Resolve-Path -LiteralPath $PublishDirectory).Path
$deps = Get-Content -LiteralPath (Join-Path $root 'winstate.deps.json') -Raw | ConvertFrom-Json -AsHashtable
$target = [string]$deps.runtimeTarget.name
if (-not $target.EndsWith("/$Runtime", [StringComparison]::Ordinal)) { throw "Неверная платформа deps.json: $target" }
$runtimeLibraries = $deps.targets[$target]
if ($null -eq $runtimeLibraries -or $runtimeLibraries.Count -eq 0) { throw 'Не найден runtime target.' }
$roots = @(
    foreach ($id in $runtimeLibraries.Keys) {
        $runtimeAssets = $runtimeLibraries[$id].runtime
        if ($deps.libraries[$id].type -eq 'project' -and $runtimeAssets -and $runtimeAssets.ContainsKey('winstate.dll')) { $id }
    }
)
if ($roots.Count -ne 1 -or -not $roots[0].EndsWith("/$Version", [StringComparison]::Ordinal)) { throw 'Не найдена однозначная сборка приложения нужной версии.' }
$app = $roots[0]
$components = [Collections.Generic.List[object]]::new()
$refs = @{}
foreach ($id in ($runtimeLibraries.Keys | Sort-Object)) {
    $parts = $id -split '/', 2
    if ($parts.Count -ne 2 -or -not $deps.libraries.ContainsKey($id)) { throw "Некорректная library: $id" }
    $name = $parts[0]
    $resolvedVersion = $parts[1]
    if ($refs.ContainsKey($name)) { throw "Неоднозначная версия библиотеки $name." }
    $refs[$name] = $id
    if ($id -ceq $app) { continue }
    $library = $deps.libraries[$id]
    $component = [ordered]@{
        type = 'library'
        'bom-ref' = $id
        name = $name
        version = $resolvedVersion
    }
    if ($library.type -eq 'package' -or $library.type -eq 'runtimepack') {
        $packageName = $name -replace '^runtimepack\.', ''
        $component.purl = "pkg:nuget/$([Uri]::EscapeDataString($packageName))@$([Uri]::EscapeDataString($resolvedVersion))"
        if ($library.sha512) {
            $bytes = [Convert]::FromBase64String(([string]$library.sha512 -replace '^sha512-', ''))
            if ($bytes.Length -ne 64) { throw "Некорректный NuGet SHA-512: $id" }
            $component.hashes = @(@{ alg = 'SHA-512'; content = [Convert]::ToHexString($bytes).ToLowerInvariant() })
        }
    }
    $components.Add($component)
}
if (-not ($components | Where-Object { $_.name -match 'Microsoft\.NETCore\.App\.Runtime' })) {
    throw 'Self-contained runtime отсутствует в SBOM.'
}
if (-not ($components | Where-Object { $_.name -eq 'YamlDotNet' })) { throw 'NuGet libraries отсутствуют в SBOM.' }

# Complete inventory of the payload bytes before adding the SBOM itself.
$files = @(Get-ChildItem -LiteralPath $root -File -Recurse -Force | Sort-Object FullName)
foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
    if ($relative -eq 'winstate.sbom.json') { throw 'SBOM уже существует в publish directory.' }
    $components.Add([ordered]@{
        type = 'file'
        'bom-ref' = "file:$relative"
        name = $relative
        hashes = @(@{ alg = 'SHA-256'; content = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() })
    })
}
$dependencies = @(
    foreach ($id in ($runtimeLibraries.Keys | Sort-Object)) {
        $names = $runtimeLibraries[$id].dependencies
        $children = @(
            foreach ($name in $names.Keys) {
                if (-not $refs.ContainsKey($name)) { throw "Неизвестная dependency: $id -> $name" }
                $refs[$name]
            }
        )
        [ordered]@{ ref = $id; dependsOn = @($children | Sort-Object -Unique) }
    }
)
$bom = [ordered]@{
    bomFormat = 'CycloneDX'
    specVersion = '1.5'
    serialNumber = "urn:uuid:$([Guid]::NewGuid().ToString())"
    version = 1
    metadata = [ordered]@{
        timestamp = [DateTimeOffset]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
        component = [ordered]@{
            type = 'application'
            'bom-ref' = $app
            name = 'WinState'
            version = $Version
            licenses = @(@{ license = @{ id = 'MIT' } })
            properties = @(
                @{ name = 'winstate:runtime'; value = $Runtime }
                @{ name = 'winstate:sourceCommit'; value = $SourceCommit }
            )
        }
    }
    components = @($components.ToArray())
    dependencies = $dependencies
}
$bom | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $OutputPath -Encoding utf8
Write-Host "SBOM CycloneDX: $($runtimeLibraries.Count - 1) libraries; $($files.Count) payload files."
