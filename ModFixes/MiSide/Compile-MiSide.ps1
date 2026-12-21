param([switch]$Install)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$runtime = 'F:\Unity\Hub\Editor\6000.2.2f1\Editor\Data\NetCoreRuntime'
$csc = 'F:\Unity\Hub\Editor\6000.2.2f1\Editor\Data\DotNetSdkRoslyn\csc.dll'
$build = Join-Path $PSScriptRoot 'build'
$output = Join-Path $build 'MiSideVisuals.dll'
if ($Install -and (Get-Process Granny -ErrorAction SilentlyContinue)) { throw 'Close Granny before installing MiSide visuals.' }
[IO.Directory]::CreateDirectory($build) | Out-Null
$refs = @('System.Private.CoreLib', 'System.Runtime', 'System.Collections', 'System.IO.FileSystem', 'netstandard' | ForEach-Object { '/reference:' + (Join-Path $runtime "shared/Microsoft.NETCore.App/6.0.21/$_.dll") })
$refs += @('BepInEx.Core', 'BepInEx.Unity.IL2CPP', 'Il2CppInterop.Runtime' | ForEach-Object { '/reference:' + (Join-Path $root "BepInEx/core/$_.dll") })
$refs += '/reference:' + (Join-Path $root 'BepInEx/core/0Harmony.dll')
$refs += @('Il2Cppmscorlib', 'UnityEngine.CoreModule', 'UnityEngine.AIModule', 'UnityEngine.AssetBundleModule', 'UnityEngine.PhysicsModule', 'UnityEngine.AnimationModule', 'UnityEngine.AudioModule', 'UnityEngine.IMGUIModule', 'UnityEngine.InputLegacyModule', 'UnityEngine.TextRenderingModule', 'UnityEngine.UI', 'UnityEngine.UIModule', 'UnityEngine.VideoModule', 'Assembly-CSharp', 'Assembly-CSharp-firstpass' | ForEach-Object { '/reference:' + (Join-Path $root "BepInEx/interop/$_.dll") })
$refs += '/reference:' + (Join-Path $root 'BepInEx/plugins/CitlaliMod/CitlaliMod.dll')
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName
& (Join-Path $runtime 'dotnet.exe') $csc /nologo /unsafe+ /nostdlib+ /target:library "/out:$output" @refs @sources
if ($LASTEXITCODE -ne 0) { throw 'MiSide visuals compilation failed' }
if ($Install) {
    $destination = Join-Path $root 'BepInEx/plugins/CitlaliMod'
    Copy-Item -LiteralPath $output -Destination (Join-Path $destination 'MiSideVisuals.dll') -Force
    foreach ($asset in Get-ChildItem -LiteralPath $build -File | Where-Object { $_.Extension -in @('.bin', '.bundle', '.mp4', '.ico') -and $_.Name -ne 'miside-slendrina.bin' }) {
        Copy-Item -LiteralPath $asset.FullName -Destination (Join-Path $destination $asset.Name) -Force
    }
    $animDir = Join-Path $build 'anim-export'
    if (Test-Path -LiteralPath $animDir) {
        foreach ($anim in Get-ChildItem -LiteralPath $animDir -Filter '*.anim.bin' -File) {
            Copy-Item -LiteralPath $anim.FullName -Destination (Join-Path $destination $anim.Name) -Force
        }
    }
    if (Test-Path (Join-Path $build 'music')) {
        $musicDst = Join-Path $destination 'music'
        [IO.Directory]::CreateDirectory($musicDst) | Out-Null
        foreach ($mp3 in Get-ChildItem -LiteralPath (Join-Path $build 'music') -Filter '*.mp3' -File) { Copy-Item -LiteralPath $mp3.FullName -Destination (Join-Path $musicDst $mp3.Name) -Force }
    }
    Write-Output "Installed MiSide visuals in $destination"
}
Get-FileHash -LiteralPath $output -Algorithm SHA256

