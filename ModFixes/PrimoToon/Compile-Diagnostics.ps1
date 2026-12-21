$ErrorActionPreference='Stop'
if(Get-Process Granny -ErrorAction SilentlyContinue){throw 'Close Granny before compiling and replacing diagnostics.'}
$root=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$runtime='F:\Unity\Hub\Editor\6000.2.2f1\Editor\Data\NetCoreRuntime'
$csc='F:\Unity\Hub\Editor\6000.2.2f1\Editor\Data\DotNetSdkRoslyn\csc.dll'
$refs=@('System.Private.CoreLib','System.Runtime','System.Collections','System.Console','netstandard' | ForEach-Object { '/reference:'+(Join-Path $runtime "shared/Microsoft.NETCore.App/6.0.21/$_.dll") })
$refs+=@('BepInEx.Core','BepInEx.Unity.IL2CPP','Il2CppInterop.Runtime' | ForEach-Object { '/reference:'+(Join-Path $root "BepInEx/core/$_.dll") })
$refs+=@('Il2Cppmscorlib','UnityEngine.CoreModule','Assembly-CSharp' | ForEach-Object { '/reference:'+(Join-Path $root "BepInEx/interop/$_.dll") })
$source=Join-Path $PSScriptRoot 'RuntimeDiagnostics.cs'
$pluginDir=Join-Path $root 'BepInEx/plugins/CitlaliMod'
$out=Join-Path $pluginDir 'RenderDiagnostics.dll'
$stage=Join-Path $pluginDir 'RenderDiagnostics.staging.dll'
if(-not (Test-Path -LiteralPath $source)){throw "Diagnostics source missing: $source"}
if(Test-Path -LiteralPath $stage){Remove-Item -LiteralPath $stage -Force}
Add-Type -Path (Join-Path $root 'BepInEx/core/Mono.Cecil.dll')
foreach($candidate in Get-ChildItem -LiteralPath (Join-Path $root 'BepInEx/plugins') -Filter '*.dll' -File -Recurse){
    if($candidate.FullName -eq $out){continue}
    $assembly=$null
    try{
        $assembly=[Mono.Cecil.AssemblyDefinition]::ReadAssembly($candidate.FullName)
        foreach($type in $assembly.MainModule.Types){foreach($attribute in $type.CustomAttributes){
            if($attribute.AttributeType.FullName -eq 'BepInEx.BepInPlugin' -and $attribute.ConstructorArguments[0].Value -eq 'com.citlali.renderdiagnostics'){
                Write-Warning "Duplicate diagnostics plugin GUID in $($candidate.FullName)"
            }
        }}
    }finally{if($null -ne $assembly){$assembly.Dispose()}}
}
& (Join-Path $runtime 'dotnet.exe') $csc /nologo /nostdlib+ /target:library "/out:$stage" @refs $source
if($LASTEXITCODE -ne 0){throw 'Diagnostics compilation failed'}
if(-not (Test-Path -LiteralPath $stage)){throw "Compiler returned success without output: $stage"}
Copy-Item -LiteralPath $stage -Destination $out -Force
Remove-Item -LiteralPath $stage -Force
Write-Output "Compiled diagnostics v1.4.0 to $out"
