param([string]$DeployScript = (Join-Path $PSScriptRoot '..\Deploy.ps1'))
$ErrorActionPreference = 'Stop'
$DeployScript = (Resolve-Path -LiteralPath $DeployScript).Path
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('ModelInjector-deploy-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$script:checks = 0
$processState = [pscustomobject]@{ Running = $false }

# Test-local process mock. The real deployment script retains its running-game
# guard; all filesystem operations below use isolated, non-executable fixtures.
Set-Item -Path Function:Get-Process -Value ({
    [CmdletBinding()]
    param([string]$Name)
    if ($processState.Running) { [pscustomobject]@{ ProcessName = $Name } }
}.GetNewClosure())
function Assert([bool]$Pass, [string]$Message) {
    $script:checks++
    if (-not $Pass) { throw ('FAIL: ' + $Message) }
    Write-Output ('PASS: ' + $Message)
}
function Refuses([scriptblock]$Action, [string]$Pattern, [string]$Message) {
    $failure = $null
    try { & $Action | Out-Null } catch { $failure = $_.Exception.Message }
    Assert ($null -ne $failure -and $failure -match $Pattern) ($Message + ' [' + $failure + ']')
}
function Fixture([string]$Name, [string[]]$Previous = @('ModelInjectorV14.dll')) {
    $root = Join-Path $testRoot $Name
    $game = Join-Path $root 'game'
    $package = Join-Path $root 'package'
    $plugins = Join-Path $game 'BepInEx\plugins\ModelProbe'
    $data = Join-Path $game 'SummerInHeat_Data\Data'
    foreach ($path in @($package, $plugins, $data)) { New-Item -ItemType Directory -Path $path -Force | Out-Null }
    Set-Content -LiteralPath (Join-Path $game 'SummerInHeat.exe') -Value 'TEST MARKER; NOT AN EXECUTABLE'
    Set-Content -LiteralPath (Join-Path $data 'modeldata') -Value 'TEST BUNDLE'
    Set-Content -LiteralPath (Join-Path $package 'ModelInjectorV14.dll') -Value 'TEST NEW DLL'
    foreach ($file in $Previous) { Set-Content -LiteralPath (Join-Path $plugins $file) -Value ('TEST ORIGINAL ' + $file) }
    @{
        Version = 'test-fixture'
        Sha256 = (Get-FileHash -LiteralPath (Join-Path $package 'ModelInjectorV14.dll')).Hash
        SourceBundleSha256 = (Get-FileHash -LiteralPath (Join-Path $data 'modeldata')).Hash.ToLowerInvariant()
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $package 'package.json') -Encoding utf8
    [pscustomobject]@{ Game = $game; Package = $package; Plugins = $plugins; Installed = (Join-Path $plugins 'ModelInjectorV14.dll') }
}
function Install($f) { & $DeployScript -GameRoot $f.Game -PackageRoot $f.Package | Out-Null }
function Restore($f) { & $DeployScript -GameRoot $f.Game -PackageRoot $f.Package -Restore | Out-Null }
function Manifest($f) { Get-Content -Raw -LiteralPath (Join-Path $f.Package 'last-deployment.json') | ConvertFrom-Json }

$f = Fixture 'normal' @('ModelInjectorV12.dll', 'ModelInjectorV14.dll')
$oldHashes = @{}
foreach ($file in Get-ChildItem -LiteralPath $f.Plugins -File) { $oldHashes[$file.Name] = (Get-FileHash $file.FullName).Hash }
Install $f
Assert (@(Get-ChildItem -LiteralPath $f.Plugins -Filter '*.dll').Count -eq 1) 'Deploy leaves exactly one injector'
Assert ((Get-FileHash $f.Installed).Hash -eq (Get-FileHash (Join-Path $f.Package 'ModelInjectorV14.dll')).Hash) 'Deployed bytes match package'
Restore $f
Assert (@(Get-ChildItem -LiteralPath $f.Plugins -Filter '*.dll').Count -eq 2) 'Restore recovers exact previous file set'
foreach ($name in $oldHashes.Keys) { Assert ((Get-FileHash (Join-Path $f.Plugins $name)).Hash -eq $oldHashes[$name]) ('Restored original bytes: ' + $name) }
Refuses { Restore $f } 'No previous deployment manifest' 'Completed rollback cannot run twice'

$f = Fixture 'clean-install' @()
Install $f
Restore $f
Assert (@(Get-ChildItem -LiteralPath $f.Plugins -Filter '*.dll').Count -eq 0) 'Clean-install rollback returns to no injector'

$f = Fixture 'running'
$before = (Get-FileHash $f.Installed).Hash
$processState.Running = $true
Refuses { Install $f } 'running' 'Running-game deployment guard'
$processState.Running = $false
Assert ((Get-FileHash $f.Installed).Hash -eq $before) 'Running-game refusal preserves original bytes'

foreach ($kind in @('package', 'bundle')) {
    $f = Fixture ('changed-' + $kind)
    $before = (Get-FileHash $f.Installed).Hash
    if ($kind -eq 'package') { Add-Content -LiteralPath (Join-Path $f.Package 'ModelInjectorV14.dll') -Value 'changed' }
    else { Add-Content -LiteralPath (Join-Path $f.Game 'SummerInHeat_Data\Data\modeldata') -Value 'changed' }
    Refuses { Install $f } 'hash mismatch|differs' ('Reject changed ' + $kind)
    Assert ((Get-FileHash $f.Installed).Hash -eq $before) ('Rejected ' + $kind + ' leaves plugin intact')
}

foreach ($kind in @('model-new', 'model-corrupt', 'model-occupied', 'model-traversal')) {
    $f = Fixture $kind
    $modelPath = Join-Path $f.Package 'models\Kafka\asset.fbx'
    New-Item -ItemType Directory -Path (Split-Path -Parent $modelPath) -Force | Out-Null
    Set-Content -LiteralPath $modelPath -Value 'TEST MODEL; NOT AN FBX'
    $p = Get-Content -Raw -LiteralPath (Join-Path $f.Package 'package.json') | ConvertFrom-Json
    $relative = if ($kind -eq 'model-traversal') { 'models/../../escape.fbx' } else { 'models/Kafka/asset.fbx' }
    $p | Add-Member NoteProperty ModelAssets @{ $relative = (Get-FileHash -LiteralPath $modelPath).Hash }
    $p | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $f.Package 'package.json') -Encoding utf8
    if ($kind -eq 'model-new') {
        Install $f
        $installedModel = Join-Path $f.Game $relative
        Assert ((Get-FileHash -LiteralPath $installedModel).Hash -eq (Get-FileHash -LiteralPath $modelPath).Hash) 'Installs verified model assets'
        Restore $f
        Assert (Test-Path -LiteralPath $installedModel) 'Rollback retains inactive model assets'
    } else {
        $before = (Get-FileHash -LiteralPath $f.Installed).Hash
        if ($kind -eq 'model-corrupt') { Add-Content -LiteralPath $modelPath -Value 'changed' }
        if ($kind -eq 'model-occupied') {
            $occupied = Join-Path $f.Game $relative
            New-Item -ItemType Directory -Path (Split-Path -Parent $occupied) -Force | Out-Null
            Set-Content -LiteralPath $occupied -Value 'USER ASSET; DO NOT OVERWRITE'
        }
        Refuses { Install $f } 'hash mismatch|refusing to overwrite|leaves its directory' ('Reject unsafe model asset: ' + $kind)
        Assert ((Get-FileHash -LiteralPath $f.Installed).Hash -eq $before) ('Model asset refusal preserves working DLL: ' + $kind)
    }
}

foreach ($kind in @('missing-backup', 'corrupt-backup', 'changed-install', 'extra-injector')) {
    $f = Fixture $kind
    Install $f
    $m = Manifest $f
    $saved = Join-Path $m.BackupDirectory 'ModelInjectorV14.dll'
    switch ($kind) {
        'missing-backup' { Move-Item -LiteralPath $saved -Destination ($saved + '.removed-for-test') }
        'corrupt-backup' { Add-Content -LiteralPath $saved -Value 'changed' }
        'changed-install' { Add-Content -LiteralPath $f.Installed -Value 'changed' }
        'extra-injector' { Set-Content -LiteralPath (Join-Path $f.Plugins 'ModelInjectorV99.dll') -Value 'unexpected' }
    }
    $before = (Get-FileHash $f.Installed).Hash
    Refuses { Restore $f } 'missing|hash mismatch|changed' ('Rollback preflight: ' + $kind)
    Assert ((Get-FileHash $f.Installed).Hash -eq $before) ('Rejected rollback preserves current plugin: ' + $kind)
}
Write-Output ('PASS: ' + $script:checks + ' deployment assertions. Isolated fixtures only; no game runtime claims.')
Write-Output ('Fixtures retained for inspection: ' + $testRoot)
