param([switch]$Install)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$runtime = 'F:\Unity\Hub\Editor\6000.2.2f1\Editor\Data\NetCoreRuntime'
$csc = 'F:\Unity\Hub\Editor\6000.2.2f1\Editor\Data\DotNetSdkRoslyn\csc.dll'
$source = Join-Path $PSScriptRoot 'CitlaliRenderCompatibility.cs'
$build = Join-Path $PSScriptRoot 'build'
$output = Join-Path $build 'CitlaliRenderCompatibility.dll'
if ($Install -and (Get-Process Granny -ErrorAction SilentlyContinue)) { throw 'Close Granny before installing rendering compatibility.' }
if (-not (Test-Path -LiteralPath $source)) { throw "Source missing: $source" }
[IO.Directory]::CreateDirectory($build) | Out-Null
$refs = @('System.Private.CoreLib', 'System.Runtime', 'System.Collections', 'netstandard' | ForEach-Object {
    '/reference:' + (Join-Path $runtime "shared/Microsoft.NETCore.App/6.0.21/$_.dll")
})
$refs += @('BepInEx.Core', 'BepInEx.Unity.IL2CPP', 'Il2CppInterop.Runtime' | ForEach-Object {
    '/reference:' + (Join-Path $root "BepInEx/core/$_.dll")
})
$refs += @('Il2Cppmscorlib', 'UnityEngine.CoreModule', 'Assembly-CSharp' | ForEach-Object {
    '/reference:' + (Join-Path $root "BepInEx/interop/$_.dll")
})
& (Join-Path $runtime 'dotnet.exe') $csc /nologo /nostdlib+ /target:library "/out:$output" @refs $source
if ($LASTEXITCODE -ne 0) { throw 'Rendering compatibility compilation failed' }
if (-not (Test-Path -LiteralPath $output)) { throw "Compiler returned success without output: $output" }
if ($Install) {
    $destination = Join-Path $root 'BepInEx/plugins/CitlaliMod/CitlaliRenderCompatibility.dll'
    Copy-Item -LiteralPath $output -Destination $destination -Force
    Write-Output "Installed $destination"
} else {
    Write-Output "Compiled $output (not installed)"
}
Get-FileHash -LiteralPath $output -Algorithm SHA256
