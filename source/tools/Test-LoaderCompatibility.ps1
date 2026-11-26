param(
    [string]$GameRoot = (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))),
    [string]$PluginDll = (Join-Path $PSScriptRoot '../../ModelInjectorV14.dll')
)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $GameRoot 'BepInEx/core/Mono.Cecil.dll')
$loaderAssembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $GameRoot 'SummerInHeat_Data/Managed/TriLibCore.dll'))
$pluginAssembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Resolve-Path -LiteralPath $PluginDll).Path)
try {
    $group = $loaderAssembly.MainModule.Types | Where-Object Name -Like 'GeometryGroup*'
    $generate = $group.Methods | Where-Object Name -eq 'GenerateMesh'
    $cast = @($generate.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'castclass' -and $_.Operand.ToString() -eq 'System.Collections.Generic.List`1<TVertexData>' })
    if ($cast.Count -ne 1) { throw 'Shipped importer changed; review the list conversion assumption.' }
    $merge = $group.Methods | Where-Object Name -eq 'MergeVertices'
    $createsList = @($merge.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'newobj' -and $_.Operand.ToString().Contains('List`1<TVertexData>::.ctor') })
    if ($createsList.Count -ne 1) { throw 'MergeVertices no longer materializes the required List<T>.' }
    $begin = ($pluginAssembly.MainModule.Types | Where-Object Name -eq 'InjectorPluginV14').Methods | Where-Object Name -eq 'Begin'
    foreach ($option in @('MergeVertices', 'ImportBlendShapes')) {
        $stores = @($begin.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'stfld' -and $_.Operand.ToString().EndsWith('AssetLoaderOptions::' + $option) })
        if ($stores.Count -ne 1 -or $stores[0].Previous.OpCode.Name -ne 'ldc.i4.1') { throw ('Plugin must enable ' + $option) }
    }
    Write-Output 'PASS: shipped importer requires List<T>; MergeVertices materializes it; compiled plugin enables MergeVertices and ImportBlendShapes.'
    Write-Output 'Static compatibility check only. Actual Unity import results must be recorded separately.'
} finally {
    $pluginAssembly.Dispose()
    $loaderAssembly.Dispose()
}
