param(
    [string]$GameRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$PackageRoot = $PSScriptRoot,
    [switch]$Restore
)
$ErrorActionPreference = 'Stop'
if (Get-Process -Name SummerInHeat -ErrorAction SilentlyContinue) {
    throw 'SummerInHeat is running. Save and exit the game before deploying or restoring.'
}
$gamePath = (Resolve-Path -LiteralPath $GameRoot).Path
$pluginPath = Join-Path $gamePath 'BepInEx\plugins\ModelProbe'
if (-not (Test-Path -LiteralPath (Join-Path $gamePath 'SummerInHeat.exe'))) { throw 'Not the expected game folder.' }
$backupRoot = Join-Path $PackageRoot 'backups'
if ($Restore) {
    $manifestPath = Join-Path $PackageRoot 'last-deployment.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { throw 'No previous deployment manifest.' }
    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    if ($manifest.GameRoot -ne $gamePath) { throw 'Deployment manifest belongs to another game folder.' }
    $installed = Join-Path $pluginPath 'ModelInjectorV14.dll'
    if ((Get-FileHash -LiteralPath $installed).Hash -ne $manifest.InstalledSha256) { throw 'Installed DLL changed since deployment; refusing to overwrite it.' }
    $active = @(Get-ChildItem -LiteralPath $pluginPath -File -Filter 'ModelInjector*.dll')
    if ($active.Count -ne 1 -or $active[0].Name -ne 'ModelInjectorV14.dll') { throw 'Plugin files changed since deployment; refusing to restore over them.' }
    # Validate every backup BEFORE moving the working plugin out of the game.
    foreach ($file in $manifest.PreviousFiles) {
        if ($file -ne [IO.Path]::GetFileName($file) -or $file -notlike 'ModelInjector*.dll') { throw 'Invalid backup file name.' }
        $saved = Join-Path $manifest.BackupDirectory $file
        if (-not (Test-Path -LiteralPath $saved -PathType Leaf)) { throw ('Backup DLL is missing: ' + $file) }
        if ($manifest.PreviousHashes) {
            $expected = $manifest.PreviousHashes.PSObject.Properties[$file].Value
            if (-not $expected -or (Get-FileHash -LiteralPath $saved).Hash -ne $expected) { throw ('Backup DLL hash mismatch: ' + $file) }
        }
    }
    $archive = Join-Path $backupRoot ('restore-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    New-Item -ItemType Directory -Path $archive | Out-Null
    $staging = Join-Path $archive 'validated-previous'
    New-Item -ItemType Directory -Path $staging | Out-Null
    foreach ($file in $manifest.PreviousFiles) {
        $saved = Join-Path $manifest.BackupDirectory $file
        $staged = Join-Path $staging $file
        Copy-Item -LiteralPath $saved -Destination $staged
        if ((Get-FileHash -LiteralPath $saved).Hash -ne (Get-FileHash -LiteralPath $staged).Hash) { throw 'Staged backup hash mismatch.' }
    }
    $current = Join-Path $archive 'ModelInjectorV14.dll'
    Move-Item -LiteralPath $installed -Destination $current
    try {
        foreach ($file in $manifest.PreviousFiles) {
            $staged = Join-Path $staging $file
            $destination = Join-Path $pluginPath $file
            Copy-Item -LiteralPath $staged -Destination $destination
            if ((Get-FileHash -LiteralPath $destination).Hash -ne (Get-FileHash -LiteralPath $staged).Hash) { throw 'Restored DLL hash mismatch.' }
        }
    } catch {
        foreach ($file in $manifest.PreviousFiles) {
            $partial = Join-Path $pluginPath $file
            if (Test-Path -LiteralPath $partial) { Move-Item -LiteralPath $partial -Destination (Join-Path $archive ('failed-restore-' + $file)) }
        }
        Copy-Item -LiteralPath $current -Destination $installed
        throw
    }
    Move-Item -LiteralPath $manifestPath -Destination (Join-Path $archive 'restored-deployment.json')
    Write-Output 'Restored the exact pre-deployment plugin files. New build preserved in backups.'
    return
}
$build = Join-Path $PackageRoot 'ModelInjectorV14.dll'
if (-not (Test-Path -LiteralPath $build)) { throw 'Package DLL is missing.' }
$packageManifest = Get-Content -Raw -LiteralPath (Join-Path $PackageRoot 'package.json') | ConvertFrom-Json
$hash = (Get-FileHash -LiteralPath $build).Hash
if ($hash -ne $packageManifest.Sha256) { throw 'Package DLL hash mismatch.' }
$bundle = Join-Path $gamePath 'SummerInHeat_Data\Data\modeldata'
if ((Get-FileHash -LiteralPath $bundle).Hash.ToLowerInvariant() -ne $packageManifest.SourceBundleSha256) { throw 'Game skeleton bundle differs from the packaged reference.' }
# Optional model assets are append-only. Validate every source and every
# occupied destination before touching the plugin; never replace user assets.
$modelAssets = @()
if ($packageManifest.ModelAssets -and (Test-Path -LiteralPath (Join-Path $PackageRoot 'models'))) {
    $packagePath = (Resolve-Path -LiteralPath $PackageRoot).Path
    foreach ($entry in $packageManifest.ModelAssets.PSObject.Properties) {
        $relative = $entry.Name
        if ([IO.Path]::IsPathRooted($relative) -or -not $relative.StartsWith('models/')) { throw 'Invalid model asset path.' }
        $source = [IO.Path]::GetFullPath((Join-Path $packagePath $relative))
        $destination = [IO.Path]::GetFullPath((Join-Path $gamePath $relative))
        if (-not $source.StartsWith(($packagePath + [IO.Path]::DirectorySeparatorChar), [StringComparison]::OrdinalIgnoreCase) -or
            -not $destination.StartsWith(($gamePath + [IO.Path]::DirectorySeparatorChar + 'models' + [IO.Path]::DirectorySeparatorChar), [StringComparison]::OrdinalIgnoreCase)) { throw 'Model asset path leaves its directory.' }
        if (-not (Test-Path -LiteralPath $source -PathType Leaf) -or (Get-FileHash -LiteralPath $source).Hash -ne $entry.Value) { throw ('Package model asset hash mismatch: ' + $relative) }
        if ((Test-Path -LiteralPath $destination) -and ((Get-FileHash -LiteralPath $destination).Hash -ne $entry.Value)) { throw ('Existing model asset differs; refusing to overwrite: ' + $relative) }
        $modelAssets += [pscustomobject]@{ Source = $source; Destination = $destination; Hash = $entry.Value }
    }
    foreach ($asset in $modelAssets) {
        if (-not (Test-Path -LiteralPath $asset.Destination)) {
            New-Item -ItemType Directory -Path (Split-Path -Parent $asset.Destination) -Force | Out-Null
            Copy-Item -LiteralPath $asset.Source -Destination $asset.Destination
        }
        if ((Get-FileHash -LiteralPath $asset.Destination).Hash -ne $asset.Hash) { throw 'Installed model asset hash mismatch.' }
    }
}
New-Item -ItemType Directory -Path $pluginPath -Force | Out-Null
$backup = Join-Path $backupRoot (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
New-Item -ItemType Directory -Path $backup -Force | Out-Null
$previous = @(Get-ChildItem -LiteralPath $pluginPath -File -Filter 'ModelInjector*.dll')
$previousHashes = @{}
foreach ($file in $previous) {
    $previousHashes[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
    $saved = Join-Path $backup $file.Name
    Copy-Item -LiteralPath $file.FullName -Destination $saved
    if ((Get-FileHash -LiteralPath $saved).Hash -ne $previousHashes[$file.Name]) { throw 'Pre-deployment backup hash mismatch.' }
}
try {
    foreach ($file in $previous) { Move-Item -LiteralPath $file.FullName -Destination (Join-Path $backup ($file.Name + '.disabled')) }
    Copy-Item -LiteralPath $build -Destination (Join-Path $pluginPath 'ModelInjectorV14.dll')
    if ((Get-FileHash -LiteralPath (Join-Path $pluginPath 'ModelInjectorV14.dll')).Hash -ne $hash) { throw 'Installed DLL hash mismatch.' }
    if (@(Get-ChildItem -LiteralPath $pluginPath -File -Filter 'ModelInjector*.dll').Count -ne 1) { throw 'More than one model injector remains installed.' }
    @{
        GameRoot = $gamePath
        InstalledSha256 = $hash
        BackupDirectory = $backup
        PreviousFiles = @($previous | ForEach-Object Name)
        PreviousHashes = $previousHashes
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $backup 'deployment.json') -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $backup 'deployment.json') -Destination (Join-Path $PackageRoot 'last-deployment.json')
} catch {
    $installed = Join-Path $pluginPath 'ModelInjectorV14.dll'
    if (Test-Path -LiteralPath $installed) { Move-Item -LiteralPath $installed -Destination (Join-Path $backup 'failed-install.dll') }
    foreach ($file in $previous) { Copy-Item -LiteralPath (Join-Path $backup $file.Name) -Destination (Join-Path $pluginPath $file.Name) }
    throw
}
Write-Output ('Installed ' + $packageManifest.Version + '; SHA256=' + $hash)
Write-Output ('Previous plugins backed up at ' + $backup)
